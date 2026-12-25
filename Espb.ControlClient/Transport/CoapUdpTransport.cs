using System.Buffers.Binary;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace Espb.ControlClient.Transport;

/// <summary>
/// Minimal RFC 7252 CoAP v1 UDP client transport carrying espb_mgr_ctl frames in CON POST /&lt;uriPath&gt;.
/// </summary>
public sealed class CoapUdpTransport : IEspbCtlTransport
{
    public const byte CoapVersion = 1;
    public const byte TypeCon = 0;
    public const byte TypeNon = 1;
    public const byte TypeAck = 2;
    public const byte CodePost = 0x02;     // 0.02
    public const byte CodeChanged = 0x44;  // 2.04
    public const byte CodeContent = 0x45;  // 2.05
    public const byte OptionUriPath = 11;
    public const byte OptionContentFormat = 12;
    public const byte ContentFormatOctetStream = 42;

    private readonly UdpClient _udp;
    private readonly string _uriPath;
    private readonly TimeSpan _timeout;
    private readonly int _maxAttempts;
    private ushort _nextMid;
    private bool _disposed;

    public CoapUdpTransport(
        string host,
        int port = 5683,
        string uriPath = "ctl",
        TimeSpan? timeout = null,
        int maxAttempts = 3)
    {
        if (string.IsNullOrWhiteSpace(host)) throw new ArgumentException("Host is required.", nameof(host));
        if (port is <= 0 or > 65535) throw new ArgumentOutOfRangeException(nameof(port));
        if (maxAttempts < 1) throw new ArgumentOutOfRangeException(nameof(maxAttempts));

        _udp = new UdpClient();
        _udp.Connect(host, port);
        _uriPath = uriPath.Trim('/');
        _timeout = timeout ?? TimeSpan.FromSeconds(2);
        _maxAttempts = maxAttempts;
        _nextMid = (ushort)RandomNumberGenerator.GetInt32(1, 65535);
    }

    public async Task<byte[]> SendFrameAsync(ReadOnlyMemory<byte> requestFrame, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ushort mid = unchecked(++_nextMid);
        byte[] token = RandomNumberGenerator.GetBytes(4);
        byte[] packet = EncodePostRequest(mid, token, _uriPath, requestFrame.Span);

        Exception? lastError = null;
        for (int attempt = 1; attempt <= _maxAttempts; attempt++)
        {
            await _udp.SendAsync(packet, cancellationToken).ConfigureAwait(false);
            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attemptCts.CancelAfter(_timeout);
            try
            {
                while (true)
                {
                    var rx = await _udp.ReceiveAsync(attemptCts.Token).ConfigureAwait(false);
                    var (code, rxMid, rxToken, payload) = DecodeMessage(rx.Buffer);
                    if (rxMid != mid || !rxToken.AsSpan().SequenceEqual(token))
                    {
                        continue; // stale/unrelated datagram
                    }
                    if (code != CodeChanged && code != CodeContent)
                    {
                        throw new InvalidOperationException($"CoAP server returned error code {code >> 5}.{code & 0x1F:00}.");
                    }
                    return payload;
                }
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                lastError = new TimeoutException($"CoAP POST /{_uriPath} timed out (attempt {attempt}/{_maxAttempts}).", ex);
            }
        }
        throw lastError ?? new TimeoutException($"CoAP POST /{_uriPath} failed.");
    }

    public static byte[] EncodePostRequest(ushort messageId, ReadOnlySpan<byte> token, string uriPath, ReadOnlySpan<byte> payload)
    {
        if (token.Length > 8) throw new ArgumentOutOfRangeException(nameof(token));
        var segments = string.IsNullOrEmpty(uriPath)
            ? Array.Empty<string>()
            : uriPath.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);

        using var ms = new MemoryStream(4 + token.Length + 16 + payload.Length);
        ms.WriteByte((byte)((CoapVersion << 6) | (TypeCon << 4) | (token.Length & 0x0F)));
        ms.WriteByte(CodePost);
        Span<byte> midBuf = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(midBuf, messageId);
        ms.Write(midBuf);
        ms.Write(token);

        int prevOpt = 0;
        foreach (string seg in segments)
        {
            byte[] sb = Encoding.UTF8.GetBytes(seg);
            int delta = OptionUriPath - prevOpt;
            prevOpt = OptionUriPath;
            WriteOptionHeader(ms, delta, sb.Length);
            ms.Write(sb);
        }

        // Option 12 (Content-Format: application/octet-stream = 42)
        WriteOptionHeader(ms, OptionContentFormat - prevOpt, 1);
        ms.WriteByte(ContentFormatOctetStream);
        if (payload.Length > 0)
        {
            ms.WriteByte(0xFF);
            ms.Write(payload);
        }
        return ms.ToArray();
    }

    private static void WriteOptionHeader(Stream ms, int delta, int length)
    {
        int dNib = delta < 13 ? delta : delta < 269 ? 13 : 14;
        int lNib = length < 13 ? length : length < 269 ? 13 : 14;
        ms.WriteByte((byte)((dNib << 4) | lNib));
        if (dNib == 13) ms.WriteByte((byte)(delta - 13));
        else if (dNib == 14)
        {
            Span<byte> b = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(b, (ushort)(delta - 269));
            ms.Write(b);
        }
        if (lNib == 13) ms.WriteByte((byte)(length - 13));
        else if (lNib == 14)
        {
            Span<byte> b = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(b, (ushort)(length - 269));
            ms.Write(b);
        }
    }

    public static (byte Code, ushort MessageId, byte[] Token, byte[] Payload) DecodeMessage(ReadOnlySpan<byte> pkt)
    {
        if (pkt.Length < 4) throw new InvalidDataException("CoAP packet shorter than 4 bytes.");
        int ver = (pkt[0] >> 6) & 0x03;
        int tkl = pkt[0] & 0x0F;
        if (ver != CoapVersion || tkl > 8 || pkt.Length < 4 + tkl)
        {
            throw new InvalidDataException("Invalid CoAP packet header.");
        }
        byte code = pkt[1];
        ushort mid = BinaryPrimitives.ReadUInt16BigEndian(pkt.Slice(2, 2));
        byte[] token = tkl > 0 ? pkt.Slice(4, tkl).ToArray() : Array.Empty<byte>();
        int pos = 4 + tkl;
        while (pos < pkt.Length)
        {
            byte b = pkt[pos];
            if (b == 0xFF)
            {
                return (code, mid, token, pkt.Slice(pos + 1).ToArray());
            }
            pos++;
            int dNib = (b >> 4) & 0x0F;
            int lNib = b & 0x0F;
            if (dNib == 13) pos += 1;
            else if (dNib == 14) pos += 2;
            else if (dNib == 15) throw new InvalidDataException("Reserved CoAP option delta.");

            int optLen;
            if (lNib < 13) optLen = lNib;
            else if (lNib == 13) { optLen = 13 + pkt[pos]; pos += 1; }
            else if (lNib == 14) { optLen = 269 + BinaryPrimitives.ReadUInt16BigEndian(pkt.Slice(pos, 2)); pos += 2; }
            else throw new InvalidDataException("Reserved CoAP option length.");

            pos += optLen;
            if (pos > pkt.Length) throw new InvalidDataException("Truncated CoAP option value.");
        }
        return (code, mid, token, Array.Empty<byte>());
    }

    public ValueTask DisposeAsync()
    {
        if (!_disposed)
        {
            _disposed = true;
            _udp.Dispose();
        }
        return ValueTask.CompletedTask;
    }
}
