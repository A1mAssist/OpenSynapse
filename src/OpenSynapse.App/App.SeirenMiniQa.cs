#if DEBUG
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.ViewModels;
using OpenSynapse.App.Views.DevicePanels;
using OpenSynapse.Core.Audio;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App;

public partial class App
{
    private Window? _seirenMiniQaWindow;

    private bool TryLaunchSeirenMiniQa()
    {
        if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_SEIREN_MINI_QA") != "1") return false;
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_TEST_INSTANCE")))
            throw new InvalidOperationException("Seiren Mini QA requires an isolated instance.");

        var profile = ProfileDocument.CreateDefault();
        var controller = new SeirenMiniQaController();
        var saves = 0;
        var failSave = false;
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(status, "QaSeirenResult");
        var vm = new RazerHeadsetAudioViewModel(new("qa-no-hardware", 0x056A, "Razer Seiren V3 Mini", 65,
            "{15173557-1e9b-47f8-901b-3d9bda028c10}", RazerHeadsetAudioTransport.Protocol25Feature65,
            HasControlInterface: false), getActiveProfile: () => profile,
            saveProfileAsync: _ => { saves++; return Task.FromResult(!failSave); }, seirenMiniController: controller);
        var session = new HeadsetAudioSession(vm);
        var panel = new HeadsetAudioPanel { DataContext = vm, QaSession = session };
        var root = new StackPanel { Padding = new Thickness(24), Spacing = 16,
            Background = (Brush)Resources["CanvasBrush"] };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var (id, label, mode) in new[] {
            ("QaSeirenReady", "正常", "ready"), ("QaSeirenMissing", "缺组件", "missing"),
            ("QaSeirenReject", "拒绝写入", "reject"), ("QaSeirenRollback", "回滚失败", "rollback"),
            ("QaSeirenSaveFailure", "保存失败", "save-failure") })
        {
            var button = new Button { Content = label, Style = (Style)Resources["SecondaryButtonStyle"] };
            AutomationProperties.SetAutomationId(button, id);
            button.Click += async (_, _) => await session.RunAsync(async (model, token) =>
            {
                controller.Mode = mode;
                failSave = mode == "save-failure";
                await model.LoadAsync(token);
            });
            buttons.Children.Add(button);
        }
        root.Children.Add(buttons);
        root.Children.Add(status);
        root.Children.Add(panel);
        void Snapshot()
        {
            var saved = profile.Devices.GetValueOrDefault("1532:056A")?.Headset;
            status.Text = $"HID=false · hardware={controller.State.VolumePercent}%/{controller.State.Muted}/{controller.State.SampleRate} " +
                $"writes={controller.Writes} saves={saves} profile={saved?.MicrophoneVolumePercent}/{saved?.MicrophoneMute}/{saved?.MicrophoneSampleRate}";
        }
        vm.PropertyChanged += (_, _) => Snapshot();
        _seirenMiniQaWindow = new Window { Title = "OpenSynapse Seiren Mini QA", Content = new ScrollViewer { Content = root } };
        _seirenMiniQaWindow.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(900, 1000));
        _seirenMiniQaWindow.Closed += async (_, _) => await session.StopAsync();
        root.Loaded += async (_, _) => await session.RunAsync((model, token) => model.LoadAsync(token));
        _seirenMiniQaWindow.Activate();
        Snapshot();
        return true;
    }

    private sealed class SeirenMiniQaController : ISeirenMiniAudioController
    {
        internal string Mode = "ready";
        internal SeirenMiniAudioState State = new(70, false, 48000);
        internal int Writes;
        public Task<SeirenMiniAudioStatus> ReadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Mode == "missing" ? new SeirenMiniAudioStatus(null, "SeirenMiniDriverMissing") : new(State));
        public async Task<SeirenMiniAudioStatus> ApplyAsync(SeirenMiniAudioChange change, CancellationToken cancellationToken = default)
        {
            change.Validate();
            await Task.Delay(180, cancellationToken);
            Writes++;
            if (Mode == "reject") return new(State, "SeirenMiniWriteRejected");
            if (Mode == "rollback") return new(null, "SeirenMiniRollbackFailed");
            State = new(change.VolumePercent ?? State.VolumePercent, change.Muted ?? State.Muted, change.SampleRate ?? State.SampleRate);
            return new(State);
        }
        public async Task<SeirenMiniAudioStatus> InstallAsync(IProgress<SeirenMiniInstallProgress>? progress, CancellationToken cancellationToken = default)
        {
            progress?.Report(new(100, 1000, 250));
            await Task.Delay(700, cancellationToken);
            progress?.Report(new(1000, 1000, 250, true));
            await Task.Delay(700, cancellationToken);
            Mode = "ready";
            return new(State);
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
#endif
