namespace OpenSynapse.Core.Storage;

public enum AppThemeMode
{
    System = 0,
    Light = 1,
    Dark = 2,
}

public static class AppThemePolicy
{
    public static AppThemeMode Normalize(AppThemeMode mode) =>
        Enum.IsDefined(mode) ? mode : AppThemeMode.System;

    public static bool IsLightTheme(AppThemeMode mode, bool systemIsLight) =>
        mode switch
        {
            AppThemeMode.Light => true,
            AppThemeMode.Dark => false,
            _ => systemIsLight,
        };
}
