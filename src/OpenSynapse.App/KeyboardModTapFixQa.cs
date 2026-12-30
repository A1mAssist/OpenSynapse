using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App;

/// <summary>
/// Directed checks for the 02B0 Mod Tap / onboard-profile fixes. Run the app with
/// --qa-keyboard-modtap: it prints PASS/FAIL lines and exits 0 when all pass.
/// </summary>
internal static class KeyboardModTapFixQa
{
    public static int Run()
    {
        var failures = 0;

        void Check(string name, bool passed)
        {
            Console.WriteLine($"{(passed ? "PASS" : "FAIL")} {name}");
            if (!passed) failures++;
        }

        Check("Mod Tap separates static, probe-only and legacy support",
            RazerKeyboardModTap.SupportsStaticHid(0x02B0) && !RazerKeyboardModTap.SupportsStaticHid(0x0269) &&
            RazerKeyboardModTap.IsHidProbeCandidate(0x0269) && RazerKeyboardModTap.SupportsLegacy(0x02D1) &&
            !RazerKeyboardModTap.IsHidProbeCandidate(0x02D1));
        Check("Mod Tap selects layout by model or keyboard reply",
            RazerKeyboardModTap.GetKeyIds(0x02B0, null) is [62, 64, 129, 57] &&
            RazerKeyboardModTap.GetKeyIds(0x0269, null) is [62, 64, 59, 57] &&
            RazerKeyboardModTap.GetDefaultAssignments(0x02B0, 12, true)[2] == new RazerAnalogModTapAssignment(59, true, 81, 250));
        Check("02B0 uses the onboard-profile pointer",
            RazerHidDeviceService.UsesOnboardProfilePointer(0x02B0));
        Check("02B0 profile replay reads the Esc switch, not its shifted tilde output",
            RazerHuntsmanV3ProKeys.TryGetFirmwareKeyId(0x29, out var esc) && esc == 0x6E &&
            RazerHidDeviceService.IsAnalogMappingKey(0x02B0, esc) &&
            !RazerHidDeviceService.IsAnalogMappingKey(0x02B0, 0x01));
        Check("02A7 uses the onboard-profile pointer",
            RazerHidDeviceService.UsesOnboardProfilePointer(0x02A7));
        Check("non-pointer board is not working-copy synced",
            !RazerHidDeviceService.UsesOnboardProfilePointer(0x029F));

        RazerHuntsmanV3ProKeys.TryGetMappingButtonIds(0x02CD, out var joro);
        Check("Joro unknown layout reads only the 82 common keys including A and right Alt",
            joro.Distinct().Count() == 82 && joro.Count == 82 && joro.Contains((byte)31) && joro.Contains((byte)62) &&
            !joro.Intersect(new byte[] { 14, 45, 56, 129, 150, 151, 152, 153, 154 }).Any());
        foreach (var (layout, extra) in new (byte, byte[])[]
            { (1, []), (6, [45]), (9, [152, 153]), (12, [14, 56, 150, 151, 154]), (140, [14, 56, 150, 151, 154]) })
            Check($"Joro layout {layout} includes only its regional keys",
                RazerHuntsmanV3ProKeys.TryGetMappingButtonIds(0x02CD, out var ids, layout) &&
                ids.ToHashSet().SetEquals(joro.Concat(extra)));
        var firmware = new Dictionary<string, string>
            { [RazerHuntsmanV3ProKeys.ProfileKeyIdMarker] = RazerHuntsmanV3ProKeys.ProfileFirmwareKeyIds };
        Check("Joro never replays the phantom Menu in HID or firmware-id profiles",
            !RazerHuntsmanV3ProKeys.TryResolveProfileButtonId(0x02CD, 101, null, out _) &&
            !RazerHuntsmanV3ProKeys.TryResolveProfileButtonId(0x02CD, 129, firmware, out _) &&
            RazerHuntsmanV3ProKeys.TryResolveProfileButtonId(0x026B, 129, firmware, out _));

        var winRightShift = SoftwareChordShortcutCatalog.ActionFor(0x08, 229);
        var rightShift = winRightShift?.Steps.FirstOrDefault(step => step.Input?.VirtualKey == 0xA1);
        Check("Win+RightShift chord resolves", rightShift is not null);
        Check("Right Shift is not an extended key", rightShift?.Input is { Extended: false });
        var winLeftShift = SoftwareChordShortcutCatalog.ActionFor(0x08, 225);
        var leftShift = winLeftShift?.Steps.FirstOrDefault(step => step.Input?.VirtualKey == 0xA0);
        Check("Left Shift is not an extended key", leftShift?.Input is { Extended: false });
        var winRightCtrl = SoftwareChordShortcutCatalog.ActionFor(0x08, 228);
        var rightCtrl = winRightCtrl?.Steps.FirstOrDefault(step => step.Input?.VirtualKey == 0xA3);
        Check("Right Ctrl is still an extended key", rightCtrl?.Input is { Extended: true });

        var chordId = SoftwareChordShortcutCatalog.MacroId(0x08, 0x04);
        Check("chord macro id parses back",
            SoftwareChordShortcutCatalog.TryParseMacroId(chordId, out var mask, out var usage) &&
            mask == 0x08 && usage == 0x04);
        Check("SoftwareShortcutCatalog.ActionOf resolves the chord id",
            SoftwareShortcutCatalog.ActionOf(chordId) is not null);

        var controlC = new byte[] { 0x01, 0x06 };
        var keyboardKey = RazerHidMappingActions.DecodeKeyboardKey(
            RazerHidMappingFunctions.KeyCode, controlC);
        Check("DecodeKeyboardKey keeps Ctrl+C as a keyboard key",
            keyboardKey?.Group == RazerHidMappingGroup.KeyboardKey);
        var shortcut = RazerHidMappingActions.Decode(
            RazerHidMappingFunctions.KeyCode, controlC);
        Check("Decode baseline still resolves the Windows shortcut preset",
            shortcut?.Group == RazerHidMappingGroup.WindowsShortcut);

        RunModTapReplayChecks(Check);
        Console.WriteLine(failures == 0
            ? "keyboard-modtap QA: PASS"
            : $"keyboard-modtap QA: {failures} failure(s)");
        return failures == 0 ? 0 : 1;
    }

