using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Devices;
using Windows.Foundation;

namespace OpenSynapse.App;

public sealed partial class MainWindow
{
    private readonly SemaphoreSlim _deviceNavigationGate = new(1, 1);
    private readonly Dictionary<string, double> _deviceScrollOffsets = new(StringComparer.OrdinalIgnoreCase);
    private bool _syncingDeviceNavigation;
    private bool _deviceNavigationRefreshPending;
    private int _deviceNavigationRevision;
    private string? _selectedDeviceKey;
    private string? _requestedDeviceKey;
    private object? _displayedDeviceSource;
    private NavigationViewItem? _deviceDragItem;
    private object? _deviceDragSource;
    private Point _deviceDragOrigin;
    private uint _deviceDragPointerId;
    private bool _deviceDragStarted;
    private bool _deviceNavigationPointerDragInitialized;
    private bool _suppressDeviceNavigationInvoke;

    private static string DeviceNavigationKey(object source) =>
        $"{source.GetType().Name}:{MainViewModel.DeviceSourceIdentity(source, source.GetType().Name)}";

    // Instance ids and HID paths change on re-enumeration, so persist the order
    // against the model rather than the current endpoint.
    private static string DeviceOrderKey(ConnectedDeviceRowViewModel row) =>
        $"{row.Category}|{row.ProductId:X4}|{row.Name}";

    private IEnumerable<ConnectedDeviceRowViewModel> OrderedDeviceRows()
    {
        var rows = _viewModel.ConnectedDevices
            .Where(row => !(_viewModel.IsLiteMode && row.Category == DeviceCategory.Laptop));
        // The laptop owns the Blade page and stays on top regardless of the saved order.
        return DeviceNavigationOrder.Apply(
            rows,
            _behaviorSettings.DeviceNavigationOrder,
            DeviceOrderKey,
            row => row.Category == DeviceCategory.Laptop);
    }

    private ConnectedDeviceRowViewModel? DefaultNavigationDevice() =>
        DevicesNavigationItem.MenuItems.OfType<NavigationViewItem>()
            .Select(item => (ConnectedDeviceRowViewModel)item.Tag)
            .FirstOrDefault(row => StringComparer.OrdinalIgnoreCase.Equals(
                DeviceNavigationKey(row.Source), _requestedDeviceKey ?? _selectedDeviceKey))
        ?? DevicesNavigationItem.MenuItems.OfType<NavigationViewItem>()
            .Select(item => (ConnectedDeviceRowViewModel)item.Tag).FirstOrDefault();

    private NavigationViewItem? FindDeviceNavigationItem(object source) =>
        DevicesNavigationItem.MenuItems.OfType<NavigationViewItem>()
            .FirstOrDefault(item => item.Tag is ConnectedDeviceRowViewModel row &&
                StringComparer.OrdinalIgnoreCase.Equals(DeviceNavigationKey(row.Source), DeviceNavigationKey(source)));

    private void RefreshDeviceNavigation()
    {
        if (_lifetime.IsCancellationRequested) return;
        // Discovery can complete during an awaited device read; finish that selection first.
        if (_deviceNavigationGate.CurrentCount == 0)
        {
            _deviceNavigationRefreshPending = true;
            return;
        }
        var existing = DevicesNavigationItem.MenuItems.OfType<NavigationViewItem>()
            .ToDictionary(item => DeviceNavigationKey(((ConnectedDeviceRowViewModel)item.Tag).Source),
                StringComparer.OrdinalIgnoreCase);
        var desired = new List<NavigationViewItem>();
        foreach (var row in OrderedDeviceRows())
        {
            var key = DeviceNavigationKey(row.Source);
            if (!existing.TryGetValue(key, out var item))
            {
                item = new NavigationViewItem
                {
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Icon = new FontIcon
                    {
                        Glyph = row.IconGlyph,
                        FontFamily = (FontFamily)Application.Current.Resources["IconFontFamily"],
                        FontSize = 16,
                    },
                };
                // Gestures and the context menu depend on the row, not on its
                // current snapshot, so attach them when the row is created.
                // Re-attaching on every refresh leaks duplicate handlers.
                ConfigureDeviceNavigationReorder(item);
                AutomationProperties.SetAutomationId(item, $"DeviceNavigation_{key}");
            }
            item.Tag = row;
            var label = item.Content as TextBlock ?? new TextBlock
            {
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
            };
            label.Text = row.Name.StartsWith("Razer ", StringComparison.Ordinal)
                ? row.Name[6..] : row.Name;
            // Keep the label hit-testable so a click on the device name reaches
            // the child NavigationViewItem; blank space still hits the row.
            label.IsHitTestVisible = true;
            item.Content = label;
            AutomationProperties.SetName(item, row.Name);
            ToolTipService.SetToolTip(item, row.Name);
            desired.Add(item);
        }

        _syncingDeviceNavigation = true;
        try
        {
            SetDeviceNavigationItems(desired);
            if (_currentPage == "devices")
            {
                _devicesPage?.SetDeviceHeader(_displayedDeviceSource is { } displayed
                    ? FindDeviceNavigationItem(displayed)?.Tag as ConnectedDeviceRowViewModel : null);
                RootNavigationView.SelectedItem = _displayedDeviceSource is { } source
                    ? FindDeviceNavigationItem(source) ?? DevicesNavigationItem
                    : DevicesNavigationItem;
            }
        }
        finally { _syncingDeviceNavigation = false; }

        UpdateNavigationPaneWidth();
        if (_currentPage != "devices") return;
        if (DefaultNavigationDevice() is { } target)
        {
            if (!ReferenceEquals(_displayedDeviceSource, target.Source))
                _ = SelectDeviceNavigationAsync(target.Source);
        }
        else
        {
            ++_deviceNavigationRevision;
            _displayedDeviceSource = null;
            _selectedDeviceKey = null;
            _devicesPage?.SelectDevice("none");
        }
    }

