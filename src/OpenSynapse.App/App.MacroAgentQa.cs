#if DEBUG
using System.Text;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.ViewModels;
using OpenSynapse.App.Views;
using OpenSynapse.Windows.Input;

namespace OpenSynapse.App;

public partial class App
{
    private bool TryLaunchMacroAgentQa()
    {
        if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_MACRO_AGENT_QA") != "1") return false;
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_TEST_INSTANCE")))
            throw new InvalidOperationException("Macro agent QA requires isolated storage.");
        var window = new Window { Title = "OpenSynapse · Macro agent QA" };
        window.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(1100, 800));
        window.Activate();
        _ = LoadMacroAgentQaAsync(window);
        return true;
    }

    private async Task LoadMacroAgentQaAsync(Window window)
    {
        try
        {
            var profiles = await ProfilesPage.CreateProfileQaAsync();
            var model = (MainViewModel)profiles.DataContext;
            model.Macros.SetMacroDispatcher(Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread());
            var running = false;
            var allowStart = false;
            var client = new ElevatedMacroClient(_ => running
                ? Task.FromResult<Stream>(new MacroAgentQaStream())
                : throw new IOException("QA agent is offline."));
            var sink = new ElevatedMacroInputSink(client, new KeypadQaSink(), _ =>
                Task.FromResult(running = allowStart));
            model.Macros.SetElevatedInputSink(sink);
            await sink.TryEnableAsync();
            allowStart = true;
            var page = new MacrosPage { DataContext = model, RequestedTheme = ElementTheme.Dark };
            Localized.RefreshTree(page);
            window.Content = new Border { Background = (Brush)Resources["CanvasBrush"], Child = page };
            window.Closed += (_, _) => { model.Macros.Dispose(); client.Dispose(); };
        }
        catch (Exception exception)
        {
            window.Content = new TextBlock { Text = exception.ToString(), TextWrapping = TextWrapping.Wrap };
        }
    }

    private sealed class MacroAgentQaStream() : MemoryStream(Encoding.UTF8.GetBytes(
        JsonSerializer.Serialize(new ElevatedMacroResponse
        { Ok = true, IntegrityLevel = ProcessIntegrityLevel.High }) + "\n"))
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken token = default) =>
            ValueTask.CompletedTask;
    }
}
#endif
