using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.Windows.Fonts;

namespace OpenSynapse.App;

/// <summary>
/// Applies the interface-font preference to the shared application font tokens.
/// Existing controls are retargeted in place so switching fonts does not reload
/// pages or disturb device state, open editors, or unsaved input.
/// </summary>
internal static class AppFontService
{
    private const string RegularKey = "AppFontFamily";
    private const string SemiBoldKey = "AppFontSemiBoldFamily";
    private const string BoldKey = "AppFontBoldFamily";
    private static readonly Dictionary<string, FontSlot> KnownSources =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConditionalWeakTable<DependencyObject, object> ExcludedElements = new();
    private static FontSet? _builtIn;
    private static FontSet? _current;
    private static bool _initialized;

    private enum FontSlot
    {
        Regular,
        SemiBold,
        Bold,
    }

    public static string SelectedFamily { get; private set; } = AppUiFontSettings.BuiltInFamily;

    public static void Initialize(Action<string>? log = null)
    {
        if (_initialized) return;

        var resources = Application.Current.Resources;
        var builtIn = new FontSet(
            (FontFamily)resources[RegularKey],
            (FontFamily)resources[SemiBoldKey],
            (FontFamily)resources[BoldKey]);
        _builtIn = builtIn;
        RegisterKnown(builtIn);

        var saved = AppUiFontSettings.Load();
        var installed = InstalledFontLibrary.RefreshFontFamilies();
        var selected = ResolveInstalledFamily(installed, saved);
        if (selected is null)
        {
            log?.Invoke($"Saved UI font '{saved}' is not installed; using the bundled font.");
            selected = AppUiFontSettings.BuiltInFamily;
        }

        var target = selected.Length == 0 ? builtIn : CreateFontSet(selected);
        if (!ReferenceEquals(target, builtIn))
        {
            try
            {
                ApplyResourcesAndStyles(target);
            }
            catch (Exception exception)
            {
                log?.Invoke($"Applying the saved UI font failed: {exception}");
                selected = AppUiFontSettings.BuiltInFamily;
                target = builtIn;
                try { ApplyResourcesAndStyles(builtIn); }
                catch (Exception rollbackException)
                {
                    log?.Invoke($"Restoring the bundled UI font failed: {rollbackException}");
                }
            }
        }

        _current = target;
        SelectedFamily = selected;
        _initialized = true;
        if (!StringComparer.Ordinal.Equals(saved, selected))
        {
            try { AppUiFontSettings.Save(selected); }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                log?.Invoke($"Rewriting the normalized UI font preference failed: {exception.Message}");
            }
        }
    }

    public static IReadOnlyList<string> RefreshInstalledFonts(bool notifyWindows = false) =>
        notifyWindows ? InstalledFontLibrary.RefreshAfterImport() : InstalledFontLibrary.RefreshFontFamilies();

    public static FontFamily GetBuiltInFontFamily() =>
        _builtIn?.Regular ??
        (FontFamily)Application.Current.Resources[RegularKey];

    /// <summary>
    /// Selects a family from the installed-font library, or the bundled font for
    /// an empty/null value. Returns false without changing the current selection
    /// when the family is not available or the preference cannot be saved.
    /// </summary>
    public static bool TrySelect(string? family, out Exception? error)
    {
        error = null;
        if (!_initialized || _current is null || _builtIn is null)
        {
            error = new InvalidOperationException("The UI font service is not initialized.");
            return false;
        }

        var requested = AppUiFontSettings.Normalize(family);
        var installed = InstalledFontLibrary.GetFontFamilies();
        var selected = ResolveInstalledFamily(installed, requested);
        if (selected is null) return false;
        if (StringComparer.Ordinal.Equals(selected, SelectedFamily)) return true;

        var previousSelected = SelectedFamily;
        var previousSet = _current;
        FontSet target;
        try
        {
            target = selected.Length == 0 ? _builtIn : CreateFontSet(selected);
        }
        catch (Exception exception)
        {
            error = exception;
            return false;
        }
        try
        {
            AppUiFontSettings.Save(selected);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            error = exception;
            return false;
        }

        try
        {
            ApplyResourcesAndStyles(target);
        }
        catch (Exception exception)
        {
            error = exception;
            try { ApplyResourcesAndStyles(previousSet); }
            catch (Exception rollbackException)
            {
                System.Diagnostics.Debug.WriteLine($"UI font rollback failed: {rollbackException}");
            }
            try { AppUiFontSettings.Save(previousSelected); }
            catch (Exception saveException) when (
                saveException is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                System.Diagnostics.Debug.WriteLine($"UI font preference rollback failed: {saveException.Message}");
            }
            return false;
        }

        _current = target;
        SelectedFamily = selected;
        return true;
    }

    public static void ApplyToTree(DependencyObject? root)
    {
        if (root is null || !_initialized || _current is null) return;
        ApplyToElement(root, _current);
    }

    /// <summary>
    /// Keeps font-preview labels on their advertised typeface while the rest of
    /// the visual tree follows the selected interface font.
    /// </summary>
    public static void ExcludeFromFontUpdates(DependencyObject element)
    {
        ExcludedElements.Remove(element);
        ExcludedElements.Add(element, new object());
    }

    private static string? ResolveInstalledFamily(IReadOnlyList<string> installed, string requested)
    {
        if (requested.Length == 0) return AppUiFontSettings.BuiltInFamily;
        foreach (var family in installed)
        {
            if (StringComparer.OrdinalIgnoreCase.Equals(family, requested)) return family;
        }
        return null;
    }

    private static FontSet CreateFontSet(string family)
    {
        // WinUI resolves a family regardless of the requested weight, but separate
        // source strings let us restore the exact bundled Regular/SemiBold/Bold
        // face after a round trip through a custom family. Repeating a valid family
        // in the fallback list never changes the glyphs it selects.
        var set = new FontSet(
            new FontFamily(family),
            new FontFamily($"{family}, {family}"),
            new FontFamily($"{family}, {family}, {family}"));
        RegisterKnown(set);
        return set;
    }

    private static void RegisterKnown(FontSet set)
    {
        KnownSources[set.Regular.Source] = FontSlot.Regular;
        KnownSources[set.SemiBold.Source] = FontSlot.SemiBold;
        KnownSources[set.Bold.Source] = FontSlot.Bold;
    }

    private static void ApplyResourcesAndStyles(FontSet to)
    {
        var resources = Application.Current.Resources;
        resources[RegularKey] = to.Regular;
        resources[SemiBoldKey] = to.SemiBold;
        resources[BoldKey] = to.Bold;
        PatchResourceDictionary(resources, to);
    }

    private static void ApplyToElement(DependencyObject element, FontSet target)
    {
        try
        {
            if (element is FrameworkElement framework && framework.Resources.Count > 0)
            {
                PatchResourceDictionary(framework.Resources, target);
            }

            if (!ExcludedElements.TryGetValue(element, out _))
            {
                switch (element)
                {
                    case Control control:
                        SetMappedFont(control.FontFamily, target, value => control.FontFamily = value);
                        break;
                    case TextBlock textBlock:
                        SetMappedFont(textBlock.FontFamily, target, value => textBlock.FontFamily = value);
                        break;
                    case RichTextBlock richTextBlock:
                        SetMappedFont(richTextBlock.FontFamily, target, value => richTextBlock.FontFamily = value);
                        break;
                }
            }
        }
        catch (Exception exception)
        {
            // A stale template or a resource dictionary sealed by native code must
            // not stop the rest of the window from receiving the new font.
            System.Diagnostics.Debug.WriteLine($"UI font update skipped an element: {exception.Message}");
        }

        var count = VisualTreeHelper.GetChildrenCount(element);
        for (var index = 0; index < count; index++)
        {
            ApplyToElement(VisualTreeHelper.GetChild(element, index), target);
        }
    }

    private static void SetMappedFont(
        FontFamily current, FontSet target, Action<FontFamily> assign)
    {
        if (current?.Source is not { } source || !KnownSources.TryGetValue(source, out var slot)) return;
        var replacement = target[slot];
        if (!StringComparer.OrdinalIgnoreCase.Equals(current.Source, replacement.Source)) assign(replacement);
    }

    private static void PatchResourceDictionary(ResourceDictionary dictionary, FontSet target)
    {
        var clonedStyles = new Dictionary<Style, Style>(ReferenceEqualityComparer.Instance);
        var replacements = new List<KeyValuePair<object, object>>();
        foreach (var entry in dictionary)
        {
            if (entry.Value is not Style style) continue;
            var replacement = CloneStyle(style, target, clonedStyles);
            if (!ReferenceEquals(replacement, style))
            {
                replacements.Add(new KeyValuePair<object, object>(entry.Key, replacement));
            }
        }

        foreach (var replacement in replacements)
        {
            dictionary[replacement.Key] = replacement.Value;
        }
    }

    private static Style CloneStyle(
        Style style, FontSet target, Dictionary<Style, Style> clones)
    {
        if (clones.TryGetValue(style, out var existing)) return existing;

        var baseStyle = style.BasedOn is { } basedOn
            ? CloneStyle(basedOn, target, clones)
            : null;
        var changed = !ReferenceEquals(baseStyle, style.BasedOn);
        var setters = new List<Setter>(style.Setters.Count);
        foreach (var setterBase in style.Setters)
        {
            if (setterBase is not Setter setter) continue;
            var value = setter.Value;
            if (value is FontFamily { Source: { } source } && KnownSources.TryGetValue(source, out var slot))
            {
                value = target[slot];
                changed = true;
            }
            setters.Add(new Setter { Property = setter.Property, Value = value });
        }

        if (!changed)
        {
            clones[style] = style;
            return style;
        }

        var clone = new Style { TargetType = style.TargetType };
        if (baseStyle is not null) clone.BasedOn = baseStyle;
        foreach (var setter in setters) clone.Setters.Add(setter);
        clones[style] = clone;
        return clone;
    }

    private sealed record FontSet(FontFamily Regular, FontFamily SemiBold, FontFamily Bold)
    {
        public FontFamily this[FontSlot slot] => slot switch
        {
            FontSlot.SemiBold => SemiBold,
            FontSlot.Bold => Bold,
            _ => Regular,
        };
    }
}
