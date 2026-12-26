#if DEBUG
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.Views;

internal sealed class DpiStagesQaFixture(ushort pid)
{
    internal readonly DpiStagesQaTransport Transport = new();
    private readonly ProfileStore _store = new(AppDataPaths.Combine($"dpi-qa-{Guid.NewGuid():N}.json"));
    internal ProfileDocument Document = ProfileDocument.CreateDefault();
    internal RazerHidDeviceViewModel Vm = null!;
    internal bool FailSave;
    internal bool FailRollback;
    internal bool FailLiveRollback;
    internal ViperDpiStagesProfile Saved => Document.Profiles[Document.ActiveProfileName].Devices.Values.Single().Viper.DpiStages!;

    internal async Task OpenAsync(IReadOnlySet<RazerHidBackendCapability>? capabilities = null)
    {
        if (Vm is not null) await Vm.DisposeAsync();
        var service = new RazerHidDeviceService(RazerHidDeviceCatalog.BuiltIn, Transport);
        var connection = new RazerHidDeviceConnection(RazerHidDeviceCatalog.BuiltIn.Find(0x1532, pid)!,
            "qa-only", "dpi-qa", RazerHidEndpointState.Resolved,
            capabilities ?? new HashSet<RazerHidBackendCapability> { RazerHidBackendCapability.DpiRead, RazerHidBackendCapability.DpiWrite,
                RazerHidBackendCapability.DpiStagesRead, RazerHidBackendCapability.DpiStagesWrite },
            new Dictionary<RazerHidLedZone, RazerHidLightingZoneCapabilities>(), null);
        Vm = new RazerHidDeviceViewModel(service, connection,
            getActiveProfile: () => Document.Profiles[Document.ActiveProfileName], getProfileDocument: () => Document,
            saveProfileAsync: async token =>
            {
                if (FailSave)
                {
                    if (FailRollback) Transport.FailNext = "stage-write";
                    if (FailLiveRollback) Transport.FailNext = "live-write";
                    return false;
                }
                await _store.SaveAsync(Document, token);
                return true;
            });
        await Vm.LoadBasicStateAsync();
        await Vm.LoadDpiStagesAsync();
        if (capabilities is null && !Vm.CanToggleDpiStages) throw new InvalidOperationException("DPI toggle unavailable: " + Vm.ErrorText);
    }

    internal async Task ReloadAsync()
    {
        Document = await _store.LoadAsync();
        await OpenAsync();
    }
}

internal sealed class DpiStagesQaTransport : IRazerFeatureTransport
{
    internal RazerHidDpiStages Stages = new(1, [new(1, 400, 400, 71)]);
    internal int X = 400, Y = 400, Writes, LiveReads, StageReads;
    internal string? FailNext;
    public Task<byte[]> QueryAsync(string devicePath, byte transactionId, byte dataSize, byte commandClass,
        byte commandId, ReadOnlyMemory<byte> arguments, TimeSpan deviceWait, CancellationToken cancellationToken,
        bool allowRemainingPacketsMismatch = false) => throw new InvalidOperationException("QA cannot access hardware.");

    public Task<byte[]> QueryPreparedAsync(string devicePath, ReadOnlyMemory<byte> request, TimeSpan deviceWait,
        CancellationToken cancellationToken, bool allowRemainingPacketsMismatch = false)
    {
        var response = request.ToArray();
        var args = response.AsSpan(RazerFeatureReport.ArgumentsOffset);
        if (response[7] == 0 && response[8] == 0x82) "QA-MOUSE-A"u8.CopyTo(args);
        else if (response[7] == 0x05 && response[8] == 0x84) args[0] = 1;
        else if (response[7] == 0x04)
        {
            switch (response[8])
            {
                case 0x06:
                    Writes++;
                    if (Consume("stage-write")) throw new RazerDeviceTimeoutException("QA stage timeout", retryableBusy: false);
                    if (!Consume("stage-readback"))
                    {
                        var rows = new RazerHidDpiStage[args[2]];
                        for (var i = 0; i < rows.Length; i++)
                        {
                            var offset = 3 + i * 7;
                            if (args[offset] != i) throw new InvalidOperationException("expected zero-based wire indices");
                            rows[i] = new((byte)(i + 1), (args[offset + 1] << 8) | args[offset + 2],
                                (args[offset + 3] << 8) | args[offset + 4], (args[offset + 5] << 8) | args[offset + 6]);
                        }
                        Stages = new(args[1], rows);
                    }
                    break;
                case 0x86:
                    StageReads++;
                    args[1] = Stages.ActiveStage;
                    args[2] = (byte)Stages.Stages.Count;
                    for (var i = 0; i < Stages.Stages.Count; i++)
                    {
                        var stage = Stages.Stages[i];
                        var offset = 3 + i * 7;
                        args[offset] = stage.Number;
                        Put(args, offset + 1, stage.X); Put(args, offset + 3, stage.Y); Put(args, offset + 5, stage.Z);
                    }
                    break;
                case 0x05:
                    Writes++;
                    if (Consume("live-write-unsupported")) throw new NotSupportedException("QA DPI write unavailable");
                    if (Consume("live-write")) throw new RazerDeviceTimeoutException("QA live DPI timeout", retryableBusy: false);
                    X = (args[1] << 8) | args[2]; Y = (args[3] << 8) | args[4];
                    if (Consume("live-readback")) X += 50;
                    break;
                case 0x85:
                    LiveReads++;
                    Put(args, 1, X); Put(args, 3, Y);
                    break;
                default: throw new InvalidOperationException($"Unexpected QA DPI command {response[8]:X2}");
            }
        }
        else throw new InvalidOperationException($"Unexpected QA command {response[7]:X2}:{response[8]:X2}");
        response[1] = 0x02;
        response[89] = RazerFeatureReport.CalculateCrc(response);
        return Task.FromResult(response);
    }

    private bool Consume(string failure)
    {
        if (FailNext != failure) return false;
        FailNext = null;
        return true;
    }

    private static void Put(Span<byte> data, int offset, int value)
    {
        data[offset] = (byte)(value >> 8); data[offset + 1] = (byte)value;
    }
}
#endif
