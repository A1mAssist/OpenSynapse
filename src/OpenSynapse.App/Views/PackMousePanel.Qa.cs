#if DEBUG
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.DevicePacks;

namespace OpenSynapse.App.Views;

public sealed partial class PackMousePanel
{
    internal async Task VerifySixStageAsync()
    {
        await ReadyAsync();
        var mouse = Mouse!;
        var radios = DevicesPage.DpiQaDescendants(Stages).OfType<RadioButton>().ToArray();
        var axes = DevicesPage.DpiQaDescendants(Stages).OfType<NumberBox>().ToArray();
        if (Battery.Text != "73%" || Polling.Input.SelectedItem as string != "500 Hz" ||
            radios.Length != 6 || radios[2].IsChecked != true || axes.Length != 12 ||
            axes.Where((box, index) => box.IsEnabled != (index % 2 == 0) || box.SmallChange != 50 ||
                box.Minimum != 100 || box.Maximum != 26000).Any() ||
            !CurrentDpi.Text.Contains("1250 × 1250") || axes.Any(box => string.IsNullOrEmpty(AutomationProperties.GetName(box))) ||
            radios.Any(radio => string.IsNullOrEmpty(AutomationProperties.GetName(radio)) || !radio.IsEnabled))
            throw new InvalidOperationException($"Pack panel: {Battery.Text}, {Polling.Input.SelectedItem}, {CurrentDpi.Text}, {radios.Length} stages, {axes.Length} inputs.");
        foreach (var number in new[] { 4, 6 })
        {
            var radio = radios[number - 1];
            if (!radio.Focus(FocusState.Keyboard)) throw new InvalidOperationException("Pack stage cannot receive keyboard focus");
            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(radio);
            ((ISelectionItemProvider)peer.GetPattern(PatternInterface.SelectionItem)).Select();
            await ReadyAsync();
            if (mouse.IsEditing || mouse.Editor.State.Stages?.ActiveStage != number || radio.IsChecked != true ||
                radios.Count(button => button.IsChecked == true) != 1 || !CurrentDpi.Text.Contains(number == 4 ? "1250 × 1250" : "6400 × 6400"))
                throw new InvalidOperationException($"Pack panel: stage {number} did not commit. {CurrentDpi.Text}, {mouse.StatusText}");
        }
        if (!axes[0].Focus(FocusState.Keyboard)) throw new InvalidOperationException("Pack input cannot receive keyboard focus");
        await ReadyAsync();
        if (!mouse.IsEditing || CanRefresh || !Polling.Input.Focus(FocusState.Keyboard))
            throw new InvalidOperationException("Pack panel: refresh during keyboard edit or unreachable polling control");
        await ReadyAsync();
        if (mouse.IsEditing || mouse.CanAddDpiStage) throw new InvalidOperationException("Pack panel: invalid focus or stage limit");
        var first = mouse.DpiStages[0];
        first.X = 415;
        if (first.Y != first.X || mouse.PrepareTable() is not null || mouse.StatusText.Length == 0)
            throw new InvalidOperationException("Pack panel: linked axis or step not enforced");
        mouse.DiscardDraft();
        if (mouse.IsEditing || mouse.DpiStages[0].X != 400) throw new InvalidOperationException("Pack panel: stale draft");
    }

    internal async Task VerifySelectionOnlyAsync()
    {
        await ReadyAsync();
        var radios = DevicesPage.DpiQaDescendants(Stages).OfType<RadioButton>().ToArray();
        if (Mouse is not { CanWriteDpiStages: false, CanAddDpiStage: false, CanToggleDpiStages: false } ||
            radios.Length != 4 || radios[1].IsChecked != true || !radios[2].Focus(FocusState.Keyboard) ||
            DevicesPage.DpiQaDescendants(Stages).OfType<Control>().Any(control =>
                control.Visibility == Visibility.Visible && (control is ToggleSwitch or NumberBox ||
                    AutomationProperties.GetAutomationId(control) == "HidDpiStageAdd")))
            throw new InvalidOperationException("Fixed-stage UI exposed a table edit or blocked selection");
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(radios[2]);
        ((ISelectionItemProvider)peer.GetPattern(PatternInterface.SelectionItem)).Select();
        await ReadyAsync();
        if (Mouse.IsEditing || Mouse.Editor.State.Stages?.ActiveStage != 3 || radios[2].IsChecked != true ||
            !CurrentDpi.Text.Contains("800 × 800")) throw new InvalidOperationException("Same-value selection not confirmed");
    }

    internal async Task VerifyToggleAsync(bool enabled)
    {
        await ReadyAsync();
        var toggle = DevicesPage.DpiQaDescendants(Stages).OfType<ToggleSwitch>().Single();
        if (toggle.IsOn == enabled || !toggle.IsEnabled) throw new InvalidOperationException("Pack panel: unexpected stage mode");
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(toggle);
        ((IToggleProvider)peer.GetPattern(PatternInterface.Toggle)).Toggle();
        await ReadyAsync();
        var expected = enabled ? 6 : 1;
        int[] values = enabled ? [400, 800, 1250, 1250, 3200, 6400] : [6400];
        if (toggle.IsOn != enabled || Mouse?.Editor.State.Stages?.ActiveStage != expected || Mouse.IsEditing ||
            !Mouse.DpiStages.Select(row => (row.X, row.Y)).SequenceEqual(values.Select(value => (value, value))))
            throw new InvalidOperationException($"Pack panel: toggle {enabled} failed. {CurrentDpi.Text}, {Mouse?.StatusText}");
    }