    private void SetDeviceNavigationItems(IReadOnlyList<NavigationViewItem> items)
    {
        // An empty group is a page. WinUI rejects selecting a non-selectable item
        // and raises ItemInvoked again, which would keep our queued selection alive.
        DevicesNavigationItem.SelectsOnInvoked = items.Count == 0;
        // Keep existing containers when discovery only refreshes the row snapshots.
        if (DevicesNavigationItem.MenuItems.SequenceEqual(items)) return;
        var expanded = DevicesNavigationItem.IsExpanded;
        // WinUI needs a new expansion transition after an empty child list is populated.
        DevicesNavigationItem.IsExpanded = false;
        DevicesNavigationItem.MenuItems.Clear();
        foreach (var item in items) DevicesNavigationItem.MenuItems.Add(item);
        DevicesNavigationItem.IsExpanded = expanded;
    }

    private void ConfigureDeviceNavigationReorder(NavigationViewItem item)
    {
        var flyout = new MenuFlyout();
        var moveUp = new MenuFlyoutItem { Text = AppStrings.Text("LightingStudioMoveUp") };
        moveUp.Click += (_, _) =>
            MoveDeviceNavigationStep((item.Tag as ConnectedDeviceRowViewModel)?.Source, -1);
        var moveDown = new MenuFlyoutItem { Text = AppStrings.Text("LightingStudioMoveDown") };
        moveDown.Click += (_, _) =>
            MoveDeviceNavigationStep((item.Tag as ConnectedDeviceRowViewModel)?.Source, 1);
        flyout.Items.Add(moveUp);
        flyout.Items.Add(moveDown);
        item.ContextFlyout = flyout;

        // NavigationViewItem swallows the XAML drag gesture and context-flyout
        // request. Keep the menu on the item for keyboard access and open it
        // explicitly from RightTapped; the reorder gesture is handled from the
        // group's pointer input.
        RightTappedEventHandler rightTapped = DeviceNavigationRightTapped;
        item.RemoveHandler(UIElement.RightTappedEvent, rightTapped);
        item.AddHandler(UIElement.RightTappedEvent, rightTapped, true);

        // Also listen on the row itself: in compact mode the children live in
        // a flyout, outside the group's visual tree.
        PointerEventHandler pressed = DeviceNavigationPointerPressed;
        item.RemoveHandler(UIElement.PointerPressedEvent, pressed);
        item.AddHandler(UIElement.PointerPressedEvent, pressed, true);
        PointerEventHandler moved = DeviceNavigationPointerMoved;
        item.RemoveHandler(UIElement.PointerMovedEvent, moved);
        item.AddHandler(UIElement.PointerMovedEvent, moved, true);
        PointerEventHandler released = DeviceNavigationPointerReleased;
        item.RemoveHandler(UIElement.PointerReleasedEvent, released);
        item.AddHandler(UIElement.PointerReleasedEvent, released, true);
        PointerEventHandler canceled = DeviceNavigationPointerCanceled;
        item.RemoveHandler(UIElement.PointerCanceledEvent, canceled);
        item.AddHandler(UIElement.PointerCanceledEvent, canceled, true);
        TappedEventHandler tapped = DeviceNavigationTapped;
        item.RemoveHandler(UIElement.TappedEvent, tapped);
        item.AddHandler(UIElement.TappedEvent, tapped, true);
    }

