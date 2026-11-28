#if DEBUG
using Microsoft.UI.Xaml;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerBleDeviceViewModel
{
    internal static async Task VerifyOptionalReadRecoveryAsync()
    {
        await using var vm = new RazerBleDeviceViewModel(new RazerBleDevice("qa-ble-optional", "QA BLE"));
        var transport = new OptionalReadQaTransport();
        vm._service = new RazerBleDeviceService(new RazerBleSession(transport, retryDelay: TimeSpan.Zero), "QA BLE");
        var visible = true;
        await vm.LoadExtraAsync(() => Task.FromException<bool>(new InvalidOperationException("busy")),
            _ => visible = true, () => visible = false);
        Require(visible && vm.HasError && !vm.IsBusy, "BLE failed read hid a known setting.");
        await vm.LoadExtraAsync(() => Task.FromCanceled<bool>(new CancellationToken(true)),
            _ => visible = true, () => visible = false);
        Require(visible && !vm.IsBusy, "BLE cancellation hid a known setting.");
        await vm.LoadExtraAsync(() => Task.FromException<bool>(new NotSupportedException()),
            _ => visible = true, () => visible = false);
        Require(!visible, "BLE unsupported setting was retained.");
        await vm.LoadExtraAsync(() => Task.FromResult(true), _ => visible = true, () => visible = false);
        Require(visible && !vm.HasError, "BLE optional read could not recover.");

        vm.LightingVisibility = vm.DpiStagesVisibility = vm.ScrollVisibility = vm.PowerVisibility = Visibility.Visible;
        vm.ApplyDpiStages(new RazerBleDpiStages(3,
            [new(1, 800, 800, 0), new(2, 1600, 1600, 0), new(3, 3200, 3200, 0)]));
        vm._profileIds = [1, 2];
        vm.SelectedProfileIndex = 1;
        vm.ProfilesVisibility = Visibility.Visible;
        await vm.LoadLightingAsync();
        await vm.LoadDpiStagesAsync();
        await vm.LoadScrollAsync();
        await vm.LoadPowerAsync();
        await vm.LoadProfilesAsync();
        Require(vm.LightingVisibility == Visibility.Visible && vm.DpiStagesVisibility == Visibility.Visible &&
            vm.ScrollVisibility == Visibility.Visible && vm.PowerVisibility == Visibility.Visible && vm.ActiveDpiStage == 3 &&
            vm.ProfilesVisibility == Visibility.Visible && vm.SelectedProfileIndex == 1 && vm._profileIds.Count == 2,
            "BLE transient read cleared existing controls or DPI selection.");

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }

    private sealed class OptionalReadQaTransport : IRazerBleTransport
    {
        public Task<byte[]?> ExchangeAsync(ReadOnlyMemory<byte> frame, TimeSpan timeout, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("QA temporary read failure");
        public void Dispose() { }
    }
}
#endif
