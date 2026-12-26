using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Espb.ControlClient;
using Espb.ControlClient.Protocol;
using Espb.ControlClient.Transport;
using Xunit;

namespace Espb.ControlClient.Tests;

public sealed class ControlClientTests
{
    [Fact]
    public void Crc32_MatchesStandardVector()
    {
        uint crc = EspbCtlCrc32.Compute(Encoding.ASCII.GetBytes("123456789"));
        Assert.Equal(0xCBF43926u, crc);
    }

    [Fact]
    public void ManifestEntry_IsExactly100Bytes_LittleEndian()
    {
        var entry = new EspbManifestEntry
        {
            ModuleId = 0x11223344u,
            ModuleVersion = 2u,
            SourceCrc32 = 0xAABBCCDDu,
            Order = 10,
            Role = EspbModuleRole.Resident,
            ExecPolicy = EspbExecPolicy.AotXipOnly,
            SourceMode = EspbSourceMode.RamCopy,
            Flags = EspbEntryFlags.Enabled | EspbEntryFlags.AutoStart,
            DependsOn = [1u, 2u, 0u, 0u],
            EntryName = "main",
            DeinitName = "stop",
        };
        byte[] wire = entry.ToWireBytes();
        Assert.Equal(100, wire.Length);
        Assert.Equal(0x11223344u, BinaryPrimitives.ReadUInt32LittleEndian(wire.AsSpan(0, 4)));
        Assert.Equal(0xAABBCCDDu, BinaryPrimitives.ReadUInt32LittleEndian(wire.AsSpan(8, 4)));
        Assert.Equal((byte)EspbExecPolicy.AotXipOnly, wire[15]);
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(wire.AsSpan(20, 4)));
        Assert.Equal("main", Encoding.ASCII.GetString(wire, 36, 4));
        Assert.Equal("stop", Encoding.ASCII.GetString(wire, 68, 4));
    }

    [Fact]
    public void FrameCodec_RoundTrip_And_RejectsCorruptCrc()
    {
        byte[] req = EspbCtlFrameCodec.EncodeRequest(7, EspbCtlCmd.Ping, ReadOnlySpan<byte>.Empty);
        Assert.Equal(14, req.Length);
        // Flip request type (3) -> response type (2), add status byte, recompute CRC
        var respBody = new byte[10 + 3];
        respBody[0] = EspbCtlConstants.Magic0;
        respBody[1] = EspbCtlConstants.Magic1;
        respBody[2] = EspbCtlConstants.ProtocolVersion;
        respBody[3] = (byte)EspbCtlFrameType.Response;
        BinaryPrimitives.WriteUInt16LittleEndian(respBody.AsSpan(4, 2), 7);
        respBody[6] = (byte)EspbCtlCmd.Ping;
        respBody[7] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(respBody.AsSpan(8, 2), 3);
        respBody[10] = (byte)EspbCtlStatus.Ok;
        respBody[11] = 1;
        respBody[12] = 0;
        var resp = new byte[respBody.Length + 4];
        respBody.CopyTo(resp, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(resp.AsSpan(respBody.Length, 4), EspbCtlCrc32.Compute(respBody));

        var parsed = EspbCtlFrameCodec.DecodeResponse(resp);
        Assert.Equal(7, parsed.Seq);
        Assert.Equal(EspbCtlCmd.Ping, parsed.Cmd);
        Assert.Equal(EspbCtlStatus.Ok, parsed.Status);
        Assert.Equal(new byte[] { 1, 0 }, parsed.Data);

        resp[^1] ^= 0xFF;
        Assert.Throws<InvalidDataException>(() => EspbCtlFrameCodec.DecodeResponse(resp));
    }

    [Fact]
    public async Task CoapUdpTransport_Loopback_PingCapsAndRollbackDiagnostic()
    {
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)server.Client.LocalEndPoint!).Port;
        using var cts = new CancellationTokenSource();

        var srvTask = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                UdpReceiveResult rx;
                try { rx = await server.ReceiveAsync(cts.Token); }
                catch (OperationCanceledException) { break; }

                var (code, mid, token, reqFrame) = CoapUdpTransport.DecodeMessage(rx.Buffer);
                Assert.Equal(CoapUdpTransport.CodePost, code);
                ushort seq = BinaryPrimitives.ReadUInt16LittleEndian(reqFrame.AsSpan(4, 2));
                var cmd = (EspbCtlCmd)reqFrame[6];

                EspbCtlStatus status = EspbCtlStatus.Ok;
                byte[] data = Array.Empty<byte>();
                if (cmd == EspbCtlCmd.Ping)
                {
                    data = [1, 0, 0, 0];
                }
                else if (cmd == EspbCtlCmd.Caps)
                {
                    data = new byte[100];
                    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(0, 4), (uint)(EspbExecCaps.Interp | EspbExecCaps.Jit));
                    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8, 4), (uint)EspbFeatCaps.CtlProtocol);
                    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(40, 4), 200_000u);
                }
                else if (cmd == EspbCtlCmd.Switch)
                {
                    status = EspbCtlStatus.RollbackFailed;
                    data = new byte[12];
                    data[0] = (byte)EspbCtlStatus.Runtime;
                    data[1] = 1; // rollback attempted
                    data[2] = 0; // rollback failed
                    data[3] = 1; // active count
                    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4, 4), 4u);
                    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8, 4), 1u);
                }

                byte[] ctlResp = BuildResponseFrame(seq, cmd, status, data);
                byte[] coapResp = EncodeCoapAck(mid, token, ctlResp);
                await server.SendAsync(coapResp, rx.RemoteEndPoint, cts.Token);
            }
        });

        await using var client = new EspbControlClient(
            new CoapUdpTransport("127.0.0.1", port, "ctl", TimeSpan.FromSeconds(2)));

        var ping = await client.PingAsync();
        Assert.Equal(1, ping.ProtocolVersion);
        Assert.Equal(EspbCtlSessionState.Idle, ping.SessionState);

        var caps = await client.GetCapabilitiesAsync();
        Assert.True(caps.ExecCaps.HasFlag(EspbExecCaps.Interp | EspbExecCaps.Jit));
        Assert.True(caps.FeatCaps.HasFlag(EspbFeatCaps.CtlProtocol));
        Assert.Equal(200_000u, caps.FreeHeapBytes);

        var ex = await Assert.ThrowsAsync<EspbCtlException>(() => client.SwitchModuleAsync(1u, 4u));
        Assert.Equal(EspbCtlStatus.RollbackFailed, ex.Status);
        Assert.NotNull(ex.TransitionReport);
        Assert.True(ex.TransitionReport!.RollbackAttempted);
        Assert.False(ex.TransitionReport.RollbackOk);
        Assert.Equal(4u, ex.TransitionReport.FailedModuleId);
        Assert.Equal(new[] { 1u }, ex.TransitionReport.ActiveIds);

        cts.Cancel();
        await srvTask;
    }

    [Fact]
    public void CoapEncodePostRequest_IncludesContentFormat42()
    {
        byte[] pkt = CoapUdpTransport.EncodePostRequest(0x1234, new byte[] { 1, 2, 3, 4 }, "ctl", new byte[] { 0xAA, 0xBB });
        int marker = Array.IndexOf(pkt, (byte)0xFF);
        Assert.True(marker >= 10);
        // Right before 0xFF should be Content-Format delta=1 (12-11), len=1 (0x11), val=42 (0x2A)
        Assert.Equal(0x11, pkt[marker - 2]);
        Assert.Equal(42, pkt[marker - 1]);
    }

    [Fact]
    public async Task ActivateSetAsync_ThrowsWhenTargetCountExceedsByte()
    {
        await using var client = new EspbControlClient(new CoapUdpTransport("127.0.0.1", 5683));
        var tooMany = new uint[256];
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.ActivateSetAsync(tooMany));
    }

    [Fact]
    public async Task UploadFlashModule_RespectsSmallServerChunkAndRebootAsyncWorks()
    {
        using var server = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)server.Client.LocalEndPoint!).Port;
        var seenChunks = new List<int>();
        var rebootSeen = false;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var srvTask = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                UdpReceiveResult rx;
                try { rx = await server.ReceiveAsync(cts.Token); }
                catch (OperationCanceledException) { break; }

                var (code, mid, token, reqFrame) = CoapUdpTransport.DecodeMessage(rx.Buffer);
                Assert.Equal(CoapUdpTransport.CodePost, code);
                ushort seq = BinaryPrimitives.ReadUInt16LittleEndian(reqFrame.AsSpan(4, 2));
                var cmd = (EspbCtlCmd)reqFrame[6];
                ushort plen = BinaryPrimitives.ReadUInt16LittleEndian(reqFrame.AsSpan(8, 2));
                ReadOnlySpan<byte> pl = reqFrame.AsSpan(10, plen);

                EspbCtlStatus status = EspbCtlStatus.Ok;
                byte[] data = Array.Empty<byte>();
                if (cmd == EspbCtlCmd.UploadBegin)
                {
                    // Explicitly advertise 16-byte max chunk (< 32) to ensure client never exceeds server limit
                    data = new byte[4];
                    BinaryPrimitives.WriteUInt32LittleEndian(data, 16u);
                }
                else if (cmd == EspbCtlCmd.UploadChunk)
                {
                    seenChunks.Add(pl.Length - 4);
                }
                else if (cmd == EspbCtlCmd.UploadCommit)
                {
                    data = pl.Slice(0, 4).ToArray();
                }
                else if (cmd == EspbCtlCmd.Reboot)
                {
                    rebootSeen = true;
                }

                byte[] coapResp = EncodeCoapAck(mid, token, BuildResponseFrame(seq, cmd, status, data));
                await server.SendAsync(coapResp, rx.RemoteEndPoint, cts.Token);
            }
        });

        await using var client = new EspbControlClient(
            new CoapUdpTransport("127.0.0.1", port, "ctl", TimeSpan.FromSeconds(2)));
        byte[] image = new byte[40];
        image[0] = (byte)'E'; image[1] = (byte)'S'; image[2] = (byte)'P'; image[3] = (byte)'B';
        await client.UploadFlashModuleAsync(0x3001u, 1u, image);
        Assert.Equal(new[] { 16, 16, 8 }, seenChunks);

        await client.RebootAsync();
        Assert.True(rebootSeen);

        cts.Cancel();
        await srvTask;
    }

    private static byte[] BuildResponseFrame(ushort seq, EspbCtlCmd cmd, EspbCtlStatus status, byte[] data)
    {
        int plen = 1 + data.Length;
        var frame = new byte[14 + plen];
        frame[0] = EspbCtlConstants.Magic0;
        frame[1] = EspbCtlConstants.Magic1;
        frame[2] = EspbCtlConstants.ProtocolVersion;
        frame[3] = (byte)EspbCtlFrameType.Response;
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(4, 2), seq);
        frame[6] = (byte)cmd;
        frame[7] = 0;
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(8, 2), (ushort)plen);
        frame[10] = (byte)status;
        data.CopyTo(frame.AsSpan(11));
        uint crc = EspbCtlCrc32.Compute(frame.AsSpan(0, 10 + plen));
        BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(10 + plen, 4), crc);
        return frame;
    }

    private static byte[] EncodeCoapAck(ushort mid, byte[] token, byte[] payload)
    {
        var pkt = new byte[4 + token.Length + 3 + payload.Length];
        pkt[0] = (byte)((CoapUdpTransport.CoapVersion << 6) | (CoapUdpTransport.TypeAck << 4) | token.Length);
        pkt[1] = CoapUdpTransport.CodeChanged;
        BinaryPrimitives.WriteUInt16BigEndian(pkt.AsSpan(2, 2), mid);
        token.CopyTo(pkt.AsSpan(4));
        int pos = 4 + token.Length;
        pkt[pos++] = 0xC1; // Content-Format (12), len=1
        pkt[pos++] = 42;   // application/octet-stream
        pkt[pos++] = 0xFF;
        payload.CopyTo(pkt.AsSpan(pos));
        return pkt;
    }

    [Fact]
    public void CtlException_ProvidesHelpfulHintsForBusyAndRollbackErrors()
    {
        var busy = new EspbCtlException(EspbCtlCmd.Stop, EspbCtlStatus.BusyState);
        Assert.Contains("stop_timeout_ms", busy.Hint);

        var refBusy = new EspbCtlException(EspbCtlCmd.Remove, EspbCtlStatus.BusyRefcount);
        Assert.Contains("Cascade", refBusy.Hint);

        var report = new EspbTransErrorReport(EspbCtlStatus.BusyState, true, false, 0x2102u, new[] { 0x2101u });
        var rb = new EspbCtlException(EspbCtlCmd.Switch, EspbCtlStatus.RollbackFailed, report);
        Assert.Contains("stop_timeout_ms", rb.Hint);

        var invalid = new EspbCtlException(EspbCtlCmd.Ping, EspbCtlStatus.Invalid);
        Assert.Null(invalid.Hint);
    }
}
