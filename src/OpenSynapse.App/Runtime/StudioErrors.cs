using System.Text.Json;

namespace OpenSynapse.App.Runtime;

internal static class StudioErrors
{
    internal static bool IsExpected(Exception error) =>
        error is IOException or InvalidDataException or TimeoutException or InvalidOperationException or JsonException or
            UnauthorizedAccessException or System.ComponentModel.Win32Exception or ArgumentException or
            NotSupportedException or FormatException or OverflowException;
}
