#if DEBUG
using System.IO.Compression;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;
using OpenSynapse.App.Views;
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Storage;

namespace OpenSynapse.App;

internal static class PackAuthorQa
{
    internal static async Task RunAsync(DevicePackSettings settings, MainViewModel model, Func<string, Task> capture)
    {
        PackAuthorCoreQa.Run();
        var source = (PackMouseEditor)model.PackMice.Rows[0].Editor;
        var traces = model.PackMice.Editors().ToDictionary(e => e.Session.Fixture!, e => e.Session.Fixture!.Trace.ToArray());
        var oldContext = settings.DataContext;
        settings.DataContext = model;
        var studio = (PackAuthorStudio)settings.FindName("Author");
        var documents = (ComboBox)studio.FindName("Documents");
        var sections = (ComboBox)studio.FindName("Sections");
        var sources = (ComboBox)studio.FindName("Sources");
        var fields = (StackPanel)studio.FindName("Fields");
        var save = (Button)studio.FindName("Save");
        var feedback = (InfoBar)studio.FindName("Feedback");
        var replay = (ContentControl)settings.FindName("Replay");
        var output = AppDataPaths.Combine($"{Guid.NewGuid():N}.osdevice");
        async Task InvokeAsync(FrameworkElement parent, string button)
        {
            settings.UpdateLayout();
            var target = (Button)parent.FindName(button);
            var invoked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            target.Click += Click;
            void Click(object sender, RoutedEventArgs args) => invoked.TrySetResult();
            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(target);
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            await invoked.Task.WaitAsync(TimeSpan.FromSeconds(3));
            target.Click -= Click;
        }
        TextBox Field(string key) => fields.Children.OfType<Grid>().SelectMany(row => row.Children.OfType<TextBox>())
            .Single(input => AutomationProperties.GetAutomationId(input) == "PackField." + key);

        await InvokeAsync(settings, "AuthorButton");
        Check(studio.IsOpen && sources.Items.Count == 3 && sources.SelectedItem.ToString()!.Contains(source.Device.Name),
            $"Live source: {studio.IsOpen}, {sources.Items.Count}, {sources.SelectedItem}, {source.Device.Name}");
        await studio.StartAsync();
        await studio.VerifyAsync();
        Check(studio.Sample?.State == source.State && replay.Content is PackMousePanel { DataContext: PackMouseViewModel
            { Editor.CanWrite: false, Editor.State.Stages.ActiveStage: 3 } } && save.IsEnabled, "Native snapshot: " + feedback.Message);
        Field("version").Text = "1.1.0";
        Check(studio.Verified is null && !save.IsEnabled && replay.Content is null, "Stale draft survived edit");
        await InvokeAsync(studio, "AddKey");
        Field("label").Text = "Test";
        await InvokeAsync(studio, "AddView");
        await InvokeAsync(studio, "AddLed");
        await InvokeAsync(studio, "AddLed");
        Field("x").Text = "0";
        await studio.VerifyAsync();
        await studio.ExportAsync(output);
        Check(studio.Verified is null && !save.IsEnabled && feedback.Message.Contains("duplicate-led") && !File.Exists(output),
            "Bad LED layout exported");
        Field("x").Text = "1";
        await studio.VerifyAsync();
        Check(studio.Verified is { Views.Count: 2, Lighting.Leds.Count: 2 } &&
            ((Viewbox)studio.FindName("LedMap")).Child is Grid { Children.Count: 2 } &&
            ((StackPanel)settings.FindName("PreviewActions")).Visibility == Visibility.Collapsed, "Author map: " + feedback.Message);
        await capture("author-layout");
        await studio.ExportAsync(output);
        studio.Close();
        await settings.PreviewAsync(output);
        Check(settings.Preview is { Version.Minor: 1, Lighting.Leds.Count: 2 } edited && edited.Views[0].Buttons[0].Label == "Test" &&
            source.Pack.Views.Count == 0 && source.Pack.Lighting is null, "Layout round trip changed installed package");
        await InvokeAsync(settings, "CancelButton");

        var battery = AppDataPaths.Combine($"{Guid.NewGuid():N}.osdevice");
        ZipFile.CreateFromDirectory(Path.Combine(AppContext.BaseDirectory, "DevicePackQa", "battery"), battery);
        await settings.PreviewAsync(battery);
        await InvokeAsync(settings, "AuthorButton");
        await studio.StartAsync();
        documents.SelectedItem = "protocol.json";
        sections.SelectedItem = "operations.battery.get.response.fields[0]";
        Field("offset").Text = "0";
        await studio.VerifyAsync();
        Check(feedback.Message.Contains("overlap") && !save.IsEnabled, "Bypassed response field validation");
        Field("offset").Text = "2";
        documents.SelectedItem = "fixtures/charging.json";
        sections.SelectedItem = "steps[0]";
        Field("response").Text = "00812601";
        await studio.VerifyAsync();
        Check(feedback.Message.Contains("state-mismatch") && !save.IsEnabled, "Skipped vector verification");
        sections.SelectedItem = "expect";
        Field("percent").Text = "38";
        await studio.VerifyAsync();
        Check(studio.Verified is { Fixtures.Count: 3 } verified && model.DevicePacks.Availability(verified) == PackAvailability.Offline &&
            replay.Content is PackMousePanel { DataContext: PackMouseViewModel { Editor.CanWrite: false, BatteryPercent: 38 } },
            "Edited vector preview: " + feedback.Message);
        await capture("author-vector");
        await studio.ExportAsync(output);
        studio.Close();
        Check(replay.Content is PackMousePanel { DataContext: PackMouseViewModel { BatteryPercent: 73 } }, "Mutated original import");
        await settings.PreviewAsync(output);
        Check(replay.Content is PackMousePanel { DataContext: PackMouseViewModel { BatteryPercent: 38 } } &&
            model.DevicePacks.Installed is [{ Enabled: true, Pack.Version.Minor: 0 }] && model.PackMice.Rows.Count == 2 &&
            traces.All(entry => entry.Key.Trace.SequenceEqual(entry.Value)), "Authoring touched a device, installed a package or changed vector semantics");
        await InvokeAsync(settings, "CancelButton");
        settings.DataContext = oldContext;
    }

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException("Device pack studio: " + label);
    }
}
#endif
