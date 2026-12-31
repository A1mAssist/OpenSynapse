using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

/// <summary>
/// Raw duplex HID endpoint for the BlackWidow 02B3/02B4 OLED flash interface.
/// Unlike the 91-byte feature channel used by OLED settings, this interface receives
/// the 65-byte write ([report id 0, 64-byte command]) and returns a 64-byte response
/// whose first two bytes are [command, status].
/// </summary>
internal sealed class RazerOledFlashTransport : IRazerOledFlashTransport
{
    private static readonly PackJson Plan = HidDuplexSettings.Data["flash"]
        .Object("writeIntervalMs", "replyTimeoutMs");
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(Plan["replyTimeoutMs"].Integer(1, 5000));
    private readonly HidDuplexSession _session;
    private readonly Action<string>? _diagnostic;

    internal RazerOledFlashTransport(string devicePath, Action<string>? diagnostic = null,
        Func<string, int, IHidDuplexChannel>? open = null)
    {
        _session = new(devicePath, OledFlashWire.ResponseLength,
            "The OLED flash HID input channel closed while awaiting a response.",
            RazerPeripheralFirmwareMaintenance.EnterEndpointOperation, open,
            writeIntervalMs: Plan["writeIntervalMs"].Integer(1, 100));
        _diagnostic = diagnostic;
        _diagnostic?.Invoke($"OLED flash HID opened: path={RazerFeatureTransport.DescribeDevicePath(devicePath)}");
    }

    public async Task<byte[]?> ExchangeAsync(byte[] outputReport, Func<byte[], bool> isMatch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(outputReport);
        ArgumentNullException.ThrowIfNull(isMatch);
        try
        {
            var reply = await _session.QueryAsync(outputReport,
                data => data.Length >= OledFlashWire.ResponseLength && isMatch(data) ? data : null,
                Timeout, cancellationToken).ConfigureAwait(false);
            if (reply is null) _diagnostic?.Invoke($"OLED flash HID timeout: tx={Convert.ToHexString(outputReport)}");
            return reply;
        }
        catch (IOException exception)
        {
            _diagnostic?.Invoke($"OLED flash HID exchange failed: {exception.Message}");
            throw;
        }
    }

    public ValueTask DisposeAsync() => _session.DisposeAsync();
}
