using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;
using global::Windows.Globalization.NumberFormatting;

namespace OpenSynapse.App.Views;

public sealed partial class MappingActuationEditor : UserControl
{
    public MappingActuationEditor()
    {
        InitializeComponent();

        // XAML can round fractional limits through float before NumberBox clamps its double value.
        const double step = 0.1;
        var millimeters = new DecimalFormatter
        {
            IntegerDigits = 1,
            FractionDigits = 1,
            NumberRounder = new IncrementNumberRounder
            {
                Increment = step,
                RoundingAlgorithm = RoundingAlgorithm.RoundHalfAwayFromZero
            }
        };
        foreach (var box in new[] { PrimaryPointBox, RapidDownBox, RapidUpBox, SecondPointBox })
        {
            box.NumberFormatter = millimeters;
            box.SmallChange = step;
        }
        PrimaryPointSlider.StepFrequency = step;
        RapidDownBox.Minimum = RapidUpBox.Minimum = step;
        RapidDownBox.Maximum = RapidUpBox.Maximum = 2.1;
        SecondPointBox.Maximum = 3.6;
    }

    private async void ApplyActuationClick(object sender, RoutedEventArgs e) =>
        await ApplyAsync(sender, allKeys: false);

    private async void ApplyAllActuationsClick(object sender, RoutedEventArgs e) =>
        await ApplyAsync(sender, allKeys: true);

    private async Task ApplyAsync(object sender, bool allKeys)
    {
        if (DataContext is RazerHidMappingViewModel mapping &&
            sender is Button { DataContext: RazerHidMappingRowViewModel row } &&
            ReferenceEquals(row, mapping.SelectedRow))
            await mapping.ApplyActuationAsync(allKeys);
    }
}
