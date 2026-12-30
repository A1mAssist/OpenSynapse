#if DEBUG
using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;
using OpenSynapse.App.Runtime;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Lighting;
using OpenSynapse.Windows.Protocols;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace OpenSynapse.App;

public partial class App
{
    private const int ReadmeScreenshotWidth = 1400;
    private const int ReadmeScreenshotHeight = 950;
    private const int ReadmeScreenshotScale = 2;

    private Window? _readmeScreenshotWindow;

    private bool TryLaunchReadmeScreenshotQa()
    {
        var outputDirectory = Environment.GetEnvironmentVariable("OPENSSYNAPSE_README_SHOTS_DIR");
        if (string.IsNullOrWhiteSpace(outputDirectory))
        {
            return false;
        }
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_TEST_INSTANCE")))
        {
            throw new InvalidOperationException("README screenshot QA requires isolated storage.");
        }

        _ = CaptureReadmeScreenshotsAsync(outputDirectory);
        return true;
    }

    private async Task CaptureReadmeScreenshotsAsync(string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        var language = AppLanguageSettings.Effective;
        var suffix = language == AppLanguageSettings.Chinese ? "zh" : "en";
        var statusPath = Path.Combine(outputDirectory, $"readme-shots-{suffix}.status");
        try
        {
            var model = await CreateReadmeScreenshotModelAsync();
            var settings = AppBehaviorSettings.Load();
            settings.LiteModeEnabled = false;
            var window = new MainWindow(settings, model, readmeScreenshot: true);
            _readmeScreenshotWindow = window;
            window.AppWindow.IsShownInSwitchers = false;
            window.AppWindow.Move(new PointInt32(-20000, -20000));
            window.ApplyReadmeScreenshotAppearance();
            window.AppWindow.Resize(new SizeInt32(ReadmeScreenshotWidth, ReadmeScreenshotHeight));
            window.AppWindow.Show(false);

            var root = window.ReadmeScreenshotRoot;
            for (var attempt = 0; attempt < 160; attempt++)
            {
                await Task.Delay(50);
                if (root.IsLoaded && root.ActualWidth > 0 && root.XamlRoot is not null)
                {
                    break;
                }
            }

            var rasterizationScale = root.XamlRoot?.RasterizationScale ?? 1d;
            for (var attempt = 0; attempt < 40; attempt++)
            {
                if (Math.Abs(root.ActualWidth - ReadmeScreenshotWidth) <= 2 &&
                    Math.Abs(root.ActualHeight - ReadmeScreenshotHeight) <= 2)
                {
                    break;
                }

                var size = window.AppWindow.Size;
                var deltaWidth = (int)Math.Round((ReadmeScreenshotWidth - root.ActualWidth) * rasterizationScale);
                var deltaHeight = (int)Math.Round((ReadmeScreenshotHeight - root.ActualHeight) * rasterizationScale);
                if (deltaWidth == 0 && deltaHeight == 0)
                {
                    break;
                }
                window.AppWindow.Resize(new SizeInt32(
                    Math.Max(1, size.Width + deltaWidth),
                    Math.Max(1, size.Height + deltaHeight)));
                await Task.Delay(80);
            }
            window.AddReadmeScreenshotWindowChrome();

            var sizes = new List<string>();
            if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_FONT_QA") == "1")
            {
                AppFontService.Initialize();
                _window = window;
                await window.NavigateReadmeScreenshotAsync("settings");
                await window.TraySettingsQa.VerifyUiFontPickerAsync((card, name) => CaptureElementAsync(card,
                    Path.Combine(outputDirectory, name + ".png"), (int)card.ActualWidth, (int)card.ActualHeight));
            }
            else
            {
                await CaptureReadmePageAsync(window, "overview", 0,
                    Path.Combine(outputDirectory, $"overview-{suffix}.png"), sizes);
                await CaptureReadmePageAsync(window, "devices", 0,
                    Path.Combine(outputDirectory, $"devices-{suffix}.png"), sizes);
                await CaptureReadmePageAsync(window, "devices", 190,
                    Path.Combine(outputDirectory, $"blade-{suffix}.png"), sizes);
                await CaptureReadmePageAsync(window, "settings", 0,
                    Path.Combine(outputDirectory, $"settings-{suffix}.png"), sizes);
            }

            await File.WriteAllTextAsync(statusPath,
                $"OK {language} {root.ActualWidth:0}x{root.ActualHeight:0} " +
                $"scale={rasterizationScale:0.##} images={model.ReadmeScreenshotImageSummary} " +
                $"settings={window.ReadmeScreenshotSettingsSummary} -> {string.Join(',', sizes)}");
            window.Close();
            await Task.Delay(150);
            Environment.Exit(0);
        }
        catch (Exception exception)
        {
            await File.WriteAllTextAsync(statusPath, "FAIL " + exception);
            _readmeScreenshotWindow?.Close();
            Environment.Exit(1);
        }
    }

