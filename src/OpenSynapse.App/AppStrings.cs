using System.Collections.Concurrent;
using Microsoft.Windows.ApplicationModel.Resources;

namespace OpenSynapse.App;

internal static class AppStrings
{
    private static ResourceManager? _manager;
    private static ResourceMap? _resources;
    private static ResourceContext? _context;
    private static readonly ConcurrentDictionary<string, string> ResolvedKeys = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, string?> Values = new(StringComparer.Ordinal);

    public static void Enable(ResourceManager manager) => _manager = manager;

    public static void Reset()
    {
        lock (Values)
        {
            Values.Clear();
            _resources = null;
            _context = null;
        }
    }

    public static string Get(string source)
    {
        if (_manager is null)
        {
            return source;
        }

        if (ResolvedKeys.TryGetValue(source, out var resolvedKey))
        {
            return Load(resolvedKey, source);
        }

        unchecked
        {
            var hash = 2166136261u;
            foreach (var character in source)
            {
                hash = (hash ^ character) * 16777619;
            }

            return Load($"Text_{hash:X8}", source);
        }
    }

    public static IReadOnlyList<string> Get(params string[] values) =>
        values.Select(Get).ToArray();

    public static string Text(string key) => Load(key, key);

    public static IReadOnlyList<string> Texts(params string[] keys) =>
        keys.Select(Text).ToArray();

    public static string FormatText(string key, params object?[] args) =>
        string.Format(System.Globalization.CultureInfo.CurrentCulture, Load(key, key), args);

    internal static string? TryGet(string key)
    {
        if (_manager is null)
        {
            return null;
        }

        try
        {
            lock (Values)
            {
                // Missing optional XAML properties are stable for this language too.
                if (Values.TryGetValue(key, out var value)) return value;
                _resources ??= _manager.MainResourceMap.GetSubtree("Resources");
                if (_context is null)
                {
                    var context = _manager.CreateResourceContext();
                    context.QualifierValues["Language"] = AppLanguageSettings.Effective;
                    _context = context;
                }
                return Values[key] = _resources.TryGetValue(key, _context)?.ValueAsString;
            }
        }
        catch
        {
            return null;
        }
    }

    private static string Load(string key, string fallback)
    {
        // Dynamic option/status text shares the existing XAML Text resource scope.
        var value = TryGet(key) ?? TryGet($"{key}/Text");
        if (string.IsNullOrEmpty(value))
        {
            return fallback;
        }

        ResolvedKeys[value] = key;
        return value;
    }
}
