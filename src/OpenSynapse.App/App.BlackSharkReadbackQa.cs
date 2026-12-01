#if DEBUG
using System.Reflection;
using System.Xml.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App;

public partial class App
{
    private bool TryLaunchBlackSharkReadbackQa()
    {
        var source = Environment.GetEnvironmentVariable("OPENSSYNAPSE_BLACKSHARK_READBACK_QA");
        if (string.IsNullOrWhiteSpace(source)) return false;
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_TEST_INSTANCE")))
            throw new InvalidOperationException("Headset readback QA requires an isolated instance.");
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var document = XDocument.Load(source);
        var element = new XElement(document.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "BlackSharkPanel"));
        foreach (var attribute in document.Root!.Attributes().Where(a => a.IsNamespaceDeclaration))
            element.SetAttributeValue(attribute.Name, attribute.Value);
        element.SetAttributeValue("Visibility", "Visible");
        element.Attribute("DataContext")!.Remove();
        foreach (var item in element.Descendants())
        {
            item.Attribute("Click")?.Remove();
            if ((string?)item.Attribute("IsEnabled") is { } binding && binding.StartsWith("{Binding CanEdit"))
                item.SetAttributeValue("Tag", binding[9..^1]);
        }
        var panel = (StackPanel)XamlReader.Load(element.ToString());
        var vm = new BlackSharkHeadsetViewModel(new("qa-no-hardware", 0x0577, "BlackShark V3 Pro", true, 64));
        panel.DataContext = vm;
        var apply = typeof(BlackSharkHeadsetViewModel).GetMethod("ApplyState", BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Action<BlackSharkHeadsetState>>(vm);
        var status = new TextBlock { Text = "READY", TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(status, "QaReadbackStatus");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        foreach (var (id, label, state) in new (string, string, BlackSharkHeadsetState)[]
        {
            ("Unread", "未读取", new(null, null, null, null, null, null, null)),
            ("Ready", "读取成功", new(77, false, 4, null, BlackSharkAncMode.Anc, 3, 12)),
            ("Partial", "只读到侧音", new(null, null, 8, null, null, null, null)),
        })
        {
            var button = new Button { Content = label };
            AutomationProperties.SetAutomationId(button, "QaReadback" + id);
            button.Click += async (_, _) =>
            {
                try
                {
                    apply(state);
                    panel.UpdateLayout();
                    foreach (var control in Controls(panel).Where(c => c.Tag is string))
                    {
                        var property = typeof(BlackSharkHeadsetViewModel).GetProperty((string)control.Tag)!;
                        Require(control.IsEnabled == (bool)property.GetValue(vm)!, "Stale binding: " + control.Tag);
                    }
                    Require(vm.CanEdit && vm.CanEditSidetone == (state.Sidetone is not null) &&
                        vm.CanEditAnc == (state.AncMode is not null) &&
                        vm.CanEditGameChat == (state.GameChatBalance is not null) && !vm.CanEditThx,
                        "Unread controls were editable.");
                    if (state.Sidetone is null)
                    {
                        await vm.SetSidetoneAsync();
                        await vm.SetAncAsync();
                        await vm.SetGameChatAsync();
                        await vm.SetThxAsync();
                        Require(!vm.HasError && vm.BatteryText == "--" && vm.SidetoneText == "--" && vm.GameChatBalanceText == "--",
                            "Unread values or disabled writes reached hardware.");
                    }
                    status.Text = "PASS " + id;
                }
                catch (Exception error) { status.Text = "FAIL " + error; }
            };
            buttons.Children.Add(button);
        }
        var root = new StackPanel { Padding = new Thickness(24), Spacing = 16,
            Background = (Brush)Resources["CanvasBrush"], Children = { buttons, status, panel } };
        _settingAutoApplyQaWindow = new Window { Title = "OpenSynapse BlackShark Readback QA", Content = new ScrollViewer { Content = root } };
        _settingAutoApplyQaWindow.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(1000, 1100));
        _settingAutoApplyQaWindow.Activate();
        return true;

        static IEnumerable<Control> Controls(DependencyObject parent)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is Control control) yield return control;
                foreach (var descendant in Controls(child)) yield return descendant;
            }
        }
    }
}
#endif
