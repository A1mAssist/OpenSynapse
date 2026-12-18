#if DEBUG
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerGamepadViewModel
{
    private MappingPreviewTransport? _mappingPreviewTransport;
    internal int MappingPreviewIoCount => _mappingPreviewTransport?.Attempts ?? 0;

    // The fake transport rejects every request, including explicit Refresh/Apply.
    internal static RazerGamepadViewModel CreateMappingPreview(
        ushort productId = 0x0A4C,
        IReadOnlyList<RazerGamepadButtonAssignment>? assignments = null)
    {
        var transport = new MappingPreviewTransport();
        var connection = new RazerGamepadConnection("qa-gamepad-no-device", productId, "Gamepad mapping QA", 91);
        var service = new RazerGamepadService(transport, connection.DevicePath, TimeSpan.Zero,
            productId: connection.ProductId);
        var model = new RazerGamepadViewModel(
            connection, service)
        {
            _mappingPreviewTransport = transport,
        };
        if (assignments is null)
        {
            var ids = model.MappingViews.SelectMany(view => view.Inputs).Select(input => input.ButtonId)
                .Concat(new byte[] { 16, 17, 32, 33, 52, 53, 55, 56, 58, 250 }).Distinct().ToArray();
            var function = RazerGamepadFunctionEncoder.Controller(RazerGamepadControllerButton.AOrCross);
            assignments = ids.Select(id => new RazerGamepadButtonAssignment(
                id, RazerGamepadButtonMode.Normal, function.Function, function.Size, function.Data.ToArray())).ToArray();
        }
        model.ApplyButtonAssignments(assignments);
        model.IsMappingListExpanded = model.MappingHotspots.Count == 0;
        return model;
    }

    internal static void VerifyMappingSelectionPreview()
    {
        var model = CreateMappingPreview();
        if (model.IsMappingEditorOpen || model.MappingHotspots.Count != 6 ||
            model.MappingHotspots.Any(spot => !byte.TryParse(spot.Id, out var id) || id is < 16 or > 21))
            throw new InvalidOperationException("Controller did not start on the original M-key view with a closed editor.");
        var initialAssignments = model.ButtonAssignments.Select(item => item.Assignment).ToArray();
        model.ApplyButtonAssignments(initialAssignments);
        if (model.IsMappingEditorOpen)
            throw new InvalidOperationException("Refreshing a closed mapping editor opened it.");
        // Two-way SelectedItem updates cover UIA SelectionItem and keyboard navigation without ItemClick.
        model.SelectedMappingButton = model.ButtonAssignments.Single(item => item.ButtonId == 32);
        if (!model.IsMappingEditorOpen)
            throw new InvalidOperationException("List selection did not open the mapping editor.");
        model.IsMappingEditorOpen = false;
        model.SelectedMappingButton = model.ButtonAssignments.Single(item => item.ButtonId == 18);
        if (!model.IsMappingEditorOpen)
            throw new InvalidOperationException("Keyboard selection did not reopen the mapping editor.");
        model.SelectMappingInput("18");
        var row = model.SelectedMappingButton ?? throw new InvalidOperationException("M3 was not selected.");
        if (!model.IsMappingEditorOpen) throw new InvalidOperationException("Selecting a key did not open its editor.");
        row.SelectedAssignmentIndex = 5;
        model.SelectMappingInput("32");
        model.SelectMappingInput("18");
        model.IsMappingEditorOpen = false;
        model.SelectMappingInput("18");
        if (!ReferenceEquals(row, model.SelectedMappingButton) || row.SelectedAssignmentIndex != 5 || !model.IsMappingEditorOpen)
            throw new InvalidOperationException("Selection or closing and reopening the editor lost a draft.");

        var refreshed = model.ButtonAssignments.Select(item => item.Assignment).ToArray();
        model.ApplyButtonAssignments(refreshed);
        if (!ReferenceEquals(row, model.SelectedMappingButton) || row.SelectedAssignmentIndex != 5 || !model.IsMappingEditorOpen)
            throw new InvalidOperationException("Readback replaced a draft row.");
        model.IsMappingEditorOpen = false;
        model.ApplyButtonAssignments(refreshed);
        if (model.IsMappingEditorOpen || !ReferenceEquals(row, model.SelectedMappingButton) || row.SelectedAssignmentIndex != 5)
            throw new InvalidOperationException("Readback reopened a closed editor or lost its selected draft.");
        model.SelectMappingInput("250");
        if (model.SelectedMappingButton?.ButtonId != 250 ||
            model.MappingHotspots.Any(spot => spot.Id == "250") || model.MappingPreviewIoCount != 0)
            throw new InvalidOperationException("List-only input or IO isolation failed.");

        model.ApplyButtonAssignments(refreshed.Where(item => item.ButtonId is 32 or 250).ToArray());
        model.MappingViewIndex = 0;
        if (model.MappingHotspots.Count != 0 || model.ButtonAssignments.Count != 2)
            throw new InvalidOperationException("Diagram invented inputs or removed list-only inputs from readback.");
        model.ApplyButtonAssignments([]);
        if (model.IsMappingEditorOpen || model.SelectedMappingButton is not null)
            throw new InvalidOperationException("An empty readback left a mapping editor open.");
        foreach (var productId in new ushort[] { 0x0A74, 0x1030, 0x1013, 0x0A45 })
        {
            var preview = CreateMappingPreview(productId);
            preview.SelectMappingInput("52");
            preview.MappingViewIndex = 99;
            if (preview.SelectedMappingButton?.ButtonId != 52 || preview.MappingPreviewIoCount != 0 ||
                (productId is 0x0A45 or 0x1013 && preview.MappingHotspots.Count != 0))
                throw new InvalidOperationException("Variant selection or list fallback failed.");
        }
        var v4 = CreateMappingPreview(0x0A74);
        var share = v4.MappingHotspots.Single(spot => spot.Id == "61");
        if (share.LabelOnLeft != true || share.LabelOrder != 1)
            throw new InvalidOperationException("Wolverine V4 lost its original Share mapping label.");
        if (MappingAssignmentText("Keyboard [00 FF]", "Keyboard [00 FF]").Contains('['))
            throw new InvalidOperationException("Mapping labels exposed raw protocol bytes.");
    }

    private sealed class MappingPreviewTransport : IRazerFeatureTransport
    {
        public int Attempts { get; private set; }

        private Task<byte[]> Reject()
        {
            Attempts++;
            return Task.FromException<byte[]>(new InvalidOperationException(
                "Isolated mapping preview blocks device IO."));
        }

        public Task<byte[]> QueryAsync(
            string devicePath, byte transactionId, byte dataSize, byte commandClass, byte commandId,
            ReadOnlyMemory<byte> arguments, TimeSpan deviceWait, CancellationToken cancellationToken,
            bool allowRemainingPacketsMismatch = false) => Reject();

        public Task<byte[]> QueryPreparedAsync(
            string devicePath, ReadOnlyMemory<byte> request, TimeSpan deviceWait,
            CancellationToken cancellationToken, bool allowRemainingPacketsMismatch = false) => Reject();
    }
}
#endif
