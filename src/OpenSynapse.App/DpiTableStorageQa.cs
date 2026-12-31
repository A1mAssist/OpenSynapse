#if DEBUG
using OpenSynapse.Core.Profiles;

namespace OpenSynapse.App;

internal static class DpiTableStorageQa
{
    internal static async Task RunAsync()
    {
        var path = Path.Combine(Path.GetTempPath(), $"dpi-{Guid.NewGuid():N}.json");
        var document = ProfileDocument.CreateDefault();
        var values = new[] { 400, 800, 1250, 1250, 3200, 6400 };
        foreach (var count in new byte[] { 5, 6 })
        {
            var last = values[count - 1];
            document.Devices[$"0000:0000:qa-{count}"] = new()
            {
                Viper = new() { DpiStages = new()
                {
                    Stages = [new() { Number = 1, X = last, Y = last }], ActiveStage = 1,
                    RememberedActiveStage = count,
                    RememberedStages = values.Take(count).Select((dpi, i) =>
                        new ViperDpiStageProfile { Number = (byte)(i + 1), X = dpi, Y = dpi }).ToList(),
                } },
            };
        }
        try
        {
            await new ProfileStore(path).SaveAsync(document.Clone());
            var loaded = await new ProfileStore(path).LoadAsync();
            foreach (var count in new byte[] { 5, 6 })
            {
                var table = loaded.Devices[$"0000:0000:qa-{count}"].Viper.DpiStages!;
                if (table.Stages.Count != 1 || table.RememberedActiveStage != count ||
                    !table.RememberedStages.Select(r => (r.Number, r.X, r.Y)).SequenceEqual(
                        values.Take(count).Select((dpi, i) => ((byte)(i + 1), dpi, dpi))))
                    throw new InvalidOperationException($"DPI history lost rows for {count} stages");
            }
        }
        finally { File.Delete(path); }
    }
}
#endif
