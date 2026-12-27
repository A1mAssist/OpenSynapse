using Microsoft.UI.Xaml;
#if DEBUG
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;
#endif

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private async void SaveKeyboardMappingPolicyClick(object sender, RoutedEventArgs e) =>
        await (((sender as FrameworkElement)?.DataContext as ViewModels.RazerHidDeviceViewModel ??
            SelectedRazerHidDevice)?.SaveKeyboardMappingPolicyAsync(Host?.LifetimeToken ?? default) ?? Task.CompletedTask);

    private async void SaveKeyboardMappingToOnboardClick(object sender, RoutedEventArgs e) =>
        await (((sender as FrameworkElement)?.DataContext as ViewModels.RazerHidDeviceViewModel ??
            SelectedRazerHidDevice)?.SaveKeyboardMappingToOnboardAsync(Host?.LifetimeToken ?? default) ?? Task.CompletedTask);

#if DEBUG
    internal static async Task<FrameworkElement> CreateKeyboardMappingPreviewAsync()
    {
        var transport = new KeyboardMappingPreviewTransport();
        var service = new RazerHidDeviceService(RazerHidDeviceCatalog.BuiltIn, transport);
        var connection = new RazerHidDeviceConnection(RazerHidDeviceCatalog.BuiltIn.Find(0x1532, 0x0227)!,
            "keyboard-preview", "keyboard-preview", RazerHidEndpointState.Resolved,
            new HashSet<RazerHidBackendCapability>
            {
                RazerHidBackendCapability.MappingRead, RazerHidBackendCapability.MappingWrite,
                RazerHidBackendCapability.OnboardProfileRead, RazerHidBackendCapability.OnboardProfileWrite,
            }, new Dictionary<RazerHidLedZone, RazerHidLightingZoneCapabilities>(), null);
        var document = ProfileDocument.CreateDefault();
        document.Global.Keyboard.ButtonMappings = [new() { ButtonId = 4, FunctionId = 2, FunctionData = [0, 5] }];
        var machine = new MachineSettings();
        var status = new TextBlock { Text = "READY" };
        AutomationProperties.SetAutomationId(status, "KeyboardMappingPreviewStatus");
        var profileSaves = 0;
        var machineSaves = 0;
        void Update() => status.Text = $"MACHINE {machineSaves} PROFILE {profileSaves} SLOT {transport.Active}";
        var viewModel = new RazerHidDeviceViewModel(service, connection,
            getActiveProfile: () => document.Profiles[document.ActiveProfileName],
            saveProfileAsync: _ => { profileSaves++; Update(); return Task.FromResult(true); },
            getProfileDocument: () => document)
        {
            KeyboardMappingPolicy = new(() => machine,
                _ => { machineSaves++; Update(); return Task.FromResult(true); }, WindowsLogonSession.ReadId()),
        };
        await viewModel.LoadOnboardProfilesAsync();
        var page = new DevicesPage();
        page.Shutdown();
        var root = new StackPanel { Spacing = 16, Padding = new Thickness(24) };
        root.Children.Add(new TextBlock { Text = "Keyboard mapping · startup and onboard slots", FontSize = 24 });
        root.Children.Add(status);
        foreach (var card in new[] { page.KeyboardMappingPolicyCard, page.KeyboardMappingOnboardCard })
        {
            page.RazerHidDevicePanel.Children.Remove(card);
            card.DataContext = viewModel;
            root.Children.Add(card);
        }
        root.Unloaded += async (_, _) => await viewModel.DisposeAsync();
        return new ScrollViewer { Content = root, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    }

    internal sealed class KeyboardMappingPreviewTransport : IRazerFeatureTransport
    {
        internal byte Active = 1;
        internal byte? Unreadable;
        internal byte[]? KeyList;
        internal byte[]? ButtonList;
        internal int Writes;
        private readonly Dictionary<(byte Profile, byte Button, byte Layer), byte[]> _keys = new();
        internal void Seed(byte profile, RazerHidButtonAssignment key) =>
            _keys[(profile, key.ButtonId, key.Mode)] = [key.FunctionId, (byte)key.Data.Count, .. key.Data];

        public Task<byte[]> QueryAsync(string path, byte transaction, byte size, byte commandClass, byte command,
            ReadOnlyMemory<byte> arguments, TimeSpan wait, CancellationToken token,
            bool allowRemainingPacketsMismatch = false) => throw new NotSupportedException();
        public Task<byte[]> QueryPreparedAsync(string path, ReadOnlyMemory<byte> request, TimeSpan wait,
            CancellationToken token, bool allowRemainingPacketsMismatch = false)
        {
            token.ThrowIfCancellationRequested();
            var bytes = request.ToArray();
            byte[] args = (bytes[7], bytes[8]) switch
            {
                (5, 0x80) or (5, 0x8A) => new byte[] { 3 },
                (5, 0x81) => new byte[] { 3, 1, 2, 3 },
                (5, 0x84) => [Active],
                (5, 0x04) => [],
                (2, 0x8F) when KeyList is not null => [Active, bytes[10], .. KeyList],
                (2, 0x84) when ButtonList is not null => [(byte)ButtonList.Length, .. ButtonList],
                (2, 0x8C) when ButtonList?.Contains(bytes[10]) == true => [bytes[9], bytes[10], bytes[11], 2, 2, 0, 5],
                (2, 0x8D) when bytes[10] != Unreadable => [bytes[9], bytes[10], bytes[11],
                    .. _keys.GetValueOrDefault((bytes[9], bytes[10], bytes[11]), [2, 2, 0, 4])],
                (2, 0x0D) => [],
                _ => throw new NotSupportedException(),
            };
            if (bytes[7] == 5 && bytes[8] == 4) Active = bytes[9];
            if (bytes[7] == 2 && bytes[8] == 0x0D)
            {
                Writes++;
                _keys[(bytes[9], bytes[10], bytes[11])] = bytes.AsSpan(12, 2 + bytes[13]).ToArray();
            }
            bytes[1] = 2;
            if (bytes[7] == 2 && bytes[8] is 0x8F or 0x84 or 0x8C) bytes[6] = (byte)args.Length;
            Array.Clear(bytes, 9, 80);
            args.CopyTo(bytes, 9);
            bytes[89] = RazerFeatureReport.CalculateCrc(bytes);
            return Task.FromResult(bytes);
        }
    }
#endif
}
