using OpenSynapse.App.ViewModels;
using OpenSynapse.Windows.Lighting;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App;

public sealed partial class MainWindow
{
    private void AddCoolingPadStudioDevice(List<StudioDeviceOption> options)
    {
        if (_viewModel.CoolingPad is not { HasStudioLighting: true } pad) return;
        options.Add(new StudioDeviceOption(
            pad.Name,
            null,
            RazerCoolingPadViewModel.StudioInstanceId,
            RazerCoolingPadProtocol.ProductId,
            1,
            1,
            IsSingleZone: true,
            Category: "coolingpad"));
    }

    private StudioCoolingPadOutputRouter CreateStudioCoolingPadRouter(StudioInputSampler sampler) =>
        _viewModel.CoolingPad.CreateStudioRouter((rows, columns) => sampler.Sample(rows, columns));
}
