#if DEBUG
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;
using OpenSynapse.App.Views;
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.DevicePacks;

namespace OpenSynapse.App;

internal sealed class OfflineMouseQa(DevicePackSettings settings, DevicePackWorkspace registry,
    ContentControl content, Func<string, Task> capture)
{
    private sealed class Reader(IOfflineMouseProtocol protocol, Func<byte[], byte[]> reply) : IPackMouseReader
    {
        public Task<PackMouseState> ReadAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(protocol.Replay(reply));
        }
        public void Dispose() { }
    }

    internal Task<DevicePack> ImportAsync(string sample) => ImportAsync(sample, DevicePackImportQa.Sample(sample));

    internal async Task<DevicePack> ImportAsync(string sample, string path, int? percent = null)
    {
        await settings.PreviewAsync(path);
        var pack = settings.Preview ?? throw new InvalidOperationException(sample + " preview");
        if (pack.Category == Core.Devices.DeviceCategory.Mouse && pack.OfflineProtocol is not DeclarativeHidProtocol)
            throw new InvalidOperationException(sample + " did not compile to a shared HID program");
        if (!pack.IsOfflineProtocol || registry.Availability(pack) != PackAvailability.Offline ||
            new DevicePackRow(registry, pack).CanToggle || UsbPackMouse.Supports(pack, pack.Matches[0]))
            throw new InvalidOperationException(sample + " escaped offline mode");
        var first = pack.Fixtures.First(f => f.HasReading);
        var view = ((ContentControl)settings.FindName("Replay")).Content;
        if (first.Keyboard is { } keys)
        {
            if (view is not TextBlock { DataContext: PackKeyboardState shown } || shown != keys ||
                pack.Category != Core.Devices.DeviceCategory.Keyboard || pack.OfflineProtocol is not null)
                throw new InvalidOperationException(sample + " keyboard replay");
            if (sample is "rog-falchion-omni" or "via-akko")
            {
                content.Content = settings;
                await capture(sample);
            }
        }
        else if (view is not PackMousePanel { DataContext: PackMouseViewModel preview } ||
            preview.Editor.CanWrite || preview.Editor.Pack != pack || preview.Editor.State != first.State)
            throw new InvalidOperationException(sample + " missing or stale read-only fixture preview");
        if (percent is { } expected)
        {
            content.Content = settings;
            settings.UpdateLayout();
            var text = view switch
            {
                TextBlock keyboard => keyboard.Text,
                PackMousePanel mouse when mouse.FindName("Battery") is TextBlock battery => battery.Text,
                _ => string.Empty,
            };
            if (!text.Contains($"{expected}%", StringComparison.Ordinal))
                throw new InvalidOperationException(sample + " displayed battery: " + text);
            await capture(sample);
        }
        var caps = pack.Capabilities;
        if (HasVector("set-stage") != caps.CanSwitchStage || HasVector("set-rate") != (caps.PollingRates.Count > 0) ||
            HasVector("set-dpi") != caps.EncodeCurrentDpi)
            throw new InvalidOperationException(sample + " encoder fixture coverage");
        bool HasVector(string id) => pack.Fixtures.Any(f => f.Id == id && f.State is null);
        await settings.InstallPreviewAsync();
        var loaded = registry.Installed.Single(item => item.Pack.Id == pack.Id);
        var restored = loaded.Pack.Fixtures.First(f => f.HasReading).Keyboard;
        if (loaded.Enabled || !loaded.Pack.IsOfflineProtocol || loaded.Pack.Category != pack.Category ||
            (restored is null ? null : restored with { Keys = first.Keyboard?.Keys }) != first.Keyboard ||
            !(restored?.Keys ?? []).SequenceEqual(first.Keyboard?.Keys ?? []))
            throw new InvalidOperationException(sample + " reload");
        if (percent.HasValue)
        {
            try { await registry.SetEnabledAsync(pack.Id, true); throw new InvalidOperationException(sample + " enabled"); }
            catch (InvalidDataException error) when (error.Message == "manifest.json.match: not-admitted") { }
        }
        await registry.UninstallAsync(pack.Id);
        return loaded.Pack;
    }

    internal async Task ShowAsync(DevicePack pack, Func<byte[], byte[]> reply, string name, Func<PackMouseViewModel, bool> check)
    {
        var document = ProfileDocument.CreateDefault();
        var endpoint = FixtureMouse.Endpoint(pack.Name, name) with { Open = () => new Reader(pack.OfflineProtocol!, reply) };
        var session = new PackMouseSession(pack, endpoint, 1, _ => { });
        using var editor = new PackMouseEditor(session, new(), () => document, _ => document.ActiveProfileName,
            () => PowerSourceKind.Battery, _ => throw new InvalidOperationException("Saving a replay"));
        using var mouse = new PackMouseViewModel(editor);
        await editor.RefreshAsync();
        var panel = new PackMousePanel { DataContext = mouse };
        content.Content = new StackPanel
        {
            Margin = new(24), Spacing = 14,
            Children = { new TextBlock { Text = pack.Name, FontSize = 24, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = AppStrings.Text("PackOffline"), TextWrapping = TextWrapping.Wrap }, panel },
        };
        await capture(name);
        if (editor.CanWrite || session.Error is not null || mouse.DpiStagesWriteVisibility == Visibility.Visible ||
            mouse.PollingWriteVisibility == Visibility.Visible || document.Devices.Count != 0 || !check(mouse))
            throw new InvalidOperationException(name + " offline panel: " + mouse.StatusText + " " + mouse.SummaryText);
    }

    internal static void Reject(Action action, string code)
    {
        try { action(); }
        catch (InvalidDataException ex) when (ex.Message == code) { return; }
        catch (ArgumentOutOfRangeException ex) when (ex.ParamName == code) { return; }
        throw new InvalidOperationException("Expected rejection: " + code);
    }
}
#endif
