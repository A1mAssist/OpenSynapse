using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

/// <summary>Creates gamepad sessions over the app-owned Razer feature transport.</summary>
public sealed class RazerGamepadSessionFactory
{
    private readonly IRazerFeatureTransport _transport;

    public RazerGamepadSessionFactory(IRazerFeatureTransport transport)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
    }

    public RazerGamepadViewModel Create(
        RazerGamepadConnection connection,
        Action<string>? diagnostic = null,
        Func<ProfileDocument>? getProfile = null,
        Func<CancellationToken, Task<bool>>? saveProfileAsync = null)
    {
        var service = new RazerGamepadService(
            _transport,
            connection.DevicePath,
            TimeSpan.FromMilliseconds(20),
            diagnostic,
            connection.ProductId,
            connection.RawProductId,
            connection.Link);
        return new RazerGamepadViewModel(connection, service, getProfile, saveProfileAsync);
    }
}
