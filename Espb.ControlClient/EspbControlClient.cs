using System.Buffers.Binary;
using Espb.ControlClient.Protocol;
using Espb.ControlClient.Transport;

namespace Espb.ControlClient;

/// <summary>
/// High-level async client for the ESPB compact binary control protocol (espb_mgr_ctl).
/// </summary>
public sealed class EspbControlClient : IAsyncDisposable
{
    private readonly IEspbCtlTransport _transport;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private ushort _nextSeq;

    public EspbControlClient(IEspbCtlTransport transport)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
    }

    private async Task<EspbCtlResponseFrame> SendAsync(
        EspbCtlCmd cmd,
        ReadOnlyMemory<byte> payload,
        bool parseTransDiagOnError,
        CancellationToken ct)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ushort seq = unchecked(++_nextSeq);
            byte[] req = EspbCtlFrameCodec.EncodeRequest(seq, cmd, payload.Span);
            byte[] rawResp = await _transport.SendFrameAsync(req, ct).ConfigureAwait(false);
            var resp = EspbCtlFrameCodec.DecodeResponse(rawResp);
            if (resp.Status != EspbCtlStatus.Ok)
            {
                EspbTransErrorReport? diag = parseTransDiagOnError
                    ? EspbTransErrorReport.TryReadFrom(resp.Data)
                    : null;
                throw new EspbCtlException(cmd, resp.Status, diag);
            }
            return resp;
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<EspbPingInfo> PingAsync(CancellationToken ct = default)
    {
        var resp = await SendAsync(EspbCtlCmd.Ping, ReadOnlyMemory<byte>.Empty, false, ct).ConfigureAwait(false);
        if (resp.Data.Length < 2) throw new InvalidDataException("Short PING response.");
        return new EspbPingInfo(resp.Data[0], (EspbCtlSessionState)resp.Data[1]);
    }

    public async Task<EspbCapabilities> GetCapabilitiesAsync(CancellationToken ct = default)
    {
        var resp = await SendAsync(EspbCtlCmd.Caps, ReadOnlyMemory<byte>.Empty, false, ct).ConfigureAwait(false);
        return EspbCapabilities.ReadFrom(resp.Data);
    }

    public async Task<EspbStatusInfo> GetStatusAsync(CancellationToken ct = default)
    {
        var resp = await SendAsync(EspbCtlCmd.Status, ReadOnlyMemory<byte>.Empty, false, ct).ConfigureAwait(false);
        return EspbStatusInfo.ReadFrom(resp.Data);
    }

    public async Task<IReadOnlyList<EspbModuleStatus>> ListModulesAsync(ushort pageSize = 16, CancellationToken ct = default)
    {
        var all = new List<EspbModuleStatus>();
        ushort start = 0;
        var req = new byte[4];
        while (true)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(req.AsSpan(0, 2), start);
            BinaryPrimitives.WriteUInt16LittleEndian(req.AsSpan(2, 2), pageSize);
            var resp = await SendAsync(EspbCtlCmd.List, req, false, ct).ConfigureAwait(false);
            if (resp.Data.Length < 4) throw new InvalidDataException("Short LIST response.");
            ushort total = BinaryPrimitives.ReadUInt16LittleEndian(resp.Data.AsSpan(0, 2));
            ushort emitted = BinaryPrimitives.ReadUInt16LittleEndian(resp.Data.AsSpan(2, 2));
            for (int i = 0; i < emitted; i++)
            {
                all.Add(EspbModuleStatus.ReadFrom(resp.Data.AsSpan(4 + i * EspbCtlConstants.ListItemWireSize, EspbCtlConstants.ListItemWireSize)));
            }
            if (emitted == 0 || start + emitted >= total) break;
            start = (ushort)(start + emitted);
        }
        return all;
    }

    public async Task<uint> UploadFlashModuleAsync(
        uint moduleId,
        uint version,
        ReadOnlyMemory<byte> espbBytes,
        uint uploadFlags = 0,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (espbBytes.Length < 4)
        {
            throw new ArgumentException("ESPB image must be at least 4 bytes.", nameof(espbBytes));
        }
        var begin = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(begin.AsSpan(0, 4), moduleId);
        BinaryPrimitives.WriteUInt32LittleEndian(begin.AsSpan(4, 4), version);
        BinaryPrimitives.WriteUInt32LittleEndian(begin.AsSpan(8, 4), (uint)espbBytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(begin.AsSpan(12, 4), uploadFlags);
        var beginResp = await SendAsync(EspbCtlCmd.UploadBegin, begin, false, ct).ConfigureAwait(false);
        uint maxChunk = ResolveMaxChunkSize(beginResp.Data);

        try
        {
            int offset = 0;
            while (offset < espbBytes.Length)
            {
                int take = (int)Math.Min(maxChunk, (uint)(espbBytes.Length - offset));
                var chunk = new byte[4 + take];
                BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(0, 4), (uint)offset);
                espbBytes.Span.Slice(offset, take).CopyTo(chunk.AsSpan(4));
                await SendAsync(EspbCtlCmd.UploadChunk, chunk, false, ct).ConfigureAwait(false);
                offset += take;
                progress?.Report((double)offset / espbBytes.Length);
            }

            uint crc = EspbCtlCrc32.Compute(espbBytes.Span);
            var commit = new byte[4];
            BinaryPrimitives.WriteUInt32LittleEndian(commit, crc);
            var commitResp = await SendAsync(EspbCtlCmd.UploadCommit, commit, false, ct).ConfigureAwait(false);
            return commitResp.Data.Length >= 4 ? BinaryPrimitives.ReadUInt32LittleEndian(commitResp.Data) : crc;
        }
        catch
        {
            try { await AbortFlashUploadAsync(CancellationToken.None).ConfigureAwait(false); } catch { }
            throw;
        }
    }

    public Task AbortFlashUploadAsync(CancellationToken ct = default) =>
        SendAsync(EspbCtlCmd.UploadAbort, ReadOnlyMemory<byte>.Empty, false, ct);

    public async Task<ulong> RunRamModuleAsync(
        EspbMemorySpec spec,
        ReadOnlyMemory<byte> espbBytes,
        IReadOnlyList<EspbCtlArg>? args = null,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (espbBytes.Length < 4)
        {
            throw new ArgumentException("ESPB image must be at least 4 bytes.", nameof(espbBytes));
        }
        if (spec.DependsOn.Length > EspbCtlConstants.MaxDeps)
        {
            throw new ArgumentOutOfRangeException(nameof(spec), $"DependsOn count cannot exceed {EspbCtlConstants.MaxDeps}.");
        }
        var begin = new byte[96];
        BinaryPrimitives.WriteUInt32LittleEndian(begin.AsSpan(0, 4), spec.ModuleId);
        BinaryPrimitives.WriteUInt32LittleEndian(begin.AsSpan(4, 4), spec.ModuleVersion);
        BinaryPrimitives.WriteUInt32LittleEndian(begin.AsSpan(8, 4), (uint)espbBytes.Length);
        begin[12] = (byte)spec.Role;
        begin[13] = (byte)spec.ExecPolicy;
        for (int i = 0; i < spec.DependsOn.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(begin.AsSpan(16 + i * 4, 4), spec.DependsOn[i]);
        }
        EspbManifestEntry.WriteFixedCString(begin.AsSpan(32, EspbCtlConstants.NameLen), spec.EntryName);
        EspbManifestEntry.WriteFixedCString(begin.AsSpan(64, EspbCtlConstants.NameLen), spec.DeinitName);

        var beginResp = await SendAsync(EspbCtlCmd.RamBegin, begin, false, ct).ConfigureAwait(false);
        uint maxChunk = ResolveMaxChunkSize(beginResp.Data);

        try
        {
            int offset = 0;
            while (offset < espbBytes.Length)
            {
                int take = (int)Math.Min(maxChunk, (uint)(espbBytes.Length - offset));
                var chunk = new byte[4 + take];
                BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(0, 4), (uint)offset);
                espbBytes.Span.Slice(offset, take).CopyTo(chunk.AsSpan(4));
                await SendAsync(EspbCtlCmd.RamChunk, chunk, false, ct).ConfigureAwait(false);
                offset += take;
                progress?.Report((double)offset / espbBytes.Length);
            }

            uint crc = EspbCtlCrc32.Compute(espbBytes.Span);
            byte[] encodedArgs = EspbCtlArg.EncodeArgs(args);
            var commit = new byte[4 + encodedArgs.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(commit.AsSpan(0, 4), crc);
            encodedArgs.CopyTo(commit.AsSpan(4));
            var resp = await SendAsync(EspbCtlCmd.RamCommitRun, commit, false, ct).ConfigureAwait(false);
            return resp.Data.Length >= 8 ? BinaryPrimitives.ReadUInt64LittleEndian(resp.Data) : 0UL;
        }
        catch
        {
            try { await AbortRamUploadAsync(CancellationToken.None).ConfigureAwait(false); } catch { }
            throw;
        }
    }

    public Task AbortRamUploadAsync(CancellationToken ct = default) =>
        SendAsync(EspbCtlCmd.RamAbort, ReadOnlyMemory<byte>.Empty, false, ct);

    public Task UpsertManifestAsync(EspbManifestEntry entry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return SendAsync(EspbCtlCmd.Upsert, entry.ToWireBytes(), false, ct);
    }

    public Task SetModuleFlagsAsync(uint moduleId, EspbEntryFlags setMask, EspbEntryFlags clearMask, CancellationToken ct = default)
    {
        var pl = new byte[6];
        BinaryPrimitives.WriteUInt32LittleEndian(pl.AsSpan(0, 4), moduleId);
        pl[4] = (byte)setMask;
        pl[5] = (byte)clearMask;
        return SendAsync(EspbCtlCmd.SetFlags, pl, false, ct);
    }

    public Task RemoveModuleAsync(uint moduleId, EspbRemoveFlags flags = EspbRemoveFlags.None, CancellationToken ct = default)
    {
        var pl = new byte[5];
        BinaryPrimitives.WriteUInt32LittleEndian(pl.AsSpan(0, 4), moduleId);
        pl[4] = (byte)flags;
        return SendAsync(EspbCtlCmd.Remove, pl, false, ct);
    }

    public async Task<ulong> StartModuleAsync(uint moduleId, IReadOnlyList<EspbCtlArg>? args = null, CancellationToken ct = default)
    {
        byte[] encodedArgs = EspbCtlArg.EncodeArgs(args);
        var pl = new byte[4 + encodedArgs.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(pl.AsSpan(0, 4), moduleId);
        encodedArgs.CopyTo(pl.AsSpan(4));
        var resp = await SendAsync(EspbCtlCmd.Start, pl, false, ct).ConfigureAwait(false);
        return resp.Data.Length >= 8 ? BinaryPrimitives.ReadUInt64LittleEndian(resp.Data) : 0UL;
    }

    public Task StopModuleAsync(uint moduleId, EspbTransitionFlags flags = EspbTransitionFlags.None, CancellationToken ct = default)
    {
        var pl = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(pl.AsSpan(0, 4), moduleId);
        BinaryPrimitives.WriteUInt32LittleEndian(pl.AsSpan(4, 4), (uint)flags);
        return SendAsync(EspbCtlCmd.Stop, pl, false, ct);
    }

    public Task StopAllAsync(CancellationToken ct = default) =>
        SendAsync(EspbCtlCmd.StopAll, ReadOnlyMemory<byte>.Empty, false, ct);

    public async Task<ulong> SwitchModuleAsync(
        uint oldModuleId,
        uint newModuleId,
        EspbTransitionFlags flags = EspbTransitionFlags.Rollback,
        IReadOnlyList<EspbCtlArg>? args = null,
        CancellationToken ct = default)
    {
        byte[] encodedArgs = EspbCtlArg.EncodeArgs(args);
        var pl = new byte[12 + encodedArgs.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(pl.AsSpan(0, 4), oldModuleId);
        BinaryPrimitives.WriteUInt32LittleEndian(pl.AsSpan(4, 4), newModuleId);
        BinaryPrimitives.WriteUInt32LittleEndian(pl.AsSpan(8, 4), (uint)flags);
        encodedArgs.CopyTo(pl.AsSpan(12));
        var resp = await SendAsync(EspbCtlCmd.Switch, pl, parseTransDiagOnError: true, ct).ConfigureAwait(false);
        return resp.Data.Length >= 8 ? BinaryPrimitives.ReadUInt64LittleEndian(resp.Data) : 0UL;
    }

    public async Task<(uint Started, uint Stopped)> ActivateSetAsync(
        IReadOnlyList<uint> targetIds,
        EspbTransitionFlags flags = EspbTransitionFlags.StopOthers | EspbTransitionFlags.Rollback,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(targetIds);
        if (targetIds.Count > byte.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(targetIds), "Target module count cannot exceed 255.");
        }
        var pl = new byte[5 + targetIds.Count * 4];
        BinaryPrimitives.WriteUInt32LittleEndian(pl.AsSpan(0, 4), (uint)flags);
        pl[4] = (byte)targetIds.Count;
        for (int i = 0; i < targetIds.Count; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(pl.AsSpan(5 + i * 4, 4), targetIds[i]);
        }
        var resp = await SendAsync(EspbCtlCmd.ActivateSet, pl, parseTransDiagOnError: true, ct).ConfigureAwait(false);
        uint started = resp.Data.Length >= 4 ? BinaryPrimitives.ReadUInt32LittleEndian(resp.Data.AsSpan(0, 4)) : 0u;
        uint stopped = resp.Data.Length >= 8 ? BinaryPrimitives.ReadUInt32LittleEndian(resp.Data.AsSpan(4, 4)) : 0u;
        return (started, stopped);
    }

    public async Task<uint> RunSequenceAsync(CancellationToken ct = default)
    {
        var resp = await SendAsync(EspbCtlCmd.RunSequence, ReadOnlyMemory<byte>.Empty, false, ct).ConfigureAwait(false);
        return resp.Data.Length >= 4 ? BinaryPrimitives.ReadUInt32LittleEndian(resp.Data) : 0u;
    }

    public async Task<ulong> CallExportAsync(
        uint moduleId,
        string exportName,
        IReadOnlyList<EspbCtlArg>? args = null,
        CancellationToken ct = default)
    {
        byte[] nameBytes = System.Text.Encoding.UTF8.GetBytes(exportName);
        if (nameBytes.Length == 0 || nameBytes.Length >= EspbCtlConstants.NameLen)
        {
            throw new ArgumentOutOfRangeException(nameof(exportName));
        }
        byte[] encodedArgs = EspbCtlArg.EncodeArgs(args);
        var pl = new byte[5 + nameBytes.Length + encodedArgs.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(pl.AsSpan(0, 4), moduleId);
        pl[4] = (byte)nameBytes.Length;
        nameBytes.CopyTo(pl.AsSpan(5));
        encodedArgs.CopyTo(pl.AsSpan(5 + nameBytes.Length));
        var resp = await SendAsync(EspbCtlCmd.CallExport, pl, false, ct).ConfigureAwait(false);
        return resp.Data.Length >= 8 ? BinaryPrimitives.ReadUInt64LittleEndian(resp.Data) : 0UL;
    }

    public Task RebootAsync(CancellationToken ct = default) =>
        SendAsync(EspbCtlCmd.Reboot, ReadOnlyMemory<byte>.Empty, false, ct);

    private static uint ResolveMaxChunkSize(ReadOnlySpan<byte> beginRespData)
    {
        uint serverMax = beginRespData.Length >= 4
            ? BinaryPrimitives.ReadUInt32LittleEndian(beginRespData.Slice(0, 4))
            : 512u;
        if (serverMax == 0u)
        {
            throw new InvalidOperationException("Server advertised a zero maximum chunk size.");
        }
        return serverMax;
    }

    public ValueTask DisposeAsync()
    {
        _lock.Dispose();
        return _transport.DisposeAsync();
    }
}
