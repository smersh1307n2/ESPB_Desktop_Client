using System.Buffers.Binary;

namespace Espb.ControlClient.Protocol;

public sealed record EspbCtlResponseFrame(
    ushort Seq,
    EspbCtlCmd Cmd,
    byte Flags,
    EspbCtlStatus Status,
    byte[] Data);

public static class EspbCtlFrameCodec
{
    public static byte[] EncodeRequest(ushort seq, EspbCtlCmd cmd, ReadOnlySpan<byte> payload, byte flags = 0)
    {
        if (payload.Length > ushort.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(payload), "Payload exceeds 65535 bytes.");
        }

        var frame = new byte[EspbCtlConstants.FrameOverhead + payload.Length];
        frame[0] = EspbCtlConstants.Magic0;
        frame[1] = EspbCtlConstants.Magic1;
        frame[2] = EspbCtlConstants.ProtocolVersion;
        frame[3] = (byte)EspbCtlFrameType.Request;
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(4, 2), seq);
        frame[6] = (byte)cmd;
        frame[7] = flags;
        BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(8, 2), (ushort)payload.Length);
        payload.CopyTo(frame.AsSpan(EspbCtlConstants.HeaderSize));
        uint crc = EspbCtlCrc32.Compute(frame.AsSpan(0, EspbCtlConstants.HeaderSize + payload.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(
            frame.AsSpan(EspbCtlConstants.HeaderSize + payload.Length, 4), crc);
        return frame;
    }

    public static EspbCtlResponseFrame DecodeResponse(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < EspbCtlConstants.FrameOverhead + 1)
        {
            throw new InvalidDataException($"Frame too short: {frame.Length} bytes.");
        }
        if (frame[0] != EspbCtlConstants.Magic0 ||
            frame[1] != EspbCtlConstants.Magic1 ||
            frame[2] != EspbCtlConstants.ProtocolVersion ||
            frame[3] != (byte)EspbCtlFrameType.Response)
        {
            throw new InvalidDataException("Invalid ESPB CTL response header.");
        }

        ushort seq = BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(4, 2));
        var cmd = (EspbCtlCmd)frame[6];
        byte flags = frame[7];
        ushort payloadLen = BinaryPrimitives.ReadUInt16LittleEndian(frame.Slice(8, 2));
        if (payloadLen < 1 || frame.Length != EspbCtlConstants.FrameOverhead + payloadLen)
        {
            throw new InvalidDataException($"Payload length mismatch: got {frame.Length}, expected {EspbCtlConstants.FrameOverhead + payloadLen}.");
        }

        int bodyLen = EspbCtlConstants.HeaderSize + payloadLen;
        uint expectedCrc = BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(bodyLen, 4));
        uint actualCrc = EspbCtlCrc32.Compute(frame.Slice(0, bodyLen));
        if (expectedCrc != actualCrc)
        {
            throw new InvalidDataException($"CRC mismatch: actual=0x{actualCrc:X8} expected=0x{expectedCrc:X8}.");
        }

        var status = (EspbCtlStatus)frame[EspbCtlConstants.HeaderSize];
        byte[] data = payloadLen > 1
            ? frame.Slice(EspbCtlConstants.HeaderSize + 1, payloadLen - 1).ToArray()
            : Array.Empty<byte>();
        return new EspbCtlResponseFrame(seq, cmd, flags, status, data);
    }
}
