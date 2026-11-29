#if DEBUG
using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;
using OpenSynapse.App.Views;
using OpenSynapse.Core.Storage;

namespace OpenSynapse.App;

public partial class App
{
    private static async Task<string> VerifyStudioTimingLifetimeAsync(StackPanel root)
    {
        var previous = Environment.GetEnvironmentVariable("OPENSSYNAPSE_STUDIO_TIMING");
        var path = AppDataPaths.Combine("qa-studio-timing.log");
        Environment.SetEnvironmentVariable("OPENSSYNAPSE_STUDIO_TIMING", path);
        try
        {
            var retired = await ExerciseStudioTimingLifetimeAsync(root);
            for (var attempt = 0; attempt < 3; attempt++)
            {
                await Task.Delay(100);
                await Task.Run(() =>
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                });
                if (retired.All(reference => !reference.IsAlive)) break;
            }
            var retained = retired.Count(reference => reference.IsAlive);
            if (retained != 0)
                throw new InvalidOperationException($"Studio timing/page objects still alive: {retained}/{retired.Count}");
            return $"PASS studio timing lifetime: released={retired.Count}/{retired.Count}, hidden/unloaded/reinitialized/shutdown";
        }
        finally { Environment.SetEnvironmentVariable("OPENSSYNAPSE_STUDIO_TIMING", previous); }
    }

    private static async Task<List<WeakReference>> ExerciseStudioTimingLifetimeAsync(StackPanel root)
    {
        var page = new LightingStudioPage { Height = 480 };
        var retired = new List<WeakReference> { new(page) };
        object? Field(string name) => typeof(LightingStudioPage)
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page);
        void RememberListener()
        {
            if (Field("_studioHttpTiming") is not { } listener || Field("_studioTimingAttached") is not true)
                throw new InvalidOperationException("Studio timing did not attach");
            retired.Add(new WeakReference(listener));
        }
        async Task CheckStopped()
        {
            await Task.Delay(150);
            if (Field("_studioHttpTiming") is not null || Field("_studioTimingAttached") is not false ||
                Field("_studioTimingLastRender") is not 0L)
                throw new InvalidOperationException("Studio timing kept a listener or Rendering callback after stopping");
        }
        void Initialize() => page.Initialize(null, () => [],
            () => new StudioDeviceOption[] { new("QA timing", null, "qa-timing", rows: 1, columns: 1) });

        root.Children.Insert(2, page);
        try
        {
            Initialize();
            await Task.Delay(200);
            RememberListener();
            page.OnNavigatedFrom();
            page.Visibility = Visibility.Collapsed;
            await CheckStopped();
            page.Visibility = Visibility.Visible;
            page.OnNavigatedTo();
            RememberListener();

            // Replacement must release the listener and subscriptions tied to the previous VM.
            retired.Add(new WeakReference(page.ViewModel!));
            Initialize();
            RememberListener();
            root.Children.Remove(page);
            await CheckStopped();
            root.Children.Insert(2, page);
            await Task.Delay(200);
            RememberListener();
            page.SetPreviewSuspended(true);
            await CheckStopped();
            page.SetPreviewSuspended(false);
            RememberListener();
            page.Shutdown();
            await CheckStopped();
        }
        finally
        {
            page.Shutdown();
            root.Children.Remove(page);
        }
        return retired;
    }
}
#endif
