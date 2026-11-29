#if DEBUG
using System.Collections.ObjectModel;
using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.Views;

namespace OpenSynapse.App;

public partial class App
{
    private static async Task<string> VerifyDynamicControlLifetimeAsync(StackPanel root)
    {
        var fixture = new DynamicControlLifetimeFixture();
        root.Children.Insert(2, fixture.Group);
        try
        {
            // The producer must return before collecting, so its async locals cannot own the old controls.
            var retired = await fixture.RebuildAsync(root);
            for (var attempt = 0; attempt < 3; attempt++)
            {
                await Task.Delay(100);
                // Keep the dispatcher available for WinRT cleanup during collection.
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
                throw new InvalidOperationException($"Dynamic controls still alive after GC: {retained}/{retired.Count}");
            return $"PASS dynamic lifetime: released={retired.Count}/{retired.Count}, commits={fixture.Writes}, ItemsControl/ItemsRepeater hidden/reloaded";
        }
        finally
        {
            root.Children.Remove(fixture.Group);
        }
    }

    private sealed class DynamicControlLifetimeFixture
    {
        private readonly ItemsControl _items = new();
        private readonly ObservableCollection<UIElement> _rows = [];
        private readonly ItemsRepeater _repeater;
        private readonly SettingApplyQueue _queue = new();
        private readonly SettingAutoApply _apply;
        private int _confirmed;

        public StackPanel Group { get; } = new() { Name = "QaDynamicLifetimeGroup", Spacing = 8 };
        public int Writes { get; private set; }

        public DynamicControlLifetimeFixture()
        {
            _repeater = new ItemsRepeater { ItemsSource = _rows, Layout = new StackLayout() };
            Group.Children.Add(_items);
            Group.Children.Add(_repeater);
            _apply = SettingAutoApply.Attach(Group, _queue, () => Group, Prepare);
        }

        private Func<Task<string?>>? Prepare()
        {
            if (_items.Items.Count != 1 || _rows.Count != 1) return null;
            var desired = (((CheckBox)_items.Items[0]).IsChecked == true ? 1 : 0) +
                (((CheckBox)_rows[0]).IsChecked == true ? 1 : 0);
            if (desired == _confirmed) return null;
            return () =>
            {
                _confirmed = desired;
                Writes++;
                return Task.FromResult<string?>(null);
            };
        }

        private bool IsRegistered(DependencyObject element)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var hooked = (HashSet<DependencyObject>)typeof(SettingAutoApply).GetField("_hooked", flags)!.GetValue(_apply)!;
            var unhook = (Dictionary<DependencyObject, Action>)typeof(SettingAutoApply).GetField("_unhook", flags)!.GetValue(_apply)!;
            return hooked.Contains(element) || unhook.ContainsKey(element);
        }

        public async Task<List<WeakReference>> RebuildAsync(StackPanel root)
        {
            var retired = new List<WeakReference>();
            for (var generation = 0; generation < 6; generation++)
            {
                if (generation == 3)
                {
                    root.Children.Remove(Group);
                    await Task.Delay(100);
                    root.Children.Insert(2, Group);
                }
                Group.DataContext = new object();
                CheckBox? item = new() { Content = $"ItemsControl {generation}" };
                CheckBox? repeated = new() { Content = $"ItemsRepeater {generation}" };
                _items.Items.Add(item);
                _rows.Add(repeated);
                Group.Visibility = Visibility.Visible;
                Group.UpdateLayout();
                _repeater.GetOrCreateElement(0);
                await Task.Delay(150);
                if (!IsRegistered(item) || !IsRegistered(repeated))
                    throw new InvalidOperationException($"New controls were not hooked at generation {generation}");
                var before = Writes;
                item.IsChecked = true;
                await Task.Delay(100);
                await _queue.WhenIdle;
                repeated.IsChecked = true;
                await Task.Delay(100);
                await _queue.WhenIdle;
                if (Writes != before + 2 || _confirmed != 2)
                    throw new InvalidOperationException($"Rebuilt controls did not both commit at generation {generation}");

                retired.Add(new WeakReference(item));
                retired.Add(new WeakReference(repeated));
                // Cached pages can rebuild while collapsed; they do not receive Unloaded.
                if (generation % 2 == 0) Group.Visibility = Visibility.Collapsed;
                _confirmed = 0;
                _items.Items.Clear();
                _rows.Clear();
                Group.UpdateLayout();
                await Task.Delay(150);
                // Hidden containers can defer realization until shown; drain that native layout too.
                Group.Visibility = Visibility.Visible;
                Group.UpdateLayout();
                await Task.Delay(100);
                if (IsRegistered(item) || IsRegistered(repeated))
                    throw new InvalidOperationException($"Retired controls remain registered at generation {generation}");
                item.IsChecked = false;
                repeated.IsChecked = false;
                await Task.Delay(100);
                await _queue.WhenIdle;
                if (Writes != before + 2)
                    throw new InvalidOperationException("Detached controls submitted an edit");
                item = null;
                repeated = null;
            }
            return retired;
        }
    }
}
#endif