    private static void RunModTapReplayChecks(Action<string, bool> check)
    {
        static (RazerHidDeviceService Service, RazerHidDeviceConnection Connection) Create(
            ModTapQaTransport transport)
        {
            var definition = RazerHidDeviceCatalog.BuiltIn.Find(0x1532, 0x02B0)!;
            var connection = new RazerHidDeviceConnection(definition, "qa", "qa",
                RazerHidEndpointState.Resolved,
                new HashSet<RazerHidBackendCapability>
                {
                    RazerHidBackendCapability.OnboardProfileRead,
                    RazerHidBackendCapability.ModTapRead,
                    RazerHidBackendCapability.ModTapWrite,
                },
                new Dictionary<RazerHidLedZone, RazerHidLightingZoneCapabilities>(), null);
            return (new RazerHidDeviceService(RazerHidDeviceCatalog.BuiltIn, transport), connection);
        }

        var transport = new ModTapQaTransport(2);
        transport.SetEnabled(2, true);
        var (service, connection) = Create(transport);
        var first = RazerKeyboardModTap.ApplyAsync(service, connection, true, 2, CancellationToken.None)
            .GetAwaiter().GetResult();
        check("pointer replay repairs only the stale slot 1 copy",
            first.Slot == 2 && first.Restore is not null && transport.Writes.SequenceEqual(new byte[] { 1 }) &&
            transport.IsEnabled(1) && transport.IsEnabled(2));
        var repeated = RazerKeyboardModTap.ApplyAsync(service, connection, true, 2, CancellationToken.None)
            .GetAwaiter().GetResult();
        check("pointer replay skips both copies when they already match",
            repeated.Slot == 2 && repeated.Restore is null && transport.Writes.Count == 1);

        transport = new ModTapQaTransport(2);
        (service, connection) = Create(transport);
        RazerKeyboardModTap.ApplyAsync(service, connection, true, 2, CancellationToken.None)
            .GetAwaiter().GetResult();
        check("pointer replay writes slot 1 before the active slot",
            transport.Writes.SequenceEqual(new byte[] { 1, 2 }) && transport.IsEnabled(1) && transport.IsEnabled(2));

        transport = new ModTapQaTransport(3);
        (service, connection) = Create(transport);
        var stale = RazerKeyboardModTap.ApplyAsync(service, connection, true, 2, CancellationToken.None)
            .GetAwaiter().GetResult();
        check("a changed slot rejects the stale edit without writing",
            stale.Slot == 3 && stale.Restore is null && transport.Writes.Count == 0);

        transport = new ModTapQaTransport(2) { FailSlot1ReadbackOnce = true };
        (service, connection) = Create(transport);
        var rolledBack = false;
        try
        {
            RazerKeyboardModTap.ApplyAsync(service, connection, true, 2, CancellationToken.None)
                .GetAwaiter().GetResult();
        }
        catch (InvalidDataException)
        {
            rolledBack = true;
        }
        check("a failed dual-slot readback restores both copies",
            rolledBack && !transport.IsEnabled(1) && !transport.IsEnabled(2) &&
            transport.Writes.SequenceEqual(new byte[] { 1, 2, 1, 2 }));
    }

    private sealed class ModTapQaTransport : IRazerFeatureTransport
    {
        private readonly Dictionary<byte, List<RazerAnalogModTapAssignment>> _tables = [];
        private readonly byte[] _ids = [1, 2, 3, 4, 5, 6];
        private readonly byte _activeSlot;
        private bool _failedSlot1Readback;

        internal List<byte> Writes { get; } = [];
        internal bool FailSlot1ReadbackOnce { get; init; }

