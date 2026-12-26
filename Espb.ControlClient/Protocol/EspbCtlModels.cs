using System.Buffers.Binary;
using System.Text;

namespace Espb.ControlClient.Protocol;

public sealed record EspbPingInfo(byte ProtocolVersion, EspbCtlSessionState SessionState);

public sealed record EspbSpaceInfo(
    uint PartitionSize,
    uint PoolSize,
    uint UsedBytes,
    uint FreeBytes,
    uint LargestFreeBlock,
    uint LargestUnmappedBlock,
    uint ActiveMapCount)
{
    public static EspbSpaceInfo ReadFrom(ReadOnlySpan<byte> buf) => new(
        BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(0, 4)),
        BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(4, 4)),
        BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(8, 4)),
        BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(12, 4)),
        BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(16, 4)),
        BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(20, 4)),
        BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(24, 4)));
}

public sealed record EspbCapabilities(
    EspbExecCaps ExecCaps,
    EspbSrcCaps SrcCaps,
    EspbFeatCaps FeatCaps,
    uint MaxManifestEntries,
    uint MaxActiveSlots,
    uint MaxDeps,
    uint MaxChunkSize,
    uint MaxRamModuleSize,
    uint AotLayoutHash,
    uint ActiveCount,
    uint FreeHeapBytes,
    EspbSpaceInfo SrcSpace,
    EspbSpaceInfo AotSpace)
{
    public static EspbCapabilities ReadFrom(ReadOnlySpan<byte> buf)
    {
        if (buf.Length < EspbCtlConstants.CapsWireSize)
        {
            throw new InvalidDataException($"CAPS payload too short: {buf.Length} bytes.");
        }
        return new EspbCapabilities(
            (EspbExecCaps)BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(0, 4)),
            (EspbSrcCaps)BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(4, 4)),
            (EspbFeatCaps)BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(8, 4)),
            BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(12, 4)),
            BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(16, 4)),
            BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(20, 4)),
            BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(24, 4)),
            BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(28, 4)),
            BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(32, 4)),
            BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(36, 4)),
            BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(40, 4)),
            EspbSpaceInfo.ReadFrom(buf.Slice(44, 28)),
            EspbSpaceInfo.ReadFrom(buf.Slice(72, 28)));
    }
}

public sealed record EspbStatusInfo(
    uint ActiveCount,
    uint FreeHeapBytes,
    EspbCtlSessionState SessionState,
    uint UploadReceivedBytes,
    EspbSpaceInfo SrcSpace,
    EspbSpaceInfo AotSpace)
{
    public static EspbStatusInfo ReadFrom(ReadOnlySpan<byte> buf)
    {
        if (buf.Length < EspbCtlConstants.StatusWireSize)
        {
            throw new InvalidDataException($"STATUS payload too short: {buf.Length} bytes.");
        }
        return new EspbStatusInfo(
            BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(0, 4)),
            BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(4, 4)),
            (EspbCtlSessionState)buf[8],
            BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(12, 4)),
            EspbSpaceInfo.ReadFrom(buf.Slice(16, 28)),
            EspbSpaceInfo.ReadFrom(buf.Slice(44, 28)));
    }
}

public sealed record EspbModuleStatus(
    uint ModuleId,
    uint ModuleVersion,
    uint SourceCrc32,
    uint SourceSize,
    ushort Order,
    EspbModuleRole Role,
    EspbExecPolicy ExecPolicy,
    EspbSourceMode SourceMode,
    EspbEntryFlags Flags,
    byte BootAttempts,
    byte MaxBootAttempts,
    EspbModulePresence PresenceFlags,
    byte ActiveKind,
    uint ActiveRefcount,
    uint[] DependsOn)
{
    public static EspbModuleStatus ReadFrom(ReadOnlySpan<byte> buf)
    {
        var deps = new uint[EspbCtlConstants.MaxDeps];
        for (int i = 0; i < EspbCtlConstants.MaxDeps; i++)
        {
            deps[i] = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(32 + i * 4, 4));
        }
        return new EspbModuleStatus(
            BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(0, 4)),
            BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(4, 4)),
            BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(8, 4)),
            BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(12, 4)),
            BinaryPrimitives.ReadUInt16LittleEndian(buf.Slice(16, 2)),
            (EspbModuleRole)buf[18],
            (EspbExecPolicy)buf[19],
            (EspbSourceMode)buf[20],
            (EspbEntryFlags)buf[21],
            buf[22],
            buf[23],
            (EspbModulePresence)buf[24],
            buf[25],
            BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(28, 4)),
            deps);
    }
}

/// <summary>
/// Matches packed EspbMgrManifestEntry (exact 100 bytes, little-endian).
/// </summary>
public sealed class EspbManifestEntry
{
    public uint ModuleId { get; init; }
    public uint ModuleVersion { get; init; }
    public uint SourceCrc32 { get; init; }
    public ushort Order { get; init; }
    public EspbModuleRole Role { get; init; } = EspbModuleRole.Resident;
    public EspbExecPolicy ExecPolicy { get; init; } = EspbExecPolicy.Auto;
    public EspbSourceMode SourceMode { get; init; } = EspbSourceMode.MmapZeroCopy;
    public EspbEntryFlags Flags { get; init; } = EspbEntryFlags.Enabled;
    public byte BootAttempts { get; init; }
    public byte MaxBootAttempts { get; init; }
    public uint[] DependsOn { get; init; } = new uint[EspbCtlConstants.MaxDeps];
    public string EntryName { get; init; } = "main";
    public string DeinitName { get; init; } = "";

