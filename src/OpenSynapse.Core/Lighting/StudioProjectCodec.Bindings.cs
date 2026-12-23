using System.Text.Json;

namespace OpenSynapse.Core.Lighting;

public static partial class StudioProjectCodec
{
    private static void ReadBindings(StudioProject project, JsonElement extras, bool stored)
    {
        var version = ReadNullableInt(extras, "onboardBindingSchemaVersion");
        if (version > CurrentOnboardBindingSchemaVersion)
        {
            var message = $"Unsupported Studio binding schema: {version}.";
            if (stored) throw new NotSupportedException(message);
            throw new InvalidOperationException(message);
        }

        IEnumerable<StudioOnboardBinding> Read(string name)
        {
            if (!TryGet(extras, name, out var array) || array.ValueKind != JsonValueKind.Array) yield break;
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var device = GetString(item, "deviceId")?.Trim();
                var slot = ReadNullableInt(item, "onboardProfileId");
                var id = GetString(item, "studioProfileId");
                if (string.IsNullOrEmpty(device) || slot is not (>= 1 and <= 255) ||
                    project.Profiles.FirstOrDefault(p => string.Equals(p.Id, id,
                        StringComparison.OrdinalIgnoreCase)) is not { } profile) continue;
                var pid = ReadInt(item, "productId");
                if (pid is < 0 or > ushort.MaxValue) continue;
                yield return new StudioOnboardBinding(device, (ushort)pid, (byte)slot, profile.Id)
                {
                    PhysicalKey = GetString(item, "physicalKey"),
                };
            }
        }

        project.UnconfirmedBindings.AddRange(Read("unconfirmedOnboardBindings"));
        var legacy = version != CurrentOnboardBindingSchemaVersion;
        foreach (var group in Read("onboardProfileBindings").Distinct().GroupBy(b => b.DeviceId, StringComparer.OrdinalIgnoreCase))
        {
            foreach (var item in group)
            {
                // Early builds could pin Default implicitly. A conflict is never last-writer-wins.
                if ((legacy && (item.ProductId == 0 || project.Profiles.Any(p => p.Id == item.StudioProfileId && p.IsDefault))) ||
                    group.Any(b => b != item && (b.OnboardProfileId == item.OnboardProfileId ||
                        b.StudioProfileId == item.StudioProfileId || b.ProductId != item.ProductId)))
                    project.UnconfirmedBindings.Add(item);
                else
                    project.OnboardProfileBindings.Add(item);
            }
        }
    }
}
