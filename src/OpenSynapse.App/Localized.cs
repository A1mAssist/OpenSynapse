using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Runtime.CompilerServices;

namespace OpenSynapse.App;

public sealed class Localized : DependencyObject
{
    private static readonly ConditionalWeakTable<DependencyObject, string> Elements = new();

    public static readonly DependencyProperty UidProperty = DependencyProperty.RegisterAttached(
        "Uid",
        typeof(string),
        typeof(Localized),
        new PropertyMetadata(null, UidChanged));

    public static void SetUid(DependencyObject element, string value) =>
        element.SetValue(UidProperty, value);

    public static string GetUid(DependencyObject element) =>
        (string)element.GetValue(UidProperty);

    // Only a language change needs to reach other pages and off-tree flyouts.
    public static void Refresh()
    {
        foreach (var (element, uid) in Elements)
        {
            try
            {
                Apply(element, uid);
            }
            catch
            {
                // A stale template element must not prevent the rest of the window from updating.
            }
        }
    }

    public static void Refresh(DependencyObject element) => Apply(element, GetUid(element));

    private static void UidChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (args.NewValue is not string uid)
        {
            Elements.Remove(element);
            return;
        }

        Elements.AddOrUpdate(element, uid);
        Apply(element, uid);
    }

    private static void Apply(DependencyObject element, string uid)
    {
        // Bare keys are also used by AppStrings.Text; keep them as a primary-property
        // fallback instead of creating a conflicting PRI value-and-subtree resource.
        var primary = AppStrings.TryGet(uid);

        if (element is TextBlock textBlock && (AppStrings.TryGet($"{uid}/Text") ?? primary) is { } text)
        {
            textBlock.Text = text;
        }
        else if (element is MenuFlyoutItem menuItem && (AppStrings.TryGet($"{uid}/Text") ?? primary) is { } menuText)
        {
            menuItem.Text = menuText;
        }
        else if (element is ToggleMenuFlyoutItem toggleMenuItem && (AppStrings.TryGet($"{uid}/Text") ?? primary) is { } toggleMenuText)
        {
            toggleMenuItem.Text = toggleMenuText;
        }
        else if (element is MenuFlyoutSubItem submenu && (AppStrings.TryGet($"{uid}/Text") ?? primary) is { } submenuText)
        {
            submenu.Text = submenuText;
        }

        if (element is ContentControl contentControl && element is not Expander &&
            (AppStrings.TryGet($"{uid}/Content") ??
             AppStrings.TryGet($"{uid}/Text") ??
             primary) is { } content)
        {
            contentControl.Content = content;
        }
        var header = element is NumberBox or ComboBox or Expander or ToggleSwitch or Controls.SegmentedControl
            ? AppStrings.TryGet($"{uid}/Header") ?? primary : null;
        if (element is Controls.SegmentedControl segments && header is not null) segments.SetHeader(header);
        if (element is NumberBox numberBox && header is not null)
        {
            numberBox.Header = header;
        }
        if (element is ComboBox comboBox)
        {
            if (header is not null) comboBox.Header = header;
            if (AppStrings.TryGet($"{uid}/PlaceholderText") is { } comboPlaceholder)
                comboBox.PlaceholderText = comboPlaceholder;
        }
        if (element is Expander expander && header is not null) expander.Header = header;
        if (element is TextBox textBox && AppStrings.TryGet($"{uid}/PlaceholderText") is { } placeholder)
        {
            textBox.PlaceholderText = placeholder;
        }
        if (element is ToggleSwitch toggleSwitch)
        {
            if (header is not null) toggleSwitch.Header = header;
            toggleSwitch.OnContent = AppStrings.TryGet($"{uid}/OnContent") ?? toggleSwitch.OnContent;
            toggleSwitch.OffContent = AppStrings.TryGet($"{uid}/OffContent") ?? toggleSwitch.OffContent;
        }
        if (element is InfoBar infoBar)
        {
            infoBar.Title = AppStrings.TryGet($"{uid}/Title") ?? infoBar.Title;
            infoBar.Message = AppStrings.TryGet($"{uid}/Message") ?? infoBar.Message;
        }
        if (AppStrings.TryGet($"{uid}/[using:Microsoft.UI.Xaml.Automation]AutomationProperties/Name") is { } name)
        {
            AutomationProperties.SetName(element, name);
        }
        if (AppStrings.TryGet($"{uid}/[using:Microsoft.UI.Xaml.Controls]ToolTipService/ToolTip") is { } tooltip)
        {
            ToolTipService.SetToolTip(element, tooltip);
        }
    }

    public static void RefreshTree(DependencyObject element)
    {
        try
        {
            var uid = GetUid(element);
            if (!string.IsNullOrWhiteSpace(uid))
            {
                Apply(element, uid);
            }
        }
        catch
        {
            // A template element whose native peer is already gone must not take the
            // whole tree down: this runs from a WinRT event callback, where a
            // managed exception cannot cross the ABI boundary and would kill the app.
            // Its children are still visited below.
        }

        // A new page and its ScrollViewer can still be untemplated. Reapply the
        // language after XAML has assigned any literal Text/Content fallbacks.
        var count = VisualTreeHelper.GetChildrenCount(element);
        if (count == 0 && element is UserControl { Content: { } root })
            RefreshTree(root);
        if (count == 0 && element is ScrollViewer { Content: UIElement content })
            RefreshTree(content);
        for (var index = 0; index < count; index++)
        {
            RefreshTree(VisualTreeHelper.GetChild(element, index));
        }
    }
}
