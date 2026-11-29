using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerApBleHeadsetViewModel
{
    private Task ApplyAncAndSaveAsync(CancellationToken token)
    {
        var index = AncModeIndex;
        var level = index == 0 ? (byte)0 : (byte)Math.Round(AncLevel);
        var mode = index == 0 ? (byte)0 : index == 1 ? level == 0 ? (byte)0x50 : (byte)0 : (byte)1;
        return WriteAsync(async service =>
        {
            if (!_hasAnc) throw new NotSupportedException("ANC has no valid device readback.");
            var document = _getProfile?.Invoke();
            var profileName = document?.ActiveProfileName;
            var previous = await service.SetAncVerifiedAsync(mode, level, token);
            try { await PersistAsync(document, profileName, settings => { settings.AncModeIndex = index; settings.AncLevel = level; }, token); }
            catch (Exception failure)
            {
                try { await service.SetAncVerifiedAsync(previous.Mode, previous.Level, CancellationToken.None); }
                catch (Exception rollback) { throw new IOException("Profile save failed; ANC recovery also failed.", new AggregateException(failure, rollback)); }
                throw;
            }
        }, token);
    }

    private Task ApplyChromaAndSaveAsync(CancellationToken token)
    {
        var effect = ChromaEffects[SelectedChromaEffectIndex].Value;
        var color = ChromaPrimaryColor;
        return WriteAsync(async service =>
        {
            var document = _getProfile?.Invoke();
            var profileName = document?.ActiveProfileName;
            var current = await service.ReadChromaPayloadAsync(token);
            var requested = RazerApBleProtocol.CreateChromaEffectPayload(0, effect, current[1] is 1 or 2 ? current[1] : (byte)1,
                current[2] is >= 1 and <= 5 ? current[2] : (byte)3,
                effect is RazerApBleChromaEffect.Static or RazerApBleChromaEffect.Breathing ? [color.R, color.G, color.B] : [])[2..];
            var previous = await service.SetChromaPayloadAsync(requested, token);
            try
            {
                await PersistAsync(document, profileName, settings =>
                {
                    settings.ChromaEffect = effect.ToString();
                    settings.ChromaParameters ??= new(StringComparer.OrdinalIgnoreCase);
                    settings.ChromaParameters["apble-payload"] = Convert.ToHexString(requested);
                }, token);
            }
            catch (Exception failure)
            {
                try { await service.SetChromaPayloadAsync(previous, CancellationToken.None); }
                catch (Exception rollback) { throw new IOException("Profile save failed; Chroma recovery also failed.", new AggregateException(failure, rollback)); }
                throw;
            }
        }, token);
    }

    private static async Task ReplayChromaAsync(RazerApBleHeadsetService service, HeadsetProfileSettings settings,
        CancellationToken token, List<string> errors)
    {
        if (settings.ChromaParameters?.TryGetValue("apble-payload", out var value) != true) return;
        try { await service.SetChromaPayloadAsync(Convert.FromHexString(value!), token); }
        catch (Exception exception) when (exception is not OperationCanceledException) { errors.Add(exception.Message); }
    }
}