    private static NavigationViewItem? FindDeviceNavigationAncestor(DependencyObject? element)
    {
        while (element is not null)
        {
            if (element is NavigationViewItem item) return item;
            element = VisualTreeHelper.GetParent(element);
        }

        return null;
    }

    private void DeviceNavigationRightTapped(object sender, RightTappedRoutedEventArgs args)
    {
        var item = FindDeviceNavigationAncestor(args.OriginalSource as DependencyObject)
            ?? sender as NavigationViewItem;
        if (item?.ContextFlyout is not MenuFlyout flyout || flyout.IsOpen) return;
        args.Handled = true;
        flyout.ShowAt(item, new FlyoutShowOptions
        {
            Position = args.GetPosition(item),
            ShowMode = FlyoutShowMode.Standard,
        });
    }

    private void DeviceNavigationTapped(object sender, TappedRoutedEventArgs args)
    {
        // A drag ends with a release that can also raise Tapped; the reorder
        // path owns that gesture and must not switch devices.
        if (_suppressDeviceNavigationInvoke || _syncingDeviceNavigation) return;
        var item = FindDeviceNavigationAncestor(args.OriginalSource as DependencyObject);
        if (item is null || !DevicesNavigationItem.MenuItems.Contains(item) ||
            item.Tag is not ConnectedDeviceRowViewModel row) return;
        args.Handled = true;
        if (!ReferenceEquals(RootNavigationView.SelectedItem, item))
            RootNavigationView.SelectedItem = item;
        _ = SelectDeviceNavigationAsync(row.Source);
    }

    private void InitializeDeviceNavigationPointerDrag()
    {
        if (_deviceNavigationPointerDragInitialized) return;
        _deviceNavigationPointerDragInitialized = true;
        // A row's template parts or the pane's ScrollViewer can take pointer
        // capture during the gesture. Moves then bubble from that element,
        // which is inside the NavigationView, so listen on the root instead
        // of the row or the group.
        RootNavigationView.AddHandler(UIElement.PointerPressedEvent,
            new PointerEventHandler(DeviceNavigationPointerPressed), true);
        RootNavigationView.AddHandler(UIElement.PointerMovedEvent,
            new PointerEventHandler(DeviceNavigationPointerMoved), true);
        RootNavigationView.AddHandler(UIElement.PointerReleasedEvent,
            new PointerEventHandler(DeviceNavigationPointerReleased), true);
        RootNavigationView.AddHandler(UIElement.PointerCanceledEvent,
            new PointerEventHandler(DeviceNavigationPointerCanceled), true);
    }

    private void DeviceNavigationPointerPressed(object sender, PointerRoutedEventArgs args)
    {
        var item = FindDeviceNavigationAncestor(args.OriginalSource as DependencyObject);
        if (item is null || !DevicesNavigationItem.MenuItems.Contains(item) ||
            item.Tag is not ConnectedDeviceRowViewModel row) return;
        var point = args.GetCurrentPoint(RootNavigationView);
        if (point.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse
                ? !point.Properties.IsLeftButtonPressed
                : !point.IsInContact) return;

        _deviceDragItem = item;
        _deviceDragSource = row.Source;
        _deviceDragOrigin = point.Position;
        _deviceDragPointerId = point.PointerId;
        _deviceDragStarted = false;
    }

    private void DeviceNavigationPointerMoved(object sender, PointerRoutedEventArgs args)
    {
        if (_deviceDragItem is null) return;
        var point = args.GetCurrentPoint(RootNavigationView);
        if (point.PointerId != _deviceDragPointerId)
        {
            return;
        }

        if (!_deviceDragStarted)
        {
            var dx = point.Position.X - _deviceDragOrigin.X;
            var dy = point.Position.Y - _deviceDragOrigin.Y;
            // A click must still select the device; only a real move starts
            // the reorder.
            if (dx * dx + dy * dy < 36) return;
            _deviceDragStarted = true;
            _deviceDragItem.Opacity = 0.55;
            // Keep the gesture alive even if a template child or the pane's
            // ScrollViewer tries to take the capture for itself.
            if (!RootNavigationView.CapturePointer(args.Pointer))
                _deviceDragItem.CapturePointer(args.Pointer);
        }

        args.Handled = true;
    }

