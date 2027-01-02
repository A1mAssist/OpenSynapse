using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;

namespace OpenSynapse.Setup;

public partial class Wizard : Window
{
    private const double DesignWidth = 1460;
    private const double DesignHeight = 896;
    private const double SpinnerSize = 236;
    private static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(182, 182, 182));
    private static readonly Brush Warning = new SolidColorBrush(Color.FromRgb(255, 193, 107));
    private readonly WizardContext _context;
    private readonly Stopwatch _clock = new Stopwatch();
    private readonly bool _motionEnabled = SystemParameters.ClientAreaAnimation;
    private readonly PathFigure _ringFigure = new PathFigure { IsClosed = false };
    private readonly ArcSegment _ringArc = new ArcSegment { SweepDirection = SweepDirection.Clockwise };
    private CancellationTokenSource _cancel;
    private MsiProgress _progress;
    private bool _finished;
    private bool _startupChanged;
    private bool _restart;
    private bool _closeOnCancel;
    private bool _rendering;
    private bool _detailsOpen;
    private bool _initializing = true;
    private string _log;
    private BackdropPlaylist _backdrop;

    private string PrepStatus => _context.Uninstall ? "准备卸载" : _context.Upgrade ? "准备升级" : "准备安装";
    private string WorkingStatus => _context.Uninstall ? "卸载中" : _context.Upgrade ? "升级中" : "安装中";
    private string DoneStatus => _context.Uninstall ? "卸载完成" : _context.Upgrade ? "升级完成" : "安装完成";

    private Wizard(WizardContext context)
    {
        _context = context;
        InitializeComponent();
        Title = context.Uninstall ? "卸载 OpenSynapse" : "安装 OpenSynapse";
        AutomationProperties.SetName(OperationBar, context.Uninstall ? "卸载进度" : "安装进度");

        var build = typeof(Wizard).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var version = context.Version.ToString(3);
        if (build?.Split('-', '+')[0] == version) version = build;
        var size = !context.Uninstall && context.PackageBytes > 0
            ? " · 约 " + Math.Max(1, (long)Math.Round(context.PackageBytes / 1048576d, MidpointRounding.AwayFromZero)) + " MB"
            : "";
        VersionLine.Text = "版本 " + version + size;

        StatusText.Text = PrepStatus;
        Desktop.IsChecked = context.Desktop;
        Startup.IsChecked = context.Startup != StartupIntent.Off && context.Startup != StartupIntent.Unknown;
        Silent.IsChecked = context.Startup == StartupIntent.Silent;
        Keep.IsChecked = true;
        Startup.IsEnabled = context.Personal;
        Keep.IsEnabled = context.Personal;
        UpdateOptions();
        UpdateDataHint();
        _initializing = false;

        Apply.Content = context.Uninstall ? "卸载" : context.Upgrade ? "升级" : "安装";
        Apply.IsEnabled = context.Blocked == null;
        InstallPath.Text = context.Folder;
        PathBox.Visibility = context.Uninstall ? Visibility.Collapsed : Visibility.Visible;
        Options.Visibility = context.Uninstall ? Visibility.Collapsed : Visibility.Visible;
        KeepRow.Visibility = context.Uninstall ? Visibility.Visible : Visibility.Collapsed;

        Launch.Content = context.Uninstall ? "关闭" : "打开应用";
        SetLaunchStyle(context.Uninstall);
        if (context.Uninstall) Dismiss.Visibility = Visibility.Collapsed;
        DetailsTitle.Text = context.Uninstall ? "卸载详情" : "安装详情";

        if (context.Uninstall) SetStatus(context.Blocked ?? "卸载会移除程序、开始菜单和桌面快捷方式。", context.Blocked != null);
        else if (context.Blocked != null) SetStatus(context.Blocked, true);
        else if (!context.Personal) SetStatus("安装使用了不同账户，保留现有开机启动设置。");
        else if (context.Startup == StartupIntent.Unknown) SetStatus("未能确认现有启动项；不更改选项就会保留。");

#if PREVIEW
        PreviewLabel.Visibility = Visibility.Visible;
#endif
        InitializeRing();
        SourceInitialized += (_, __) => ApplyDpiLayout();
        Loaded += (_, __) =>
        {
            if (_backdrop != null) return;
            _backdrop = new BackdropPlaylist(
                new[] { BackdropChannelA, BackdropChannelB },
                new[] { BackdropVideoA, BackdropVideoB },
                new[] { BackdropImageA, BackdropImageB },
                BackdropFallback);
            _backdrop.Start();
        };
        Closed += (_, __) => _backdrop?.Dispose();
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

    private void InitializeRing()
    {
        var radius = 45d / 108d * SpinnerSize;
        _ringFigure.StartPoint = new Point(118 + radius, 118);
        _ringArc.Size = new Size(radius, radius);
        _ringFigure.Segments.Add(_ringArc);
        Ring.Data = new PathGeometry(new[] { _ringFigure });
        Ring.StrokeThickness = 9d / 108d * SpinnerSize;
    }

    private void ApplyDpiLayout()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        if (dpi.DpiScaleX <= 0 || dpi.DpiScaleY <= 0) return;
        Stage.LayoutTransform = new ScaleTransform(1d / dpi.DpiScaleX, 1d / dpi.DpiScaleY);
        // The close button fills the strip above the green band, keeping the WinUI 46:32 shape.
        var captionScale = 69d / (32d * dpi.DpiScaleY);
        WindowClose.Width = 46d * captionScale;
        WindowClose.Height = 32d * captionScale;
        PreviewLabel.Margin = new Thickness(0, 23, (WindowClose.Width + 6d) * dpi.DpiScaleX, 0);
        Width = DesignWidth / dpi.DpiScaleX;
        Height = DesignHeight / dpi.DpiScaleY;
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        ApplyDpiLayout();
    }

    private void StartupChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _startupChanged = true;
        UpdateOptions();
    }

    private void UpdateOptions()
    {
        if (_context.Uninstall) return;
        Silent.IsEnabled = _context.Personal && Startup.IsChecked == true;
        if (Startup.IsChecked != true) Silent.IsChecked = false;
    }

    private void KeepChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        UpdateDataHint();
    }

    private void UpdateDataHint()
    {
        if (!_context.Uninstall) return;
        var delete = _context.DeleteSettings(Keep.IsChecked == true);
        DataHint.Foreground = delete ? Warning : Muted;
        DataHint.Text = !_context.Personal ? "无法确认当前登录账户，将保留设置。"
            : delete ? "本机的配置、宏和灯光工程将被永久删除。"
            : "保留本机配置、宏和灯光工程，重装后可继续使用。";
    }

    private void BrowsePathClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var folder = _context.Folder;
            var target = Directory.Exists(folder) ? folder : Path.GetDirectoryName(folder);
            if (!string.IsNullOrEmpty(target) && Directory.Exists(target))
                Process.Start(new ProcessStartInfo("explorer.exe", "\"" + target + "\"") { UseShellExecute = true });
        }
        catch (Exception ex) { SetStatus("无法打开安装路径：" + ex.Message, true); }
    }

    private async void Begin(object sender, RoutedEventArgs e) => await RunOperationAsync();

    private void SetLaunchStyle(bool secondary)
    {
        Launch.Style = (Style)FindResource(secondary ? "DialogButton" : "PrimaryButton");
    }

    private async Task RunOperationAsync()
    {
        if (_cancel != null || _finished || _context.Blocked != null) return;
        var desktop = Desktop.IsChecked == true;
        var startup = _context.SelectedStartup(_startupChanged, Startup.IsChecked == true, Silent.IsChecked == true);
        var delete = _context.DeleteSettings(Keep.IsChecked == true);
        _cancel = new CancellationTokenSource();
        var token = _cancel.Token;
        PrepActions.IsEnabled = false;
        Details.Visibility = Visibility.Collapsed;
        DetailsButton.Visibility = Visibility.Collapsed;
        _detailsOpen = false;
        _log = Path.Combine(Path.GetTempPath(), "OpenSynapseSetup-" + Guid.NewGuid().ToString("N") + ".log");
        _closeOnCancel = false;
        if (_context.Upgrade && _progress == null && _context.Blocked != null) SetStatus(null);
        _progress = new MsiProgress(_context.Uninstall, _log);
        _progress.Report("正在检查安装环境", "版本：" + VersionLine.Text + "；目标：" + _context.Folder);
        _progress.Note("MSI 详细日志：" + _log);

        Intro.Visibility = Visibility.Collapsed;
        PrepActions.Visibility = Visibility.Collapsed;
        PathBox.Visibility = Visibility.Collapsed;
        Options.Visibility = Visibility.Collapsed;
        KeepRow.Visibility = Visibility.Collapsed;
        Finish.Visibility = Visibility.Collapsed;
        StatusText.Text = WorkingStatus;
        Spinner.Visibility = Visibility.Visible;
        ProgressTrack.Visibility = Visibility.Visible;
        DetailLine.Visibility = Visibility.Visible;
        DetailLine.Text = FormatDetail(_progress);
        OperationBar.Value = 0;
        OperationBar.IsIndeterminate = true;
        OperationFill.Width = 0;
        OperationFill.Visibility = Visibility.Collapsed;
        _clock.Restart();
        if (!_rendering)
        {
            CompositionTarget.Rendering += Render;
            _rendering = true;
        }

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
        if (!result.Success)
        {
            _progress.Report(result.Canceled ? "操作已取消" : "操作失败", result.Message);
            StopRendering();
            ResetForm();
            if (result.Canceled && _closeOnCancel) { Close(); return; }
            _log = result.Log ?? _log;
            StatusText.Text = result.Canceled ? "操作已取消" : "操作失败";
            ShowFailureDetails();
            SetStatus(result.Message ?? "操作没有完成，请重试。", result.Code != 1638 && !result.Canceled);
            Apply.Focus();
            return;
        }

        _finished = true;
        _restart = result.Restart;
        _log = result.Log ?? _log;
        _progress.Report("操作已完成", "Windows Installer 返回：" + result.Code + (result.Message == null ? "" : "；" + result.Message));
        StopRendering();
        Spinner.Visibility = Visibility.Collapsed;
        ProgressTrack.Visibility = Visibility.Collapsed;
        DetailLine.Visibility = Visibility.Collapsed;
        StatusText.Text = DoneStatus;
        Details.Visibility = Visibility.Collapsed;
        DetailsButton.Visibility = Visibility.Collapsed;
        _detailsOpen = false;
        if (_restart) Dismiss.Visibility = Visibility.Collapsed;
        Launch.Content = _context.Uninstall || _restart ? "关闭" : "打开应用";
        SetLaunchStyle(_context.Uninstall);
        Finish.Visibility = Visibility.Visible;
        Finish.Opacity = 1;
        Finish.IsEnabled = true;
        var message = requested ? "取消请求未能赶上，操作已完成。" + (result.Message == null ? "" : " " + result.Message) : result.Message;
        SetStatus(message);
        Launch.Focus();
    }

    private void Render(object sender, EventArgs args)
    {
        var time = _clock.Elapsed.TotalMilliseconds;
        var cycle = time % 2000;
        var phase = cycle / 1000d;
        var sweepFraction = phase <= 1 ? phase : 2 - phase;
        var sweep = Math.PI * Math.Max(0.012, sweepFraction);
        var radius = 45d / 108d * SpinnerSize;
        var start = -Math.PI / 2;
        _ringFigure.StartPoint = new Point(118 + radius * Math.Cos(start), 118 + radius * Math.Sin(start));
        _ringArc.Point = new Point(118 + radius * Math.Cos(start + sweep), 118 + radius * Math.Sin(start + sweep));
        Spin.Angle = cycle / 2000d * 900d % 360d;

        if (_progress != null)
        {
            DetailLine.Text = FormatDetail(_progress);
            var percent = _cancel != null && _cancel.IsCancellationRequested ? -1 : _progress.Percent;
            if (!_finished && _cancel != null && _cancel.IsCancellationRequested)
                StatusText.Text = _progress.Stage == "正在回滚更改" ? "正在回滚更改" : "正在取消";
            if (percent < 0)
            {
                OperationBar.IsIndeterminate = true;
                OperationFill.Visibility = Visibility.Collapsed;
            }
            else
            {
                var clamped = Math.Max(0, Math.Min(100, percent));
                OperationBar.IsIndeterminate = false;
                OperationFill.Visibility = Visibility.Visible;
                var fill = ProgressTrack.Width * clamped / 100d;
                if (OperationFill.Width != fill) OperationFill.Width = fill;
                if (OperationBar.Value != clamped) OperationBar.Value = clamped;
            }
        }
    }

    private static string FormatDetail(MsiProgress progress)
    {
        var latest = progress.Latest;
        var timestamp = string.IsNullOrEmpty(latest) ? DateTime.Now.ToString("HH:mm:ss.fff")
            : latest.Length >= 12 ? latest.Substring(0, 12) : latest;
        if (progress.Action != null) return timestamp + progress.Stage + "·" + progress.Action;
        if (string.IsNullOrEmpty(latest)) return timestamp + progress.Stage;
        if (latest.Length > 14 && latest[12] == ' ' && latest[13] == ' ') latest = latest.Substring(0, 12) + latest.Substring(14);
        return latest;
    }

    private void StopRendering()
    {
        if (_rendering)
        {
            CompositionTarget.Rendering -= Render;
            _rendering = false;
        }
        _clock.Reset();
        OperationBar.IsIndeterminate = false;
    }

    private void ResetForm()
    {
        StatusText.Text = PrepStatus;
        Spinner.Visibility = Visibility.Collapsed;
        ProgressTrack.Visibility = Visibility.Collapsed;
        DetailLine.Visibility = Visibility.Collapsed;
        Finish.Visibility = Visibility.Collapsed;
        PrepActions.Visibility = Visibility.Visible;
        PrepActions.IsEnabled = true;
        PathBox.Visibility = _context.Uninstall ? Visibility.Collapsed : Visibility.Visible;
        Options.Visibility = _context.Uninstall ? Visibility.Collapsed : Visibility.Visible;
        KeepRow.Visibility = _context.Uninstall ? Visibility.Visible : Visibility.Collapsed;
        UpdateOptions();
        UpdateDataHint();
        Details.Visibility = Visibility.Collapsed;
        DetailsButton.Visibility = Visibility.Collapsed;
        _detailsOpen = false;
        _restart = false;
        Dismiss.Visibility = _context.Uninstall ? Visibility.Collapsed : Visibility.Visible;
        Launch.Content = _context.Uninstall ? "关闭" : "打开应用";
        SetLaunchStyle(_context.Uninstall);
        _finished = false;
    }

    private void ShowFailureDetails()
    {
        RefreshDetails();
        CopyLog.Visibility = _log == null ? Visibility.Collapsed : Visibility.Visible;
        CopyLog.Content = "复制日志路径";
        DetailsButton.Content = "查看详情";
        DetailsButton.Visibility = Visibility.Visible;
        _detailsOpen = false;
    }

    private void DetailsButtonClick(object sender, RoutedEventArgs e)
    {
        _detailsOpen = !_detailsOpen;
        Details.Visibility = _detailsOpen ? Visibility.Visible : Visibility.Collapsed;
        DetailsButton.Content = _detailsOpen ? "收起详情" : "查看详情";
        if (_detailsOpen) RefreshDetails();
    }

    private void SetStatus(string message, bool warning = false)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            Intro.Visibility = Visibility.Collapsed;
            return;
        }
        Intro.Text = message;
        Intro.Foreground = warning ? Warning : Muted;
        Intro.Visibility = Visibility.Visible;
        Intro.ToolTip = _log == null ? null : message + Environment.NewLine + "日志：" + _log;
        if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(Intro)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void CopyLogClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(_log + Environment.NewLine + _progress.DiagnosticLog);
            CopyLog.Content = "已复制";
            CopyLog.ToolTip = "日志路径已复制。";
        }
        catch
        {
            CopyLog.Content = "复制失败";
            CopyLog.ToolTip = _log;
        }
    }

    private void RefreshDetails()
    {
        if (_progress == null || DetailsText == null) return;
        var text = "当前阶段：" + _progress.Stage + Environment.NewLine + "当前操作：" + _progress.Detail +
            Environment.NewLine + Environment.NewLine + _progress.History + Environment.NewLine + Environment.NewLine +
            "MSI 详细日志：" + _log + Environment.NewLine + "向导日志：" + _progress.DiagnosticLog;
        if (DetailsText.Text == text) return;
        DetailsText.Text = text;
        if (!DetailsText.IsKeyboardFocusWithin) DetailsText.ScrollToEnd();
    }

    private void CloseClick(object sender, RoutedEventArgs e) => Close();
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
        if (_cancel == null) return;
        StatusText.Text = "正在取消";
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
            _progress?.Note("请求登录用户启动：" + Path.Combine(_context.Folder, @"current\OpenSynapse.App.exe"));
            MachineInstall.LaunchFromDesktop(_context.Folder);
            _progress?.Note("已创建登录用户的应用进程");
            Close();
        }
        catch (Exception ex)
        {
            ShowLaunchFailure(ex);
        }
#endif
    }

    private void ShowLaunchFailure(Exception ex)
    {
        _progress?.Note("启动失败，HRESULT=0x" + ex.HResult.ToString("X8") +
            (ex is Win32Exception native ? "，Win32=" + native.NativeErrorCode : "") + "：" + ex);
        RefreshDetails();
        Details.Visibility = Visibility.Visible;
        DetailsButton.Content = "收起详情";
        _detailsOpen = true;
        SetStatus("应用未能启动。请从开始菜单打开 OpenSynapse，或查看安装详情。", true);
    }
}
