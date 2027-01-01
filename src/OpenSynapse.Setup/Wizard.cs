using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;

namespace OpenSynapse.Setup;

public partial class Wizard : Window
{
    private static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(173, 181, 182));
    private static readonly Brush Warning = new SolidColorBrush(Color.FromRgb(255, 193, 107));
    private readonly WizardContext _context;
    private readonly ArcSegment _arc = new ArcSegment { SweepDirection = SweepDirection.Clockwise };
    private readonly Stopwatch _clock = new Stopwatch();
    private readonly bool _motionEnabled = SystemParameters.ClientAreaAnimation;
    private CancellationTokenSource _cancel;
    private MsiProgress _progress;
    private double _doneAt = -1;
    private bool _finished;
    private bool _startupChanged;
    private bool _restart;
    private bool _closeOnCancel;
    private string _log;

    private Wizard(WizardContext context)
    {
        _context = context;
        InitializeComponent();
        Title = context.Uninstall ? "卸载 OpenSynapse" : "安装 OpenSynapse";
        var build = typeof(Wizard).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var version = context.Version.ToString(3);
        if (build?.Split('-', '+')[0] == version) version = build;
        VersionLine.Text = version + (context.Upgrade ? "   ·   版本升级" : "");
        Heading.Text = context.Uninstall ? "准备卸载" : context.Upgrade ? "准备升级" : "准备安装";
        Intro.Visibility = DataHint.Visibility = context.Uninstall ? Visibility.Visible : Visibility.Collapsed;
        if (context.Uninstall)
        {
            HeaderRow.Height = new GridLength(344);
            OptionsRow.Height = new GridLength(90);
        }
        Desktop.Visibility = Startup.Visibility = context.Uninstall ? Visibility.Collapsed : Visibility.Visible;
        Keep.Visibility = context.Uninstall ? Visibility.Visible : Visibility.Collapsed;
        Desktop.IsChecked = context.Desktop;
        Startup.IsChecked = context.Startup != StartupIntent.Off && context.Startup != StartupIntent.Unknown;
        Silent.IsChecked = context.Startup == StartupIntent.Silent;
        Keep.IsEnabled = Startup.IsEnabled = Silent.IsEnabled = context.Personal;
        UpdateOptions();
        UpdateDataHint();
        Apply.Content = context.Uninstall ? "卸载" : context.Upgrade ? "升级" : "安装";
        Apply.IsEnabled = context.Blocked == null;
        Working.Text = context.Uninstall ? "正在卸载" : context.Upgrade ? "正在升级" : "正在安装";
        Done.Text = context.Uninstall ? "卸载完成" : context.Upgrade ? "升级完成" : "安装完成";
        SetStatus(context.Blocked ?? (!context.Uninstall && !context.Personal
            ? "安装使用了不同账户，保留现有开机启动设置。"
            : !context.Uninstall && context.Startup == StartupIntent.Unknown ? "未能确认现有启动项；不更改选项就会保留。" : null));
        Launch.Content = context.Uninstall ? "关闭" : "打开应用";
        if (context.Uninstall) Dismiss.Visibility = Visibility.Collapsed;
#if PREVIEW
        PreviewLabel.Visibility = Visibility.Visible;
#endif
        const double diskRadius = 24d / 52 * 76 * 1.5;
        var radius = diskRadius * 1.406;
        var figure = new PathFigure { StartPoint = new Point(radius, 0), Segments = new PathSegmentCollection { _arc } };
        _arc.Size = new Size(radius, radius);
        Ring.StrokeThickness = diskRadius * 0.292;
        Ring.Data = new PathGeometry(new[] { figure });
    }

    [STAThread]
    public static int Main(string[] args)
    {
#if PREVIEW
        if (args.FirstOrDefault() == "--verify-msi")
        {
            if (args.Length != 3) return 2;
            try
            {
                var msi = MsiPackage.Read(args[1], args[2], typeof(Wizard).Assembly.GetName().Version);
                return msi.LegacyClose ? 1 : 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
        }
#endif
        try
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
#if PREVIEW
#if OPENSYNAPSE_PRIVATE_QA
            if (RunPrivatePreview(app, args) is int code) return code;
#endif
#if UNINSTALLER
            const bool uninstall = true;
#else
            var uninstall = args.Contains("--uninstall");
#endif
            var context = WizardContext.Preview(uninstall, args.Contains("--upgrade"));
#else
            using (var session = MachineInstall.Open(args.Contains("--uninstall")))
                return app.Run(new Wizard(session.Context));
#endif
#if PREVIEW
            return app.Run(new Wizard(context));
#endif
        }
        catch (Exception ex)
        {
            var log = new MsiProgress(log: Path.Combine(Path.GetTempPath(), "OpenSynapseSetup-" + Guid.NewGuid().ToString("N") + ".log"));
            log.Report("无法打开安装向导", "向导：" + typeof(Wizard).Assembly.Location);
            log.Note(ex.ToString());
            MessageBox.Show(ex.Message + Environment.NewLine + Environment.NewLine + "诊断日志：" + log.DiagnosticLog,
                "OpenSynapse", MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
    }

    private void StartupChanged(object sender, RoutedEventArgs e)
    {
        _startupChanged = true;
        UpdateOptions();
    }

    private void UpdateOptions()
    {
        if (_context.Uninstall) { Silent.Visibility = Visibility.Collapsed; return; }
        Silent.Visibility = Startup.IsChecked == true ? Visibility.Visible : Visibility.Hidden;
        if (Startup.IsChecked != true) Silent.IsChecked = false;
    }

    private void KeepChanged(object sender, RoutedEventArgs e) => UpdateDataHint();

    private void UpdateDataHint()
    {
        if (!_context.Uninstall) return;
        var delete = _context.DeleteSettings(Keep.IsChecked == true);
        DataHint.Foreground = delete ? Warning : Muted;
        DataHint.Text = !_context.Personal ? "无法确认当前登录账户，将保留设置。"
            : delete ? "本机的配置、宏和灯光工程将被永久删除。"
            : "保留本机配置、宏和灯光工程，重装后可继续使用。";
    }

    private async void Begin(object sender, RoutedEventArgs e) => await RunOperationAsync();

    private async Task RunOperationAsync()
    {
        if (_cancel != null || _finished || _context.Blocked != null) return;
        var desktop = Desktop.IsChecked == true;
        var startup = _context.SelectedStartup(_startupChanged, Startup.IsChecked == true, Silent.IsChecked == true);
        var delete = _context.DeleteSettings(Keep.IsChecked == true);
        _cancel = new CancellationTokenSource();
        var token = _cancel.Token;
        Form.IsEnabled = false;
        _log = Path.Combine(Path.GetTempPath(), "OpenSynapseSetup-" + Guid.NewGuid().ToString("N") + ".log");
        _closeOnCancel = false;
        SetStatus(_context.Upgrade ? "升级过程中不能取消，请等待完成。" : null);
        _progress = new MsiProgress(_context.Uninstall, _log);
        _progress.Report("正在检查安装环境", "版本：" + VersionLine.Text + "；目标：" + _context.Folder);
        _progress.Note("MSI 详细日志：" + _log);
        Details.Visibility = OperationDetail.Visibility = Visibility.Visible;
        RefreshDetails();
        OperationBar.Value = ProgressTrack.Opacity = 0;
        OperationBar.IsIndeterminate = true;
        ProgressTrack.Visibility = Visibility.Visible;
        _clock.Restart();
        CompositionTarget.Rendering += Render;
        InstallResult result;
        try
        {
#if PREVIEW
#if OPENSYNAPSE_PRIVATE_QA
            if (_review && _forceFailure) await Task.Delay(120, token);
            else
#endif
            {
                await Task.Delay(600, token);
                _progress.Update(0, 16);
                _progress.ActionStart(_context.Uninstall ? "RemoveFiles" : "InstallFiles",
                    _context.Uninstall ? "Removing program files" : "Copying program files");
                for (var step = 0; step < 16; step++)
                {
                    await Task.Delay(100, token);
                    _progress.Update(2, 1);
                }
            }
            result = new InstallResult(true, null);
#if OPENSYNAPSE_PRIVATE_QA
            if (_forceFailure) result = new InstallResult(false, "预览：操作没有完成，请重试。");
#endif
#else
            result = await Task.Run(() => MachineInstall.Run(_context, desktop, startup, delete, token, _progress));
#endif
        }
        catch (OperationCanceledException) { result = new InstallResult(false, "已取消。", canceled: true); }
        catch (Exception ex) { _progress.Note(ex.ToString()); result = new InstallResult(false, ex.Message); }

        var requested = token.IsCancellationRequested;
        _cancel.Dispose();
        _cancel = null;
        Stop.Visibility = Visibility.Collapsed;
        if (!result.Success)
        {
            _progress.Report(result.Canceled ? "操作已取消" : "操作失败", result.Message);
            ResetForm();
            if (result.Canceled && _closeOnCancel) { Close(); return; }
            _log = result.Log ?? _log;
            Details.IsExpanded = true;
            RefreshDetails();
            SetStatus(result.Message, result.Code != 1638 && !result.Canceled);
            Apply.Focus();
            return;
        }

        _finished = true;
        _restart = result.Restart;
        _log = result.Log ?? _log;
        _progress.Report("操作已完成", "Windows Installer 返回：" + result.Code + (result.Message == null ? "" : "；" + result.Message));
        RefreshDetails();
        if (_restart)
        {
            Launch.Content = "关闭";
            Dismiss.Visibility = Visibility.Collapsed;
        }
        SetStatus(requested ? "取消请求未能赶上，操作已完成。" + (result.Message == null ? "" : " " + result.Message) : result.Message);
        _doneAt = Math.Max(_clock.Elapsed.TotalMilliseconds, _motionEnabled ? 1300 : 0);
    }

    private void Render(object sender, EventArgs args)
    {
        var time = _clock.Elapsed.TotalMilliseconds;
        var flight = _motionEnabled ? Ease((time - 150) / 1150) : 1;
        Offset.X = (365 - 40 - 38) * flight;
        Offset.Y = (205 - 66 - 38) * flight;
        Zoom.ScaleX = Zoom.ScaleY = 1 + 0.5 * flight;
        var fade = _motionEnabled ? 1 - Ease((time - 150) / 300) : 0;
        Form.Opacity = fade;
        if (fade == 0) Form.Visibility = Visibility.Hidden; // Keep the shared layout measured while it is hidden.
        var elapsed = time - (_motionEnabled ? 1080 : 0);
        var phase = elapsed / 1140 * 2 * Math.PI;
        var angle = (141.5 - 32.5 * Math.Cos(phase)) * Math.PI / 180;
        _arc.Point = new Point(_arc.Size.Width * Math.Cos(angle), _arc.Size.Height * Math.Sin(angle));
        Spin.Angle = elapsed / 1140 * 360 % 360;
        var sinceDone = _doneAt < 0 ? 0 : time - _doneAt;
        var complete = _doneAt < 0 ? 0 : _motionEnabled ? Ease(sinceDone / 630) : 1;
        // Fade from the same opacity reached when completion arrived, even for a fast MSI.
        var ringAge = _doneAt < 0 ? elapsed : elapsed - Math.Max(0, sinceDone);
        Ring.Opacity = Ease(ringAge / 220) * (1 - Ease(sinceDone / 260));
        var working = _motionEnabled ? Ease(elapsed / 220) : 1;
        Working.Opacity = working * (1 - complete);
        Done.Opacity = complete;
        var percent = _finished ? 100 : _cancel.IsCancellationRequested ? -1 : _progress.Percent;
        if (!_finished) Working.Text = _cancel.IsCancellationRequested && _progress.Stage != "正在回滚更改"
            ? "正在取消，等待当前操作结束" : _progress.Stage;
        OperationDetail.Text = _finished ? "操作已完成，可展开安装详情查看日志" :
            (percent < 0 ? "此步骤不提供百分比" : "当前事务 " + percent + "%") + " · " +
            _progress.Detail + " · 已用时 " + _clock.Elapsed.ToString(@"mm\:ss");
        OperationDetail.ToolTip = OperationDetail.Text;
        if (Details.IsExpanded) RefreshDetails();
        if (OperationBar.IsIndeterminate != (percent < 0)) OperationBar.IsIndeterminate = percent < 0;
        Sweep.Visibility = percent < 0 ? Visibility.Visible : Visibility.Collapsed;
        if (percent < 0) Slide.X = _motionEnabled ? (ProgressTrack.Width - Sweep.Width) / 2 * Math.Sin(time / 300) : 0;
        if (percent >= 0 && OperationBar.Value != percent) OperationBar.Value = percent;
        ProgressTrack.Opacity = (1 - fade) * (1 - complete);
        Stop.Visibility = _cancel != null && !_context.Upgrade && !_cancel.IsCancellationRequested && fade == 0
            ? Visibility.Visible : Visibility.Collapsed;
        if (_doneAt < 0 || sinceDone < 0) return;
        Finish.Visibility = Visibility.Visible;
        Finish.Opacity = _motionEnabled ? Ease((sinceDone - 230) / 200) : 1;
        Finish.IsEnabled = Finish.Opacity == 1;
        if (complete == 1) { StopRendering(); Launch.Focus(); }
    }

    private static double Ease(double progress)
    {
        var p = Math.Max(0, Math.Min(1, progress));
        return p * p * (3 - 2 * p);
    }

    private void StopRendering()
    {
        CompositionTarget.Rendering -= Render;
        ProgressTrack.Visibility = Visibility.Collapsed;
        OperationBar.IsIndeterminate = false;
        _clock.Reset();
    }

    private void ResetForm()
    {
        StopRendering();
        _doneAt = -1;
        Form.Visibility = Visibility.Visible;
        Form.Opacity = Zoom.ScaleX = Zoom.ScaleY = 1;
        Form.IsEnabled = true;
        Offset.X = Offset.Y = Ring.Opacity = Working.Opacity = Done.Opacity = 0;
        OperationDetail.Visibility = Visibility.Collapsed;
        Working.Text = _context.Uninstall ? "正在卸载" : _context.Upgrade ? "正在升级" : "正在安装";
    }

    private void SetStatus(string message, bool warning = false)
    {
        Status.Text = message ?? "";
        Status.ToolTip = _log == null ? message : message + Environment.NewLine + "日志：" + _log;
        CopyLog.Visibility = _log != null ? Visibility.Visible : Visibility.Collapsed;
        Status.Foreground = warning ? Warning : Muted;
        if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(Status)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void CopyLogClick(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(_log + Environment.NewLine + _progress.DiagnosticLog); SetStatus("日志路径已复制。"); }
        catch { SetStatus(_log, true); }
    }

    private void DetailsExpanded(object sender, RoutedEventArgs e) => RefreshDetails();

    private void RefreshDetails()
    {
        if (_progress == null) return;
        var text = "当前阶段：" + _progress.Stage + Environment.NewLine + "当前操作：" + _progress.Detail +
            Environment.NewLine + Environment.NewLine + _progress.History + Environment.NewLine + Environment.NewLine +
            "MSI 详细日志：" + _log + Environment.NewLine + "向导日志：" + _progress.DiagnosticLog;
        if (DetailsText.Text == text) return;
        DetailsText.Text = text;
        if (!DetailsText.IsKeyboardFocusWithin) DetailsText.ScrollToEnd();
    }

    private void CloseClick(object sender, RoutedEventArgs e) => Close();
    private void CancelClick(object sender, RoutedEventArgs e) => RequestCancellation(false);
    private void OnKeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Escape) { e.Handled = true; Close(); } }

    private void OnClosing(object sender, CancelEventArgs e)
    {
        if (_cancel == null) { StopRendering(); return; }
        e.Cancel = true;
        RequestCancellation(true);
    }

    private void RequestCancellation(bool closeAfter)
    {
        if (_context.Upgrade)
        {
            SetStatus("升级过程中不能取消，请等待完成。");
            return;
        }
        if (_cancel == null || _cancel.IsCancellationRequested) return;
#if PREVIEW
        const string prompt = "要取消预览吗？";
#else
        const string prompt = "要取消吗？请等待 Windows Installer 完成回滚。";
#endif
        if (MessageBox.Show(this, prompt, "OpenSynapse",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (_cancel == null) return;
        _closeOnCancel = closeAfter;
        SignalCancellation();
    }

    private void SignalCancellation()
    {
        Working.Text = "正在取消";
#if PREVIEW
        SetStatus("正在取消预览…");
#else
        SetStatus("正在等待 Windows Installer 结束…");
#endif
        _cancel.Cancel();
    }

    private void LaunchClick(object sender, RoutedEventArgs e)
    {
        if (_context.Uninstall || _restart) { Close(); return; }
#if PREVIEW
        SetStatus("预览完成；没有安装或启动应用。");
#else
        try
        {
            _progress?.Note("请求当前用户桌面启动：" + Path.Combine(_context.Folder, @"current\OpenSynapse.App.exe"));
            MachineInstall.LaunchFromDesktop(_context.Folder);
            _progress?.Note("桌面已接受启动请求");
            Close();
        }
        catch (Exception ex)
        {
            _progress?.Note("启动失败，HRESULT=0x" + ex.HResult.ToString("X8") + "：" + ex);
            Details.Visibility = Visibility.Visible;
            Details.IsExpanded = true;
            RefreshDetails();
            SetStatus("安装已完成，但启动失败：" + ex.Message + " 请从开始菜单打开，详见安装详情。", true);
        }
#endif
    }
}
