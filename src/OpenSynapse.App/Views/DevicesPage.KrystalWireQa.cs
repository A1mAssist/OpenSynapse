#if DEBUG
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Krystal = OpenSynapse.Windows.Protocols.RazerKrystalT2LightingProtocol;
using Effect = OpenSynapse.Windows.Protocols.RazerHidLightingEffect;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyKrystalWireData()
    {
        Check(Krystal.Products.Keys.Order().SequenceEqual<ushort>([0x0533, 0x0537, 0x0549, 0x056D, 0x0582]) &&
            Krystal.Effects.SetEquals([Effect.Off, Effect.Static, Effect.BreathingSingle, Effect.Spectrum, Effect.Custom]) &&
            Krystal.MatchesEndpoint("qa&mi_03", 62) && !Krystal.MatchesEndpoint("qa&mi_02", 62) &&
            !Krystal.MatchesEndpoint("qa&mi_03", 37), "Krystal T2/T3 product, effect and endpoint gates");
        var rgb = new RazerHidColor(10, 20, 30);
        Wire(Krystal.CreateConnect(), "0420020030");
        Wire(Krystal.CreateForceChroma(true), "40040001");
        Wire(Krystal.CreateForceChroma(false), "40040000");
        Wire(Krystal.CreateEffect(Effect.Off, rgb), "4001010F0000");
        Wire(Krystal.CreateEffect(Effect.Static, rgb), "4001010F01010A141E");
        Wire(Krystal.CreateEffect(Effect.BreathingSingle, rgb), "4001010F02010A141E");
        Wire(Krystal.CreateEffect(Effect.Spectrum, rgb), "4001010F0300");
        Wire(Krystal.CreateEffect(Effect.Custom), "4001000F0800");
        Wire(Krystal.CreateEffect(Effect.Custom, rgb), "4001000F08010A141E");
        Wire(Krystal.CreateFrame(rgb), "4003000A141E");
        try { Krystal.CreateEffect(Effect.BreathingDual, rgb); Check(false, "Unexpected Krystal dual effect"); }
        catch (NotSupportedException) { }

        if (OpenSynapse.Core.Storage.LightingHardwareControlPolicy.IsDisabled) return;
        var sent = new List<byte[]>();
        var service = new RazerHidSpecialLightingService((_, report, _) =>
        {
            sent.Add(report.ToArray());
            return Task.CompletedTask;
        });
        var connection = new RazerHidSpecialLightingConnection(0x0533, "QA", RazerHidSpecialLightingKind.KrystalT2,
            "QA", "qa&mi_03", null, null, Krystal.Effects, true, true, null, outputReportLength: 62);
        service.SetKrystalFrameAsync(connection, rgb).GetAwaiter().GetResult();
        service.SetKrystalFrameAsync(connection, rgb).GetAwaiter().GetResult();
        service.ResetSessionAsync(connection.DevicePath).GetAwaiter().GetResult();
        service.SetKrystalFrameAsync(connection, rgb).GetAwaiter().GetResult();
        Check(sent.Count == 9 && sent[0].SequenceEqual(Krystal.Pad(Krystal.CreateConnect())) &&
            sent[4].SequenceEqual(Krystal.Pad(Krystal.CreateFrame(rgb))) &&
            Enumerable.Range(0, 4).All(i => sent[i].SequenceEqual(sent[i + 5])), "Krystal re-arms after reconnect");

        static void Wire(byte[] command, string hex)
        {
            var padded = new byte[62];
            Convert.FromHexString(hex).CopyTo(padded, 0);
            Check(command.Length == 37 && Krystal.Pad(command).SequenceEqual(padded), $"Krystal {hex}");
        }
    }
}
#endif