    public byte[] ToWireBytes()
    {
        var buf = new byte[EspbCtlConstants.ManifestEntryWireSize];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), ModuleId);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4, 4), ModuleVersion);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(8, 4), SourceCrc32);
        BinaryPrimitives.WriteUInt16LittleEndian(buf.AsSpan(12, 2), Order);
        buf[14] = (byte)Role;
        buf[15] = (byte)ExecPolicy;
        buf[16] = (byte)SourceMode;
        buf[17] = (byte)Flags;
        buf[18] = BootAttempts;
        buf[19] = MaxBootAttempts;
        for (int i = 0; i < EspbCtlConstants.MaxDeps && i < DependsOn.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(20 + i * 4, 4), DependsOn[i]);
        }
        WriteFixedCString(buf.AsSpan(36, EspbCtlConstants.NameLen), EntryName);
        WriteFixedCString(buf.AsSpan(68, EspbCtlConstants.NameLen), DeinitName);
        return buf;
    }

    internal static void WriteFixedCString(Span<byte> dest, string value)
    {
        dest.Clear();
        if (string.IsNullOrEmpty(value)) return;
        byte[] utf8 = Encoding.UTF8.GetBytes(value);
        int copyLen = Math.Min(utf8.Length, dest.Length - 1);
        utf8.AsSpan(0, copyLen).CopyTo(dest);
    }
}

public sealed class EspbMemorySpec
{
    public uint ModuleId { get; init; }
    public uint ModuleVersion { get; init; } = 1;
    public EspbModuleRole Role { get; init; } = EspbModuleRole.Oneshot;
    public EspbExecPolicy ExecPolicy { get; init; } = EspbExecPolicy.Auto;
    public uint[] DependsOn { get; init; } = new uint[EspbCtlConstants.MaxDeps];
    public string EntryName { get; init; } = "main";
    public string DeinitName { get; init; } = "";
}

public readonly record struct EspbCtlArg(EspbCtlArgType Type, ulong RawValue)
{
    public static EspbCtlArg FromI32(int v) => new(EspbCtlArgType.I32, unchecked((uint)v));
    public static EspbCtlArg FromU32(uint v) => new(EspbCtlArgType.U32, v);
    public static EspbCtlArg FromI64(long v) => new(EspbCtlArgType.I64, unchecked((ulong)v));
    public static EspbCtlArg FromU64(ulong v) => new(EspbCtlArgType.U64, v);
    public static EspbCtlArg FromF32(float v) => new(EspbCtlArgType.F32, BitConverter.SingleToUInt32Bits(v));
    public static EspbCtlArg FromF64(double v) => new(EspbCtlArgType.F64, BitConverter.DoubleToUInt64Bits(v));

    public static byte[] EncodeArgs(IReadOnlyList<EspbCtlArg>? args)
    {
        int count = args?.Count ?? 0;
        if (count > EspbCtlConstants.MaxArgs)
        {
            throw new ArgumentOutOfRangeException(nameof(args), $"At most {EspbCtlConstants.MaxArgs} args supported.");
        }
        var buf = new byte[1 + count * 9];
        buf[0] = (byte)count;
        for (int i = 0; i < count; i++)
        {
            buf[1 + i * 9] = (byte)args![i].Type;
            BinaryPrimitives.WriteUInt64LittleEndian(buf.AsSpan(1 + i * 9 + 1, 8), args[i].RawValue);
        }
        return buf;
    }
}

public sealed record EspbTransErrorReport(
    EspbCtlStatus OriginalStatus,
    bool RollbackAttempted,
    bool RollbackOk,
    uint FailedModuleId,
    uint[] ActiveIds)
{
    public static EspbTransErrorReport? TryReadFrom(ReadOnlySpan<byte> buf)
    {
        if (buf.Length < 8) return null;
        var orig = (EspbCtlStatus)buf[0];
        bool attempted = buf[1] != 0;
        bool ok = buf[2] != 0;
        int activeCount = buf[3];
        if (buf.Length < 8 + activeCount * 4) return null;
        uint failedId = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(4, 4));
        var activeIds = new uint[activeCount];
        for (int i = 0; i < activeCount; i++)
        {
            activeIds[i] = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(8 + i * 4, 4));
        }
        return new EspbTransErrorReport(orig, attempted, ok, failedId, activeIds);
    }
}

public sealed class EspbCtlException : Exception
{
    public EspbCtlCmd Command { get; }
    public EspbCtlStatus Status { get; }
    public EspbTransErrorReport? TransitionReport { get; }
    public string? Hint => (TransitionReport is { } tr ? GetHint(tr.OriginalStatus) : null) ?? GetHint(Status);

    public static string? GetHint(EspbCtlStatus status) => status switch
    {
        EspbCtlStatus.BusyState =>
            "Module is busy: a registered background worker may not have exited before stop_timeout_ms, or a dependent module/session is still active.",
        EspbCtlStatus.BusyRefcount =>
            "Module is still referenced by another module's contract. Stop dependents first or enable Cascade.",
        EspbCtlStatus.RollbackFailed =>
            "Automatic rollback could not restore the previous active set. Check the listed active IDs and device state.",
        _ => null,
    };

    public EspbCtlException(EspbCtlCmd command, EspbCtlStatus status, EspbTransErrorReport? report = null)
        : base(report is null
            ? $"ESPB CTL {command} failed with status {status} (0x{(byte)status:X2})."
            : $"ESPB CTL {command} failed: {status} (orig={report.OriginalStatus}, rollbackAttempted={report.RollbackAttempted}, rollbackOk={report.RollbackOk}, failedMod=0x{report.FailedModuleId:X8}).")
    {
        Command = command;
        Status = status;
        TransitionReport = report;
    }
}
