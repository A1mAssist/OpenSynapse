#if DEBUG
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.ViewModels;
using OpenSynapse.App.Views;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App;

public partial class App
{
    private bool LaunchMappingRestoreDefaultsQa(ushort productId)
    {
        var canonical = RazerProductAliases.Canonical(productId);
        var keypad = RazerKeypadInputCatalog.UsesHostMapping(productId);
        var keyboard = keypad || canonical is 0x0226 or 0x02CF or 0x02CC or 0x02EB;
        IReadOnlyList<byte> ids = keypad ? RazerKeypadInputCatalog.GetButtonIds(productId) : canonical switch
        {
            0x00B8 => [1, 2, 3, 4, 5, 9, 10, 0x60],
            0x00A7 => RazerNagaSideButtons.TryGetMappingButtonIds(canonical, out var nagaIds) ? nagaIds : [],
            0x0226 => [4, 5, 66, 200, 201, 202, 205],
            0x02CF => [31, 44, 120, 200, 0xE9, 0xEA],
            0x02CC => [31, 44, 120, 200],
            0x02EB => RazerKeypadKeyCatalog.TartarusV2ProMappingIds,
            _ => throw new InvalidOperationException("Unsupported restore QA product."),
        };
        var transport = new MappingReviewQaTransport(ids, !RazerProductAliases.IsBleAlias(productId));
        var failSave = false;
        IRazerMappingActionCatalog catalog = keypad ? new RazerTartarusProMappingActionCatalog(productId)
            : canonical == 0x00B8 ? RazerViperMappingActionCatalog.Instance
            : canonical == 0x00A7 ? new RazerNagaMappingActionCatalog(productId)
            : new RazerKeyboardMappingActionCatalog(productId);
        Task Save(CancellationToken _) => failSave
            ? Task.FromException(new IOException("Simulated profile save failure.")) : Task.CompletedTask;
        var mapping = new RazerHidMappingViewModel(transport, canWrite: true, productId: productId,
            deviceKind: keyboard ? RazerMappingDeviceKind.Keyboard : RazerMappingDeviceKind.Mouse,
            actionCatalog: catalog, mappingProfileSaver: canonical == 0x00B8 ? null : (_, token) => Save(token),
            afterApplyAsync: canonical == 0x00B8 ? Save : null);
        var status = new TextBlock { Text = "READY", FontSize = 16 };
        AutomationProperties.SetAutomationId(status, "QaMappingResult");
        var verify = new Button { Content = "Verify restore defaults" };
        AutomationProperties.SetAutomationId(verify, "QaMappingRestoreDefaults");
        var root = new StackPanel { Padding = new Thickness(24), Spacing = 12,
            Background = (Brush)Resources["CanvasBrush"] };
        root.Children.Add(verify);
        root.Children.Add(status);
        root.Children.Add(new RazerMappingView { DataContext = mapping });
        verify.Click += async (_, _) =>
        {
            verify.IsEnabled = false;
            try
            {
                await VerifyMappingRestoreDefaultsAsync(mapping, transport, productId, keyboard,
                    async layer =>
                    {
                        mapping.LayerIndex = layer;
                        await mapping.ReadAsync();
                        for (var attempt = 0; mapping.IsBusy && attempt < 100; attempt++) await Task.Delay(50);
                        if (!mapping.IsLoaded || mapping.IsBusy || mapping.HasError)
                            throw new InvalidOperationException("Mapping did not load: " + mapping.ErrorText);
                    }, value => failSave = value);
                status.Text = "PASS native defaults; current layer; save rollback; unreadable input blocks writes";
            }
            catch (Exception exception) { status.Text = "FAIL " + exception.Message; }
            finally { verify.IsEnabled = true; }
        };
        _mappingReviewQaWindow = new Window { Title = $"Mapping restore QA {productId:X4}",
            Content = new ScrollViewer { Content = root } };
        _mappingReviewQaWindow.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(1320, 1020));
        _mappingReviewQaWindow.Activate();
        return true;
    }

    private static async Task VerifyMappingRestoreDefaultsAsync(
        RazerHidMappingViewModel mapping, MappingReviewQaTransport transport,
        ushort productId, bool keyboard, Func<int, Task> readLayer, Action<bool> failSave)
    {
        await readLayer(0);
        var ids = mapping.Rows.Select(row => row.ButtonId).ToArray();
        var otherLayer = new Dictionary<byte, RazerMappingAssignment>();
        foreach (var id in ids)
        {
            otherLayer[id] = await transport.GetAssignmentAsync(id, 1);
            await transport.SetAssignmentAsync(id, 0, RazerHidMappingFunctions.Off, []);
        }
        await readLayer(0);
        await mapping.RestoreDefaultsAsync();
        Require(!mapping.HasError, mapping.ErrorText);
        foreach (var id in ids)
        {
            var expected = RazerMappingDefaults.Get(productId, keyboard, id, 0)
                ?? throw new InvalidOperationException($"No native default for {id}.");
            Require(Same(await transport.GetAssignmentAsync(id, 0),
                new(expected.FunctionId, expected.Data)), $"Default mismatch for {id}.");
            Require(Same(await transport.GetAssignmentAsync(id, 1), otherLayer[id]),
                $"Restore changed the other layer for {id}.");
            await transport.SetAssignmentAsync(id, 0, RazerHidMappingFunctions.Off, []);
        }
        await readLayer(0);
        failSave(true);
        try { await mapping.RestoreDefaultsAsync(); }
        finally { failSave(false); }
        Require(mapping.HasError, "Save failure was hidden.");
        foreach (var id in ids)
            Require(Same(await transport.GetAssignmentAsync(id, 0), new(0, [])),
                $"Save rollback failed for {id}.");

        transport.Unreadable = ids[0];
        await mapping.ReadAsync();
        var writes = transport.Writes;
        await mapping.RestoreDefaultsAsync();
        Require(mapping.HasError && transport.Writes == writes, "Unreadable input allowed a write.");
        transport.Unreadable = null;
        await readLayer(0);
        await mapping.RestoreDefaultsAsync();
        Require(!mapping.HasError, mapping.ErrorText);

        static bool Same(RazerMappingAssignment actual, RazerMappingAssignment expected) =>
            actual.FunctionId == expected.FunctionId && actual.Data.SequenceEqual(expected.Data);
        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
#endif