    private void DeviceNavigationPointerReleased(object sender, PointerRoutedEventArgs args)
    {
        if (_deviceDragItem is null) return;
        var point = args.GetCurrentPoint(RootNavigationView);
        if (point.PointerId != _deviceDragPointerId) return;

        var started = _deviceDragStarted;
        var source = _deviceDragSource;
        var target = started ? FindDeviceNavigationDropTarget(point.Position) : null;
        var after = target is not null && IsBelowDeviceNavigationMidpoint(target, point.Position);
        ResetDeviceNavigationDrag(releaseCapture: started);
        if (!started) return;

        args.Handled = true;
        _suppressDeviceNavigationInvoke = true;
        _dispatcherQueue.TryEnqueue(() => _suppressDeviceNavigationInvoke = false);
        if (source is not null && target?.Tag is ConnectedDeviceRowViewModel targetRow)
        {
            ReorderDeviceNavigation(source, targetRow.Source, after);
        }
    }

    private void DeviceNavigationPointerCanceled(object sender, PointerRoutedEventArgs args)
    {
        if (_deviceDragItem is null) return;
        ResetDeviceNavigationDrag(releaseCapture: false);
    }

    private NavigationViewItem? FindDeviceNavigationDropTarget(Point position)
    {
        NavigationViewItem? nearest = null;
        var nearestDistance = double.MaxValue;
        foreach (var item in DevicesNavigationItem.MenuItems.OfType<NavigationViewItem>())
        {
            if (item.Tag is not ConnectedDeviceRowViewModel) continue;
            Point origin;
            try
            {
                origin = item.TransformToVisual(RootNavigationView).TransformPoint(new Point(0, 0));
            }
            catch (ArgumentException)
            {
                // In compact mode the rows live in a popup with its own visual tree.
                continue;
            }
            if (position.X >= origin.X && position.X <= origin.X + item.ActualWidth &&
                position.Y >= origin.Y && position.Y <= origin.Y + item.ActualHeight)
            {
                return item;
            }

            if (position.X < origin.X - 32 || position.X > origin.X + item.ActualWidth + 32)
                continue;
            var distance = position.Y < origin.Y
                ? origin.Y - position.Y
                : position.Y - (origin.Y + item.ActualHeight);
            if (distance < nearestDistance)
            {
                nearestDistance = distance;
                nearest = item;
            }
        }

        // Dropping just above the first row or below the last one is a normal
        // way to move a device to either end.
        return nearestDistance <= 32 ? nearest : null;
    }

    private bool IsBelowDeviceNavigationMidpoint(NavigationViewItem item, Point position)
    {
        var origin = item.TransformToVisual(RootNavigationView).TransformPoint(new Point(0, 0));
        return position.Y > origin.Y + item.ActualHeight / 2;
    }

    private void ResetDeviceNavigationDrag(bool releaseCapture)
    {
        var item = _deviceDragItem;
        if (item is not null) item.Opacity = 1;
        _deviceDragItem = null;
        _deviceDragSource = null;
        _deviceDragPointerId = 0;
        _deviceDragStarted = false;
        if (releaseCapture)
        {
            RootNavigationView.ReleasePointerCaptures();
            DevicesNavigationItem.ReleasePointerCaptures();
            item?.ReleasePointerCaptures();
        }
    }

    private void MoveDeviceNavigationStep(object? source, int delta)
    {
        if (source is null) return;
        var rows = OrderedDeviceRows().ToList();
        var index = rows.FindIndex(row => ReferenceEquals(row.Source, source));
        var target = index + delta;
        if (index < 0 || target < 0 || target >= rows.Count) return;
        if (rows[index].Category == DeviceCategory.Laptop || rows[target].Category == DeviceCategory.Laptop)
        {
            return;
        }

        (rows[index], rows[target]) = (rows[target], rows[index]);
        PersistDeviceNavigationOrder(rows);
    }

    private void ReorderDeviceNavigation(object draggedSource, object targetSource, bool after)
    {
        if (ReferenceEquals(draggedSource, targetSource)) return;
        var rows = OrderedDeviceRows().ToList();
        var from = rows.FindIndex(row => ReferenceEquals(row.Source, draggedSource));
        var to = rows.FindIndex(row => ReferenceEquals(row.Source, targetSource));
        if (from < 0 || to < 0) return;
        if (rows[from].Category == DeviceCategory.Laptop || rows[to].Category == DeviceCategory.Laptop)
        {
            return;
        }

        var moved = rows[from];
        rows.RemoveAt(from);
        var targetIndex = rows.FindIndex(row => ReferenceEquals(row.Source, targetSource));
        rows.Insert(after ? targetIndex + 1 : targetIndex, moved);
        PersistDeviceNavigationOrder(rows);
    }

