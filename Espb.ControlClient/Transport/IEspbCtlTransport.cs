namespace Espb.ControlClient.Transport;

/// <summary>
/// Abstraction over any transport carrying raw espb_mgr_ctl frames (CoAP/UDP, TCP, BLE GATT, UART).
/// </summary>
public interface IEspbCtlTransport : IAsyncDisposable
{
    Task<byte[]> SendFrameAsync(ReadOnlyMemory<byte> requestFrame, CancellationToken cancellationToken = default);
}
