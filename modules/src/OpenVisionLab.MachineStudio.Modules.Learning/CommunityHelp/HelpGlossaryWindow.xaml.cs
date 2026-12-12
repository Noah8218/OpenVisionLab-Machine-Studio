using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Microsoft.Win32;
using OpenVisionLab.MachineStudio.Extensibility;

namespace OpenVisionLab.MachineStudio.Modules.Learning.Help;

internal static class HelpGlossaryDialogHost
{
    internal static void Open(Window? owner, int? tabIndex, IStudioHost host)
    {
        if (owner?.OwnedWindows.OfType<HelpGlossaryWindow>().FirstOrDefault() is { } current)
        {
            if (tabIndex is int index && current.DataContext is GuideViewModel model) model.SelectTabCommand.Execute(index);
            current.Activate();
            return;
        }

        var window = new HelpGlossaryWindow { Owner = owner };
        if (owner is { ActualHeight: > 0, ActualWidth: > 0 })
        {
            window.Width = Math.Min(window.Width, owner.ActualWidth * 0.9 / host.ShellScale);
            window.Height = owner.ActualHeight * 0.88 / host.ShellScale;
        }
        window.Attach(new GuideViewModel(tabIndex ?? 0, text => Save(window, host, text)));
        window.Closed += (_, _) => host.SetDocumentBackdrop(false);
        window.Show();
        host.SetDocumentBackdrop(true);
    }

    private static void Save(Window owner, IStudioHost host, string text)
    {
        var dialog = new SaveFileDialog { FileName = "MachineStudio.md", Filter = "Markdown (*.md)|*.md", DefaultExt = ".md" };
        if (dialog.ShowDialog(owner) != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, text);
            host.Notify(OpenVisionLanguageService.T("Learning.Guide.Saved"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            host.Notify(OpenVisionLanguageService.T("Learning.Guide.SaveFailed"));
        }
    }
}

public partial class HelpGlossaryWindow : Window
{
    public const int GlossaryTabIndex = GuideViewModel.GlossaryTabIndex;

    public HelpGlossaryWindow()
    {
        InitializeComponent();
        Title = TitleText.Text = OpenVisionLanguageService.T("Shell.Title.HelpGlossary");
        BadgeText.Text = OpenVisionLanguageService.T("Learning.Guide.Badge");
        NoticeText.Text = OpenVisionLanguageService.T("Learning.Guide.Notice");
        CloseButton.Content = OpenVisionLanguageService.T("Gallery.Close");
        OkButton.Content = OpenVisionLanguageService.T("MessageBox.OK");
        DownloadButton.Content = OpenVisionLanguageService.T("Learning.Guide.Save");
    }

    internal void Attach(GuideViewModel model)
    {
        DataContext = model;
        for (int i = 0; i < model.Tabs.Count; i++)
        {
            TabStrip.Children.Add(new RadioButton
            {
                Content = model.Tabs[i],
                Style = (Style)FindResource("HelpTab"),
                GroupName = "HelpTabs",
                Command = model.SelectTabCommand,
                CommandParameter = i
            });
        }
        void Render()
        {
            ((RadioButton)TabStrip.Children[model.SelectedIndex]).IsChecked = true;
            BodyHost.Content = HelpDocumentRenderer.Render(model.Markdown);
            BodyScroll.ScrollToTop();
        }
        void Refresh(object? sender, System.ComponentModel.PropertyChangedEventArgs args) => Render();
        model.PropertyChanged += Refresh;
        Closed += (_, _) => model.PropertyChanged -= Refresh;
        Render();
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        Close();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnHeaderMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is not ButtonBase) DragMove();
    }
}