    private void PersistDeviceNavigationOrder(IReadOnlyList<ConnectedDeviceRowViewModel> rows)
    {
        // Keep offline devices at their old relative position instead of appending
        // them whenever the visible list changes.
        _behaviorSettings.DeviceNavigationOrder = DeviceNavigationOrder.Merge(
            _behaviorSettings.DeviceNavigationOrder,
            rows.Select(DeviceOrderKey).ToList());
        try
        {
            _behaviorSettings.Save();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
            InvalidOperationException or System.Security.SecurityException)
        {
            _diagnosticLog.TryWrite("navigation", $"Device order was not saved: {exception.Message}");
        }

        // Reordering existing menu items is a UI-only move; apply it immediately
        // even while a device selection is awaiting, otherwise a drag looks dead.
        var itemsByRow = DevicesNavigationItem.MenuItems.OfType<NavigationViewItem>()
            .Where(item => item.Tag is ConnectedDeviceRowViewModel)
            .GroupBy(item => (ConnectedDeviceRowViewModel)item.Tag)
            .ToDictionary(group => group.Key, group => group.First());
        if (itemsByRow.Count == rows.Count && rows.All(row => itemsByRow.ContainsKey(row)))
        {
            _syncingDeviceNavigation = true;
            try
            {
                var selected = RootNavigationView.SelectedItem;
                SetDeviceNavigationItems(rows.Select(row => itemsByRow[row]).ToList());
                if (selected is not null) RootNavigationView.SelectedItem = selected;
            }
            finally { _syncingDeviceNavigation = false; }
        }

        RefreshDeviceNavigation();
    }

    private async Task SelectDeviceNavigationAsync(object source)
    {
        var revision = ++_deviceNavigationRevision;
        _requestedDeviceKey = DeviceNavigationKey(source);
        try
        {
            await _deviceNavigationGate.WaitAsync(_lifetime.Token);
            try
            {
                if (revision != _deviceNavigationRevision || _currentPage != "devices") return;
                var page = DevicesPage;
                var key = DeviceNavigationKey(source);
                if (!ReferenceEquals(_displayedDeviceSource, source) || string.IsNullOrEmpty(page.CurrentDeviceRoute()))
                {
                    if (_displayedDeviceSource is not null && _selectedDeviceKey is { } previous)
                        _deviceScrollOffsets[previous] = page.ScrollOffset;
                    var focused = page.XamlRoot is { } root
                        ? FocusManager.GetFocusedElement(root) as FrameworkElement
                        : null;
                    page.IsEnabled = false;
                    try
                    {
                        await page.ShowDeviceAsync(source);
                        if (!ReferenceEquals(_devicesPage, page)) return;
                        page.SetDeviceHeader(FindDeviceNavigationItem(source)?.Tag as ConnectedDeviceRowViewModel);
                        _displayedDeviceSource = source;
                        _selectedDeviceKey = key;
                        page.RestoreScrollOffset(_deviceScrollOffsets.GetValueOrDefault(key));
                    }
                    finally
                    {
                        page.IsEnabled = true;
                        // The page disable is what loses focus; put it back, or at least
                        // land on the device's navigation item when the old control is gone.
                        if (focused?.Focus(FocusState.Programmatic) != true)
                            (FindDeviceNavigationItem(source) ?? DevicesNavigationItem).Focus(FocusState.Programmatic);
                    }
                }
                if (revision != _deviceNavigationRevision || _currentPage != "devices") return;
                _syncingDeviceNavigation = true;
                try { RootNavigationView.SelectedItem = FindDeviceNavigationItem(source) ?? DevicesNavigationItem; }
                finally { _syncingDeviceNavigation = false; }
                page.RefreshAdvancedFeaturesVisibility();
                UpdatePerformanceSamplingState();
            }
            finally
            {
                _deviceNavigationGate.Release();
                if (_deviceNavigationRefreshPending)
                {
                    _deviceNavigationRefreshPending = false;
                    _dispatcherQueue.TryEnqueue(RefreshDeviceNavigation);
                }
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
        {
            _viewModel.ReportApplicationError(exception.Message);
        }
    }
}
