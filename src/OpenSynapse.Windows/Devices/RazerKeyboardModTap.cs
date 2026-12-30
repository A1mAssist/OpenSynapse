using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public static class RazerKeyboardModTap
{
    private static readonly PackJson Defaults = RazerAnalogWire.Definition["modTapDefaults"]
        .Object("models", "hold", "codes", "menuIndex", "keys", "alternate");
    private static readonly PackJson Alternate = Defaults["alternate"].Object("layout", "keys");
    public static readonly byte JapaneseLayoutId = Alternate["layout"].Byte();
    public static readonly byte HoldTime = (byte)Defaults["hold"].Integer(1, byte.MaxValue);
    private static readonly byte[] Codes = Defaults["codes"].Array(1, RazerAnalogWire.ModTap.MaxRows)
        .Select(x => (byte)x.Integer(1, byte.MaxValue)).ToArray();
    private static readonly IReadOnlyList<byte> Normal = Keys(Defaults["keys"]), Japanese = Keys(Alternate["keys"]);
    private static readonly int MenuIndex = Defaults["menuIndex"].Integer(0, Codes.Length - 1);
    public static readonly byte NormalMenuKeyId = Normal[MenuIndex], JapaneseMenuKeyId = Japanese[MenuIndex];
    private static readonly Dictionary<ushort, (string Mode, bool Alternate)> Models =
        TrustedHidData.Products(Defaults["models"], row =>
        {
            var mode = row.Object("ids", "mode", "layout")["mode"].Text();
            if (mode is not ("static" or "probe" or "legacy") || row.Has("layout") && row["layout"].Byte() != JapaneseLayoutId)
                throw row.Error("unsupported-mode-or-layout");
            return (mode, row.Has("layout"));
        });

    private static IReadOnlyList<byte> Keys(PackJson data)
    {
        var ids = data.Array(Codes.Length, Codes.Length).Select(x => (byte)x.Integer(1, byte.MaxValue)).ToArray();
        if (ids.Distinct().Count() != ids.Length) throw data.Error("duplicate-key");
        return Array.AsReadOnly(ids);
    }

    public static bool SupportsStaticHid(ushort productId) =>
        Models.GetValueOrDefault(RazerProductAliases.Canonical(productId)).Mode == "static";

    public static bool IsHidProbeCandidate(ushort productId) =>
        Models.GetValueOrDefault(RazerProductAliases.Canonical(productId)).Mode == "probe";

    public static bool SupportsLegacy(ushort productId) =>
        Models.GetValueOrDefault(RazerProductAliases.Canonical(productId)).Mode == "legacy";

    public static bool UsesJapaneseLayout(ushort productId, byte? layoutId) =>
        Models.GetValueOrDefault(RazerProductAliases.Canonical(productId)).Alternate || layoutId == JapaneseLayoutId;

    public static IReadOnlyList<byte> GetKeyIds(ushort productId, byte? layoutId) =>
        UsesJapaneseLayout(productId, layoutId) ? Japanese : Normal;

    public static IReadOnlyList<RazerAnalogModTapAssignment> GetDefaultAssignments(
        ushort productId, byte? layoutId, bool enabled) =>
        GetKeyIds(productId, layoutId).Select((key, i) => new RazerAnalogModTapAssignment(key, enabled, Codes[i], HoldTime)).ToArray();

    public static bool IsEnabled(RazerAnalogKeyModTapTable table) =>
        table.Entries.Any(entry => entry.Enabled);

    public static IReadOnlyList<RazerAnalogModTapAssignment> CreateTargetAssignments(
        RazerAnalogKeyModTapTable current,
        ushort productId,
        byte? layoutId,
        bool enabled)
    {
        var defaults = GetDefaultAssignments(productId, layoutId, enabled)
            .ToDictionary(entry => entry.KeyId);
        var remaining = defaults.Keys.ToHashSet();
        var seen = new HashSet<byte>();
        var result = new List<RazerAnalogModTapAssignment>(current.Entries.Count + defaults.Count);
        foreach (var entry in current.Entries)
        {
            if (entry.KeyId == 0 || !seen.Add(entry.KeyId))
            {
                continue;
            }

            if (defaults.TryGetValue(entry.KeyId, out var fallback))
            {
                remaining.Remove(entry.KeyId);
                result.Add(new RazerAnalogModTapAssignment(
                    entry.KeyId,
                    enabled,
                    entry.KeyCode == 0 ? fallback.KeyCode : entry.KeyCode,
                    entry.HoldTime == 0 ? fallback.HoldTime : entry.HoldTime));
            }
            else
            {
                result.Add(entry);
            }
        }

        foreach (var keyId in GetKeyIds(productId, layoutId))
        {
            if (remaining.Remove(keyId))
            {
                result.Add(defaults[keyId]);
            }
        }

        if (result.Count > RazerAnalogKeyProtocol.MaxModTapAssignments)
        {
            throw new InvalidDataException("Mod Tap readback contains more assignments than the protocol supports.");
        }

        return result;
    }

    internal static async Task<RazerAnalogKeyModTapTable> ReadAsync(
        RazerHidDeviceService service, RazerHidDeviceConnection connection, byte slot,
        IReadOnlyList<byte> keys, CancellationToken token)
    {
        var table = await service.GetAnalogKeyModTapAssignmentsAsync(connection, slot, keys, token)
            .ConfigureAwait(false);
        if (table.ClassId != slot || table.Entries.Count != keys.Count ||
            !keys.ToHashSet().SetEquals(table.Entries.Select(entry => entry.KeyId)))
            throw new InvalidDataException("Mod Tap returned a different slot or an incomplete key table.");
        return table;
    }

    // A null target synchronizes a slot switch without changing any per-key setting.
    internal static Task<(byte Slot, bool Enabled, Func<CancellationToken, Task>? Restore)> ApplyAsync(
        RazerHidDeviceService service, RazerHidDeviceConnection connection, bool? enabled,
        byte? expectedSlot, CancellationToken cancellationToken) =>
        service.RunExclusiveAsync<(byte, bool, Func<CancellationToken, Task>?)>(connection, async token =>
        {
            var pid = connection.Definition.ProductId;
            var slot = await service.ResolveActiveProfileIdAsync(connection, false, token).ConfigureAwait(false);
            var layout = await service.GetKeyboardLayoutIdAsync(connection, token).ConfigureAwait(false);
            var keys = GetKeyIds(pid, layout);
            var active = await ReadAsync(service, connection, slot, keys, token).ConfigureAwait(false);
            var current = IsEnabled(active);
            token.ThrowIfCancellationRequested();
            if (expectedSlot.HasValue && slot != expectedSlot)
                return (slot, current, null);

            var target = enabled.HasValue && enabled != current
                ? CreateTargetAssignments(active, pid, layout, enabled.Value) : active.Entries;
            var mirror = slot > 1 && RazerHidDeviceService.UsesOnboardProfilePointer(pid);
            var originals = new List<RazerAnalogKeyModTapTable>(2);
            if (mirror)
            {
                var live = await ReadAsync(service, connection, 1, keys, token).ConfigureAwait(false);
                if (!AreEquivalent(live.Entries, target)) originals.Add(live);
            }
            if (!AreEquivalent(active.Entries, target)) originals.Add(active);
            token.ThrowIfCancellationRequested();
            if (originals.Count == 0) return (slot, current, null);

            var attempted = 0;
            try
            {
                await service.RunMappingModeSessionAsync(connection, async ct =>
                {
                    // The live copy goes first on pointer boards. Never mirror an edit to another slot.
                    foreach (var original in originals)
                    {
                        await ConfirmSlotAsync(ct).ConfigureAwait(false);
                        attempted++;
                        await service.SetAnalogKeyModTapAssignmentsAsync(connection, original.ClassId, target, ct)
                            .ConfigureAwait(false);
                    }
                    if (mirror) await VerifyAsync(1, target, ct).ConfigureAwait(false);
                    await VerifyAsync(slot, target, ct).ConfigureAwait(false);
                    await ConfirmSlotAsync(ct).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                }, token, forWrite: true).ConfigureAwait(false);
                return (slot, enabled ?? current, RestoreAsync);
            }
            catch (Exception failure) when (attempted != 0)
            {
                try { await RestoreAsync(CancellationToken.None).ConfigureAwait(false); }
                catch (Exception rollback) { throw new AggregateException("Mod Tap apply and restore failed.", failure, rollback); }
                throw;
            }

            async Task ConfirmSlotAsync(CancellationToken ct)
            {
                if (await service.ResolveActiveProfileIdAsync(connection, false, ct).ConfigureAwait(false) != slot)
                    throw new InvalidDataException("The active Mod Tap slot changed during the write.");
            }

            async Task VerifyAsync(byte id, IReadOnlyList<RazerAnalogModTapAssignment> expected, CancellationToken ct)
            {
                var actual = await ReadAsync(service, connection, id, keys, ct).ConfigureAwait(false);
                if (!AreEquivalent(actual.Entries, expected))
                    throw new InvalidDataException($"Mod Tap slot {id} did not match the requested assignments.");
            }

            async Task RestoreAsync(CancellationToken ct)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(3));
                await service.RunExclusiveAsync(connection, t => service.RunMappingModeSessionAsync(connection, async restore =>
                {
                    var errors = new List<Exception>();
                    foreach (var original in originals.Take(attempted))
                    {
                        try
                        {
                            if (mirror && original.ClassId == 1) await ConfirmSlotAsync(restore).ConfigureAwait(false);
                            await service.SetAnalogKeyModTapAssignmentsAsync(connection, original.ClassId,
                                original.Entries, restore).ConfigureAwait(false);
                            await VerifyAsync(original.ClassId, original.Entries, restore).ConfigureAwait(false);
                        }
                        catch (Exception error) { errors.Add(error); }
                    }
                    if (errors.Count != 0) throw new AggregateException("Mod Tap restore failed.", errors);
                }, t, forWrite: true), timeout.Token).ConfigureAwait(false);
            }
        }, cancellationToken);

    public static bool AreEquivalent(
        IReadOnlyList<RazerAnalogModTapAssignment> left,
        IReadOnlyList<RazerAnalogModTapAssignment> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        var rightByKey = new Dictionary<byte, RazerAnalogModTapAssignment>(right.Count);
        foreach (var entry in right)
        {
            if (entry.KeyId == 0 || !rightByKey.TryAdd(entry.KeyId, entry))
            {
                return false;
            }
        }

        var leftKeys = new HashSet<byte>();
        foreach (var entry in left)
        {
            if (!leftKeys.Add(entry.KeyId) ||
                !rightByKey.TryGetValue(entry.KeyId, out var expected) ||
                expected != entry)
            {
                return false;
            }
        }

        return true;
    }
}
