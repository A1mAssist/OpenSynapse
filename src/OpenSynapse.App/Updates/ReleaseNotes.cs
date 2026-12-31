using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;

namespace OpenSynapse.App.Updates;

internal static partial class ReleaseNotes
{
    private static bool _showing;

#if DEBUG
    internal static ContentDialog? ActiveDialog { get; private set; }
#endif

    internal static Task<bool> TryShowAsync(XamlRoot root, bool firstRun, Func<bool> canShow) =>
        ShowAsync(root, firstRun, canShow);

    internal static Task ShowHistoryAsync(XamlRoot root) => ShowAsync(root, false, null);

    private static async Task<bool> ShowAsync(XamlRoot root, bool firstRun, Func<bool>? canShow)
    {
        if (_showing || canShow?.Invoke() == false) return false;
        _showing = true;
        try
        {
            var chinese = AppLanguageSettings.Effective is AppLanguageSettings.Chinese or AppLanguageSettings.TraditionalChinese;
            var history = await Task.Run(() => canShow is not null && !Pending(firstRun) ? null : ReadHistory(chinese));
            if (history is not { Count: > 0 } || canShow is not null && history[0].Version != Version) return false;
            if (canShow?.Invoke() == false) return false;

            var dialog = CreateDialog(root, history);
            var shown = false;
            var save = Task.CompletedTask;
            dialog.Opened += OnOpened;
#if DEBUG
            ActiveDialog = dialog;
#endif
            try { await dialog.ShowAsync(); }
            finally
            {
#if DEBUG
                ActiveDialog = null;
#endif
                dialog.Opened -= OnOpened;
            }
            await save;
            return shown;

            void OnOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
            {
                if (canShow?.Invoke() == false)
                {
                    sender.Hide();
                    return;
                }
                shown = true;
                if (canShow is not null) save = Task.Run(RememberVersion);
            }
        }
        finally { _showing = false; }
    }

    private static ContentDialog CreateDialog(XamlRoot root, List<Entry> history)
    {
        var versions = new ComboBox
        {
            ItemsSource = history.Select(entry => entry.Label).ToArray(),
            SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        AutomationProperties.SetName(versions, AppStrings.Text("ReleaseHistory/Content"));
        AutomationProperties.SetAutomationId(versions, "ReleaseNotesVersions");
        var viewer = new ScrollViewer
        {
            Content = Render(history[0]),
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = Math.Clamp(root.Size.Height - 248, 120, 480),
        };
        versions.SelectionChanged += (sender, _) =>
        {
            var index = ((ComboBox)sender).SelectedIndex;
            if (index < 0) return;
            viewer.Content = Render(history[index]);
            viewer.ChangeView(null, 0, null, true);
        };
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            RequestedTheme = AppThemeService.IsLightTheme ? ElementTheme.Light : ElementTheme.Dark,
            Title = AppStrings.Text("ReleaseNotesTitle"),
            Content = new StackPanel { Spacing = 16, Children = { versions, viewer } },
            CloseButtonText = AppStrings.Text("ReleaseNotesDone"),
            DefaultButton = ContentDialogButton.Close,
        };
        dialog.Resources["ContentDialogMaxWidth"] = 656d;
        return dialog;
    }

    private static StackPanel Render(Entry entry)
    {
        var body = new StackPanel { Spacing = 10, Padding = new Thickness(0, 0, 16, 4) };
        foreach (var line in entry.Lines)
        {
            var block = new TextBlock { TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
            if (line.StartsWith("###", StringComparison.Ordinal))
            {
                var subheading = line.StartsWith("####", StringComparison.Ordinal);
                block.Text = line.TrimStart('#', ' ');
                block.FontWeight = FontWeights.SemiBold;
                block.FontSize = subheading ? 16 : 18;
                if (body.Children.Count != 0) block.Margin = new Thickness(0, 10, 0, 0);
                AutomationProperties.SetHeadingLevel(block, subheading ? AutomationHeadingLevel.Level3 : AutomationHeadingLevel.Level2);
            }
            else
            {
                var text = line.StartsWith("- ", StringComparison.Ordinal) ? "•  " + line[2..] : line;
                var spans = text.Replace("`", "").Split("**");
                for (var i = 0; i < spans.Length; i++)
                {
                    if (spans[i].Length == 0) continue;
                    block.Inlines.Add(new Run { Text = spans[i], FontWeight = i % 2 == 0 ? FontWeights.Normal : FontWeights.SemiBold });
                }
            }
            body.Children.Add(block);
        }
        return body;
    }
}