    internal async Task VerifyRetrySaveAsync()
    {
        await ReadyAsync();
        var button = DevicesPage.DpiQaDescendants(this).OfType<Button>().Single(control =>
            AutomationProperties.GetAutomationId(control) == "PackMouseRetrySave");
        if (button.Visibility != Visibility.Visible || Polling.Input.IsEnabled || !button.Focus(FocusState.Keyboard))
            throw new InvalidOperationException("Missing save recovery or write barrier");
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement(button);
        ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
        await ReadyAsync();
        if (button.Visibility != Visibility.Collapsed || !Polling.Input.IsEnabled) throw new InvalidOperationException("Save retry did not recover");
        await VerifyAxisDraftAsync();
    }

    private async Task VerifyAxisDraftAsync()
    {
        var pack = DevicePackArchive.Read(DevicePackImportQa.Sample("xy"));
        var wire = new DualMouse();
        var endpoint = FixtureMouse.Endpoints(pack).Single() with { Open = () => wire };
        var doc = ProfileDocument.CreateDefault();
        using var editor = new PackMouseEditor(new(pack, endpoint, 1, _ => { }), new(), () => doc, _ => doc.ActiveProfileName,
            () => default, _ => throw new InvalidOperationException("Focus wrote a profile"));
        await editor.RefreshAsync();
        using var row = new PackMouseViewModel(editor);
        editor.DiscardDraft = row.DiscardDraft;
        var previous = DataContext;
        DataContext = row;
        await ReadyAsync();
        var next = new FindNextElementOptions { SearchRoot = Axes };
        if (!AxisX.Focus(FocusState.Keyboard) || !FocusManager.TryMoveFocus(FocusNavigationDirection.Right, next))
            throw new InvalidOperationException("Cannot move keyboard focus from X to Y");
        await ReadyAsync();
        if (!ContainsFocus(AxisY) || !row.IsEditing || CanRefresh ||
            FrameworkElementAutomationPeer.CreatePeerForElement(AxisX).GetName() != "DPI X" ||
            FrameworkElementAutomationPeer.CreatePeerForElement(AxisY).GetName() != "DPI Y")
            throw new InvalidOperationException("Axis names or focus guard lost on navigation");
        wire.Dpi = (900, 1000);
        await editor.RefreshAsync();
        if (AxisX.Value != 800 || AxisY.Value != 800 || !ContainsFocus(AxisY))
            throw new InvalidOperationException("Late read replaced the focused axes");
        if (!ManualRefresh.Focus(FocusState.Keyboard)) throw new InvalidOperationException("Cannot leave axes");
        await ReadyAsync();
        if (row.IsEditing || AxisX.Value != 900 || AxisY.Value != 1000) throw new InvalidOperationException("Focus-only edit stuck");
        if (!AxisX.Focus(FocusState.Keyboard)) throw new InvalidOperationException("Cannot focus X");
        await ReadyAsync();
        if (!row.IsEditing || !ContainsFocus(AxisX)) throw new InvalidOperationException("Missing X draft");
        var input = DevicesPage.DpiQaDescendants(AxisX).OfType<TextBox>().Single();
        input.Text = "1350";
        wire.Dpi = (1250, 1100);
        await editor.RefreshAsync();
        if (input.Text != "1350" || !ContainsFocus(AxisX))
            throw new InvalidOperationException($"Live read replaced pending input: {input.Text}, {AxisX.Value}, {row.IsEditing}, {ContainsFocus(AxisX)}");
        editor.InvalidateEdit();
        await ReadyAsync();
        if (row.IsEditing || input.Text != "1250" || AxisY.Value != 1100 || !wire.Trace.SequenceEqual(["read", "read", "read"]))
            throw new InvalidOperationException("Old axis input crossed a rule change");
        DataContext = previous;
    }

    internal async Task VerifyPollingAsync(int hz)
    {
        await ReadyAsync();
        var input = Polling.Input;
        if (!input.IsEnabled || !input.Items.Contains($"{hz} Hz")) throw new InvalidOperationException("Pack panel: missing rate");
        await SelectAsync(false);
        if (Mouse!.IsEditing) throw new InvalidOperationException("Pack panel: opening the list blocked refresh");
        await SelectAsync(true);
        if (Mouse.IsEditing || Mouse.Editor.State.PollingRate != hz || input.SelectedItem as string != $"{hz} Hz")
            throw new InvalidOperationException($"Pack panel: polling rate {hz} failed. {input.SelectedItem}, {Mouse.SelectedPollingRateIndex}, {Mouse.IsEditing}, {Mouse.StatusText}");

        async Task SelectAsync(bool change)
        {
            var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnClose(object? sender, object e) => closed.TrySetResult();
            input.DropDownClosed += OnClose;
            try
            {
                input.IsDropDownOpen = true;
                await ReadyAsync();
                if (change) input.SelectedItem = $"{hz} Hz";
                input.IsDropDownOpen = false;
                await closed.Task.WaitAsync(TimeSpan.FromSeconds(3));
                await ReadyAsync();
            }
            finally { input.DropDownClosed -= OnClose; }
        }
    }

    private async Task ReadyAsync()
    {
        UpdateLayout();
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => pending.TrySetResult());
        await pending.Task;
        await _queue.WhenIdle;
        UpdateLayout();
    }
}
#endif