        internal ModTapQaTransport(byte activeSlot)
        {
            _activeSlot = activeSlot;
            foreach (var slot in _ids)
                _tables[slot] = RazerKeyboardModTap.GetDefaultAssignments(0x02B0, null, false).ToList();
        }

        internal void SetEnabled(byte slot, bool enabled) =>
            _tables[slot] = RazerKeyboardModTap.GetDefaultAssignments(0x02B0, null, enabled).ToList();

        internal bool IsEnabled(byte slot) => RazerKeyboardModTap.IsEnabled(
            new RazerAnalogKeyModTapTable(slot, _tables[slot]));

        public Task<byte[]> QueryAsync(string devicePath, byte transactionId, byte dataSize,
            byte commandClass, byte commandId, ReadOnlyMemory<byte> arguments, TimeSpan deviceWait,
            CancellationToken cancellationToken, bool allowRemainingPacketsMismatch = false) =>
            throw new NotSupportedException();

        public Task<byte[]> QueryPreparedAsync(string devicePath, ReadOnlyMemory<byte> prepared,
            TimeSpan deviceWait, CancellationToken cancellationToken,
            bool allowRemainingPacketsMismatch = false)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var request = prepared.ToArray();
            var offset = RazerFeatureReport.ArgumentsOffset;
            switch ((request[7], request[8]))
            {
                case (0x00, 0x84):
                    return Task.FromResult(Status(request, 0x05));
                case (0x00, 0x04):
                    return Task.FromResult(Echo(request, request[offset..(offset + request[6])]));
                case (0x02, 0x9B):
                {
                    var slot = request[offset];
                    var args = new byte[request[6]];
                    args[0] = slot;
                    for (var index = 0; index < (args.Length - 1) / 4; index++)
                    {
                        var key = request[offset + 1 + (index * 4)];
                        var entry = _tables[slot].FirstOrDefault(item => item.KeyId == key);
                        var fail = FailSlot1ReadbackOnce && slot == 1 && Writes.Count > 0 && !_failedSlot1Readback;
                        _failedSlot1Readback |= fail;
                        args[1 + (index * 4)] = key;
                        args[2 + (index * 4)] = !fail && entry.Enabled ? (byte)1 : (byte)0;
                        args[3 + (index * 4)] = fail ? (byte)0 : entry.KeyCode;
                        args[4 + (index * 4)] = fail ? (byte)0 : entry.HoldTime;
                    }
                    return Task.FromResult(Echo(request, args));
                }
                case (0x02, 0x1B):
                {
                    var args = request[offset..(offset + request[6])];
                    var slot = args[0];
                    Writes.Add(slot);
                    var entries = new List<RazerAnalogModTapAssignment>();
                    for (var index = 1; index < args.Length; index += 4)
                        entries.Add(new RazerAnalogModTapAssignment(
                            args[index], args[index + 1] != 0, args[index + 2], args[index + 3]));
                    _tables[slot] = entries;
                    return Task.FromResult(Echo(request, args.ToArray()));
                }
                case (0x03, 0x86):
                case (0x00, 0x86):
                    return Task.FromResult(Echo(request, 0, 0, 0));
                case (0x05, 0x81):
                    return Task.FromResult(Echo(request, [(byte)_ids.Length, .. _ids]));
                case (0x05, 0x84):
                    return Task.FromResult(Echo(request, _activeSlot));
                case (0x05, 0x88):
                {
                    var slot = request[offset];
                    var position = (request[offset + 1] << 8) | request[offset + 2];
                    var chunk = request[6] - 5;
                    var args = new byte[request[6]];
                    args[0] = slot;
                    args[1] = request[offset + 1];
                    args[2] = request[offset + 2];
                    args[4] = RazerOnboardProfileProtocol.ProfileNameStructureLength;
                    if (slot == 1) new Guid($"00000000-0000-0000-0000-{_activeSlot:D12}")
                        .TryWriteBytes(args.AsSpan(5 + position, Math.Min(chunk, 16)));
                    return Task.FromResult(Echo(request, args));
                }
                default:
                    throw new InvalidOperationException(
                        $"Unexpected QA request {request[7]:X2}:{request[8]:X2}.");
            }
        }

        private static byte[] Echo(byte[] request, params byte[] arguments)
        {
            var response = Status(request, 0x02);
            response[6] = (byte)arguments.Length;
            arguments.CopyTo(response, RazerFeatureReport.ArgumentsOffset);
            response[89] = RazerFeatureReport.CalculateCrc(response);
            return response;
        }

        private static byte[] Status(byte[] request, byte status)
        {
            var response = new byte[RazerFeatureReport.Length];
            response[1] = status;
            response[2] = request[2];
            response[3] = request[3];
            response[4] = request[4];
            response[6] = request[6];
            response[7] = request[7];
            response[8] = request[8];
            response[89] = RazerFeatureReport.CalculateCrc(response);
            return response;
        }
    }
}
