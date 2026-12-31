using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace OpenSynapse.App.Views;

/// <summary>Groups existing cards without replacing their capability bindings.</summary>
internal sealed class PageSections
{
    private readonly Dictionary<string, (StackPanel Content, ToggleButton Button)> _sections = new();
    private readonly Dictionary<string, string> _remembered;
    private readonly StackPanel _root;
    private readonly Func<string, FrameworkElement>? _load;
    private readonly DevicePanelCache? _cache;
    private readonly Dictionary<FrameworkElement, DeferredCard> _deferred = [];
    private readonly StackPanel _tabs = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly string _defaultSection;
    private string _context = "";
    private string? _selected;
    private string? _revealed;
    private bool _refreshQueued;
    internal string? Selected => _selected;
    internal event Action<string>? SelectionChanged;

    internal PageSections(StackPanel root, string defaultSection, Func<string, FrameworkElement>? load = null,
        Dictionary<string, string>? remembered = null, DevicePanelCache? cache = null)
    {
        _root = root;
        _load = load;
        _cache = cache;
        _remembered = remembered ?? new(StringComparer.Ordinal);
        _defaultSection = defaultSection;
        foreach (var (host, name) in DeferredCards(root))
        {
            var tag = (string)host.Tag;
            host.Tag = tag[..tag.IndexOf(':')];
            if (load is not null) _deferred.Add(host, new DeferredCard(name));
        }
        var cards = root.Children.OfType<FrameworkElement>().Where(card => card.Tag is string tag &&
            (tag.StartsWith("DeviceGroup", StringComparison.Ordinal) || tag.StartsWith("SettingsGroup", StringComparison.Ordinal))).ToArray();
        if (cards.Length == 0) return;
        var first = root.Children.IndexOf(cards[0]);
        string[] order = ["DeviceGroupKeys", "DeviceGroupDpi", "DeviceGroupPerformance", "DeviceGroupAudio", "DeviceGroupThx", "DeviceGroupMicrophone",
            "DeviceGroupLighting", "DeviceGroupPower", "DeviceGroupOther", "SettingsGroupGeneral",
            "SettingsGroupComponents", "SettingsGroupDeviceSupport", "SettingsGroupDisplay", "SettingsGroupLighting", "SettingsGroupAdvanced", "SettingsGroupAbout"];
        foreach (var card in cards.OrderBy(card => Array.IndexOf(order, (string)card.Tag)))
        {
            var key = (string)card.Tag;
            if (!_sections.TryGetValue(key, out var section))
            {
                var button = new ToggleButton();
                Localized.SetUid(button, key);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(button, key);
                var content = new StackPanel { Spacing = 16 };
                _sections[key] = section = (content, button);
                _tabs.Children.Add(button);
                button.Click += (_, _) =>
                {
                    Select(key);
                    _tabs.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
                };
            }
            root.Children.Remove(card);
            section.Content.Children.Add(card);
            ObserveVisibility(card, root);
        }
        root.Children.Insert(first++, new ScrollViewer { Content = _tabs, HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden, VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
        foreach (var section in _sections.Values) root.Children.Insert(first++, section.Content);
        root.DataContextChanged += (_, _) => QueueRefresh(root);
        Refresh();
    }

    // DeviceGroupX:BodyName leaves the capability binding on the host, outside x:Load.
    // Two-column rows can have independently supported cards in each column.
    internal static IEnumerable<(FrameworkElement Host, string Name)> DeferredCards(StackPanel root)
    {
        foreach (var card in root.Children.OfType<FrameworkElement>())
        {
            if (card.Tag is not string tag || !tag.StartsWith("DeviceGroup", StringComparison.Ordinal)) continue;
            var colon = tag.IndexOf(':');
            if (colon >= 0) yield return (card, tag[(colon + 1)..]);
            else if (card is Panel row)
                foreach (var child in row.Children.OfType<FrameworkElement>())
                    if (child.Tag is string nested && nested.StartsWith("DeviceGroup", StringComparison.Ordinal) &&
                        (colon = nested.IndexOf(':')) >= 0)
                        yield return (child, nested[(colon + 1)..]);
        }
    }

    internal void SetContext(string context)
    {
        if (_context == context && _load is null) return;
        if (_context != context) _selected = null;
        _revealed = null;
        _context = context;
        Refresh();
    }

    internal void Select(string key, bool remember = true)
    {
        if (!_sections.TryGetValue(key, out var target) || target.Button.Visibility != Visibility.Visible) return;
        var changed = _selected != key;
        _selected = key;
        if (remember) { _remembered[_context] = key; _revealed = null; }
        if (_load is not null && _cache is { Visible: true } && _root.Visibility == Visibility.Visible && _root.DataContext is not null)
        {
            foreach (var (host, card) in _deferred)
            {
                if (card.Loaded || host.Visibility != Visibility.Visible || host.Tag as string != key) continue;
                var body = _load(card.Name);
                card.Loaded = true;
                _cache.Track(body, () => _cache.Visible && _root.Visibility == Visibility.Visible &&
                    _selected == key && host.Visibility == Visibility.Visible, () => card.Loaded = false);
            }
        }
        foreach (var (id, section) in _sections)
        {
            section.Button.IsChecked = id == key;
            section.Content.Visibility = id == key ? Visibility.Visible : Visibility.Collapsed;
        }
        if (changed) SelectionChanged?.Invoke(key);
        _cache?.Update();
    }

    internal void Reveal(FrameworkElement target)
    {
        for (FrameworkElement? element = target; element is not null; element = element.Parent as FrameworkElement)
            foreach (var (key, section) in _sections)
                if (ReferenceEquals(element, section.Content) || section.Content.Children.Contains(element))
                {
                    _revealed = key;
                    Select(key, remember: false);
                    return;
                }
    }

    private void QueueRefresh(FrameworkElement root)
    {
        if (_refreshQueued) return;
        _refreshQueued = root.DispatcherQueue.TryEnqueue(() => { _refreshQueued = false; Refresh(); });
    }

    private void ObserveVisibility(FrameworkElement element, FrameworkElement root)
    {
        element.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => QueueRefresh(root));
        if (_deferred.ContainsKey(element)) return;
        if (element is Panel panel)
            foreach (var child in panel.Children.OfType<FrameworkElement>()) ObserveVisibility(child, root);
        else if (ContentRoot(element) is { } content) ObserveVisibility(content, root);
    }

    private void Refresh()
    {
        foreach (var section in _sections.Values)
            section.Button.Visibility = section.Content.Children.OfType<FrameworkElement>().Any(HasVisibleContent)
                ? Visibility.Visible : Visibility.Collapsed;
        var preference = _revealed ?? _remembered.GetValueOrDefault(_context) ?? (_load is null ? _selected : null);
        var selected = preference is not null && _sections.TryGetValue(preference, out var previous) &&
            previous.Button.Visibility == Visibility.Visible ? preference :
            _sections.TryGetValue(_defaultSection, out var preferred) && preferred.Button.Visibility == Visibility.Visible
                ? _defaultSection : _sections.FirstOrDefault(pair => pair.Value.Button.Visibility == Visibility.Visible).Key;
        _tabs.Visibility = _sections.Values.Count(section => section.Button.Visibility == Visibility.Visible) > 1
            ? Visibility.Visible : Visibility.Collapsed;
        if (selected is not null) Select(selected, remember: false);
        else
        {
            _selected = null;
            foreach (var section in _sections.Values) section.Content.Visibility = Visibility.Collapsed;
            _cache?.Update();
        }
    }

    private static FrameworkElement? ContentRoot(FrameworkElement element) => element switch
    {
        Border border => border.Child as FrameworkElement,
        UserControl control => control.Content as FrameworkElement,
        _ => null,
    };

    private bool HasVisibleContent(FrameworkElement element) => element.Visibility == Visibility.Visible &&
        (_deferred.ContainsKey(element) || (element is Panel panel ? panel.Children.OfType<FrameworkElement>().Any(HasVisibleContent) :
            ContentRoot(element) is not { } content || HasVisibleContent(content)));

    private sealed class DeferredCard(string name)
    {
        internal string Name { get; } = name;
        internal bool Loaded;
    }
}
