using OpenSynapse.App.ViewModels;
using OpenSynapse.Windows.Lighting;

namespace OpenSynapse.App;

public sealed partial class MainWindow
{
    private void AddCoolingPadStudioDevice(List<StudioDeviceOption> options)
    {
        if (_viewModel.CoolingPad is not { HasStudioLighting: true } pad) return;
        options.Add(pad.CreateStudioOption());
    }

    private StudioCoolingPadOutputRouter CreateStudioCoolingPadRouter(StudioInputSampler sampler) =>
        _viewModel.CoolingPad.CreateStudioRouter((rows, columns) => sampler.Sample(rows, columns));
}
