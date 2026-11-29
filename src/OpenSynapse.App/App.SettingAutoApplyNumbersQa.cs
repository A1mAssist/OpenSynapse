#if DEBUG
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.Views;

namespace OpenSynapse.App;

public partial class App
{
    private bool TryLaunchNumberCommitQa()
    {
        if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_NUMBER_COMMIT_QA") != "1") return false;
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_TEST_INSTANCE")))
            throw new InvalidOperationException("Number commit QA requires an isolated instance.");
        var root = new StackPanel { Padding = new Thickness(24), Spacing = 16,
            Background = (Brush)Resources["CanvasBrush"] };
        var result = new TextBlock { Text = "READY writes=0 saved=240/30", FontSize = 18 };
        AutomationProperties.SetAutomationId(result, "QaResult");
        root.Children.Add(new TextBlock { Text = "电源数字框 · 隔离验收", FontSize = 24 });
        root.Children.Add(result);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        root.Children.Add(buttons);
        var extraButtons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        root.Children.Add(extraButtons);
        var fields = new Grid { ColumnSpacing = 16 };
        fields.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        fields.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(new Border { Tag = "DeviceGroupPower", Style = (Style)Resources["CardStyle"], Child = fields });
        root.Children.Add(new Border { Tag = "DeviceGroupPerformance", Style = (Style)Resources["CardStyle"],
            Child = new TextBlock { Text = "模拟性能页" } });
        var queue = new SettingApplyQueue();
        var confirmed = new[] { 240d, 30d };
        var writes = 0;
        var numbers = new NumberBox[2];
        var apply = new SettingAutoApply[2];
        object context = new();
        void Report() => result.Text = $"READY writes={writes} saved={confirmed[0]}/{confirmed[1]}";
        for (var i = 0; i < 2; i++)
        {
            var index = i;
            var group = new StackPanel { Name = $"QaNumberGroup{i}", Padding = new Thickness(16), Spacing = 8 };
            Grid.SetColumn(group, i);
            fields.Children.Add(group);
            var number = new NumberBox { Header = i == 0 ? "空闲休眠（秒）" : "低电量阈值（%）",
                Value = confirmed[i], Minimum = i == 0 ? 60 : 5, Maximum = i == 0 ? 900 : 100,
                SmallChange = i == 0 ? 30 : 5, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline };
            numbers[i] = number;
            AutomationProperties.SetAutomationId(number, $"QaNumber{i}");
            group.Children.Add(number);
            apply[i] = SettingAutoApply.Attach(group, queue, () => context, () =>
            {
                var desired = number.Value;
                return desired == confirmed[index] ? null : async () =>
                {
                    await Task.Delay(60);
                    confirmed[index] = desired;
                    writes++;
                    Report();
                    return null;
                };
            });
        }
        var sections = new PageSections(root, "DeviceGroupPower");
        void Button(string id, string label, Func<Task> action)
        {
            var button = new Button { Content = label };
            AutomationProperties.SetAutomationId(button, id);
            button.Click += async (_, _) =>
            {
                try { await action(); }
                catch (Exception exception) { result.Text = "FAIL " + exception; }
            };
            buttons.Children.Add(button);
        }
        Button("QaReadback", "模拟读回", async () =>
        {
            var before = writes;
            confirmed[0] = numbers[0].Value = 240;
            confirmed[1] = numbers[1].Value = 30;
            await Task.Delay(500);
            if (writes != before) throw new InvalidOperationException("Readback caused a write.");
            Report();
        });
        Button("QaHiddenCommit", "输入后立即切页", async () =>
        {
            var before = writes;
            numbers[0].Value = 120;
            apply[0].CommitEdit();
            sections.Select("DeviceGroupPerformance");
            await Task.Delay(500);
            await queue.WhenIdle;
            if (writes != before + 1 || confirmed[0] != 120)
                throw new InvalidOperationException("Switching tabs dropped the number edit.");
            Report();
        });
        Button("QaStale", "切换配置取消旧输入", async () =>
        {
            sections.Select("DeviceGroupPower");
            var before = writes;
            numbers[0].Value = 180;
            apply[0].CommitEdit();
            context = new();
            await Task.Delay(500);
            await queue.WhenIdle;
            if (writes != before) throw new InvalidOperationException("Edit crossed profile contexts.");
            numbers[0].Value = confirmed[0];
            Report();
        });
        Button("QaCompact", "弹出加减按钮", async () =>
        {
            var before = writes;
            numbers[1].SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact;
            // Background UIA cannot give an inactive window native keyboard focus.
            var template = (FrameworkElement)VisualTreeHelper.GetChild(numbers[1], 0);
            var popup = (Popup)template.FindName("UpDownPopup");
            popup.IsOpen = true;
            var spin = (RepeatButton)template.FindName("PopupDownSpinButton");
            var peer = FrameworkElementAutomationPeer.CreatePeerForElement(spin) ?? new RepeatButtonAutomationPeer(spin);
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            await Task.Delay(500);
            await queue.WhenIdle;
            popup.IsOpen = false;
            if (writes != before + 1 || confirmed[1] != 25)
                throw new InvalidOperationException("Compact spin button did not commit.");
            Report();
        });
        var leave = new Button { Content = "提交前离开页面" };
        AutomationProperties.SetAutomationId(leave, "QaLeave");
        extraButtons.Children.Add(leave);
        leave.Click += async (_, _) =>
        {
            var before = writes;
            numbers[0].Value = 180;
            apply[0].CommitEdit();
            var card = (Border)fields.Parent;
            var owner = (StackPanel)card.Parent;
            owner.Children.Remove(card);
            await Task.Delay(500);
            await queue.WhenIdle;
            owner.Children.Add(card);
            if (writes != before + 1 || confirmed[0] != 180)
                result.Text = "FAIL leaving the page dropped the edit";
            else Report();
        };
        _settingAutoApplyQaWindow = new Window { Title = "OpenSynapse Number Commit QA", Content = root };
        _settingAutoApplyQaWindow.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(900, 620));
        _settingAutoApplyQaWindow.Activate();
        return true;
    }
}
#endif