    private static async Task CaptureReadmePageAsync(
        MainWindow window, string page, double scrollOffset, string outputPath, List<string> sizes)
    {
        await window.NavigateReadmeScreenshotAsync(page);
        if (page == "devices")
        {
            window.SelectReadmeDeviceSection(scrollOffset == 0
                ? "DeviceGroupLighting"
                : "DeviceGroupPerformance");
            await Task.Delay(180);
        }
        window.SetReadmeScreenshotScroll(scrollOffset);
        await Task.Delay(160);
        window.ReadmeScreenshotRoot.UpdateLayout();
        var scale = window.ReadmeScreenshotRoot.XamlRoot?.RasterizationScale ?? 1d;
        var (width, height) = await CaptureElementAsync(window.ReadmeScreenshotRoot, outputPath,
            (int)Math.Round(ReadmeScreenshotWidth * ReadmeScreenshotScale / scale),
            (int)Math.Round(ReadmeScreenshotHeight * ReadmeScreenshotScale / scale));
        sizes.Add($"{Path.GetFileNameWithoutExtension(outputPath)}:{width}x{height}");
    }

    private static async Task<(int Width, int Height)> CaptureElementAsync(
        FrameworkElement element, string outputPath, int pixelWidth, int pixelHeight)
    {
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(element, pixelWidth, pixelHeight);
        var pixels = await bitmap.GetPixelsAsync();
        var bytes = new byte[pixels.Length];
        using (var reader = DataReader.FromBuffer(pixels))
        {
            reader.ReadBytes(bytes);
        }

        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth,
            (uint)bitmap.PixelHeight,
            96,
            96,
            bytes);
        await encoder.FlushAsync();
        stream.Seek(0);
        var pngBytes = new byte[stream.Size];
        using (var reader = new DataReader(stream.GetInputStreamAt(0)))
        {
            await reader.LoadAsync((uint)stream.Size);
            reader.ReadBytes(pngBytes);
        }
        await File.WriteAllBytesAsync(outputPath, pngBytes);
        return (bitmap.PixelWidth, bitmap.PixelHeight);
    }

    private static async Task<MainViewModel> CreateReadmeScreenshotModelAsync()
    {
        var now = DateTimeOffset.Now;
        var bladeDescriptor = new DeviceDescriptor(
            "qa-readme-blade-02C6", "Razer Blade 16 2025", 0x1532, 0x02C6,
            DeviceAccessState.Available, DeviceCapabilityState.PendingValidation,
            91, 0x0001, 0x0002, "blade-710", DeviceCategory.Laptop,
            "qa-readme-blade-02C6");
        var viperDescriptor = new DeviceDescriptor(
            "qa-readme-viper-00B8", "Razer Viper V3 HyperSpeed", 0x1532, 0x00B8,
            DeviceAccessState.Available, DeviceCapabilityState.PendingValidation,
            91, 0x0001, 0x0002, "viper-184", DeviceCategory.Mouse,
            "qa-readme-viper-00B8");
        var headsetDescriptor = new DeviceDescriptor(
            "qa-readme-headset-0555", "Razer BlackShark V2 Pro", 0x1532, 0x0555,
            DeviceAccessState.Available, DeviceCapabilityState.PendingValidation,
            64, 0x000C, 0x0001, "headset-qa", DeviceCategory.Headset,
            "qa-readme-headset-0555");

        var summaries = new Dictionary<string, DeviceCapabilitySummary>
        {
            [bladeDescriptor.Id] = new(18, 18),
            [viperDescriptor.Id] = new(6, 6),
            [headsetDescriptor.Id] = new(4, 4),
        };
        var bladeTelemetry = new RazerDeviceTelemetry(
            BladeKeyboardBrightness: 188,
            BladePerformanceMode: BladePerformanceMode.Balanced,
            BladeFanMode: BladeFanMode.Automatic,
            BladeFanTargetRpm: 3000,
            BladeChargeLimitPercent: 80,
            ViperBatteryPercent: null,
            ViperPollingRateHertz: null,
            ViperDpiX: null,
            ViperDpiY: null,
            ViperIdleSeconds: null,
            Errors: [],
            CapturedAt: now,
            BladeCpuBoostMode: BladeCpuBoostMode.Medium,
            BladeGpuBoostMode: BladeGpuBoostMode.High,
            BladeCurrentFanCpuRpm: 2620,
            BladeCurrentFanGpuRpm: 2480,
            BladeAdvancedFanCpuModeRaw: 0x01,
            BladeAdvancedFanGpuModeRaw: 0x00,
            BladeLogoMode: BladeLogoMode.Static,
            BladeStartupAnimationEnabled: true,
            BladeNativeDisplayMode: BladeNativeDisplayMode.Uhd,
            BladeSkuHardwareConfiguration: new BladeSkuHardwareConfiguration(false, true, false, 0x01),
            BladeOneTimeFullChargeEnabled: false,
            BladeLocalDimmingEnabled: true,
            BladeCpuPowerBoostEnabled: true,
            BladeKeyboardEffect: BladeLighting2023Effect.Static,
            CapabilitySummaries: summaries,
            BladeFnKeyMultimediaPrimary: true,
            BladeMcuVersion: "1.3.0.0",
            BladeAdapterPower: new BladeAdapterPowerSnapshot(0x14, 0x14, 280, 280),
            BladeAutoSleepEnabled: false,
            BladeTimeToDim: new BladeTimeToDimTelemetry(true, 300, 50),
            BladeIndicatorLedEnabled: false,
            BladeGpuCardDetection: new BladeGpuCardDetectionTelemetry(0x01, true, 0x01),
            BladeFanRange: new BladeFanTargetRange(2200, 5200, 3000));
        var viperTelemetry = new RazerDeviceTelemetry(
            null, null, null, null, null,
            ViperBatteryPercent: 84,
            ViperPollingRateHertz: 8000,
            ViperDpiX: 1600,
            ViperDpiY: 1600,
            ViperIdleSeconds: 300,
            Errors: [],
            CapturedAt: now,
            CapabilitySummaries: summaries,
            ViperDpiStages: new ViperDpiStagesTelemetry(2,
                [new(1, 800, 800), new(2, 1600, 1600), new(3, 3200, 3200)]),
            ViperLowBatteryThresholdRaw: 15);
        var headsetTelemetry = new RazerDeviceTelemetry(
            null, null, null, null, null, null, null, null, null, null,
            Errors: [], CapturedAt: now, CapabilitySummaries: summaries);

        var performance = new FixedPerformanceMonitor(new PerformanceSnapshot(
            CpuName: "AMD Ryzen AI 9 365 w/ Radeon 880M",
            CpuUsagePercent: 14,
            CpuTemperatureCelsius: 52,
            CpuPowerWatts: 24.8,
            CpuClockMegahertz: 3280,
            GpuName: "AMD Radeon(TM) 880M Graphics",
            GpuUsagePercent: 27,
            GpuTemperatureCelsius: 49,
            GpuPowerWatts: 18.6,
            GpuClockMegahertz: 2100,
            GpuMemoryUsedMebibytes: 4096,
            GpuMemoryTotalMebibytes: 16384,
            MemoryUsedBytes: 11_811_061_760,
            MemoryTotalBytes: 34_359_738_368,
            StorageUsedBytes: 460_000_000_000,
            StorageTotalBytes: 1_000_000_000_000,
            CapturedAt: now, CpuTemperatureSource: "AMD SMU",
            CpuSensors: new CpuSensorData { MaxCoreVolts = 1.095, HottestCoreCelsius = 58 }));

        var model = new MainViewModel(
            DispatchProxy.Create<IDeviceDiscovery, ProfileSwitchQaNoIo>(),
            DispatchProxy.Create<IRazerDeviceTelemetryReader, ProfileSwitchQaNoIo>(),
            performance,
            profileStore: new ProfileStore(),
            powerSourceProvider: new FixedPowerSourceProvider(),
            activeApplicationProvider: UnknownActiveApplicationProvider.Instance,
            bladeLightingController: new ReadmeQaBladeLightingController());
        await model.Profiles.LoadAsync(default);
        await model.InitializeDeviceHomeAsync();
        await model.Telemetry.RefreshPerformanceAsync(CancellationToken.None);

        typeof(MainViewModel)
            .GetField("_deviceDescriptors", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(model, new[] { bladeDescriptor, viperDescriptor, headsetDescriptor });
        model.Blade.UpdateDevice(bladeDescriptor, AppStrings.Text("Text_5965520A"));
        model.Blade.ApplyTelemetry(bladeTelemetry);
        model.Devices.Add(new DeviceRowViewModel(bladeDescriptor, bladeTelemetry));
        model.Devices.Add(new DeviceRowViewModel(viperDescriptor, viperTelemetry));
        model.Devices.Add(new DeviceRowViewModel(headsetDescriptor, headsetTelemetry));
        model.PrepareReadmeScreenshotDevices();
        for (var attempt = 0; attempt < 240; attempt++)
        {
            if (model.ReadmeScreenshotDeviceImagesReady)
            {
                break;
            }
            await Task.Delay(50);
        }
        // Rebuild the cached card rows so every snapshot picks up the resolved product art.
        model.PrepareReadmeScreenshotDevices();
        model.Home.UpdateApplicationSwitching(true);
        model.Home.SetDevices(model.HomeDevices);
        return model;
    }

    private sealed class FixedPerformanceMonitor(PerformanceSnapshot snapshot) : IPerformanceMonitor
    {
        public ValueTask<PerformanceSnapshot> SampleAsync(CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(snapshot);
    }

    private sealed class FixedPowerSourceProvider : IPowerSourceProvider
    {
        public bool? IsPluggedIn => true;
        public int? BatteryPercent => 84;
        public bool? IsCharging => false;
    }

    private sealed class ReadmeQaBladeLightingController : IBladeLightingController
    {
        public event Action<string, Exception>? RestoreFailed
        {
            add { }
            remove { }
        }

        public Task RuntimeCompletion => Task.CompletedTask;

        public Task ApplyAsync(
            IReadOnlyList<DeviceDescriptor> devices,
            BladeLightingEffect effect,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task StopAsync() => Task.CompletedTask;

        public Task SetDisplayAvailableAsync(
            bool available,
            IReadOnlyList<DeviceDescriptor>? devices = null) => Task.CompletedTask;

        public Task ApplyExternalAsync(
            IReadOnlyList<DeviceDescriptor> devices,
            ISoftwareLightingFrameSource source,
            bool restorePersistentEffect = true,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
#endif
