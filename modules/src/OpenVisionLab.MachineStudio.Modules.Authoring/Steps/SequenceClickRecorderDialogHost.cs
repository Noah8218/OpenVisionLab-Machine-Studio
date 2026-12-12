using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.MachineStudio.ViewModel;
using OpenVisionLab.Wpf.MessageDialogs;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

internal static class SequenceClickRecorderDialogHost
{
    internal static bool ConfirmDiscard(Window? owner, int count) =>
        WpfMessageDialog.Show(owner, new WpfMessageDialogOptions
        {
            Title = OpenVisionLanguageService.Tr("클릭 기록을 취소할까요?"),
            Message = string.Format(CultureInfo.CurrentCulture,
                OpenVisionLanguageService.Tr("{0}개 미적용 동작 초안을 버립니다. 레시피는 바뀌지 않습니다."), count),
            Kind = WpfMessageDialogKind.Warning,
            DefaultResult = WpfMessageDialogResult.No,
            PrimaryButtonText = OpenVisionLanguageService.T("Seq.Record.Cancel"),
            SecondaryButtonText = OpenVisionLanguageService.T("Seq.Record.Continue")
        }) == WpfMessageDialogResult.Yes;

    internal static void ShowPendingGuard(Window? owner, SequenceClickRecorderViewModel recorder)
    {
        if (!recorder.IsActive) return;
        var result = WpfMessageDialog.Show(owner, new WpfMessageDialogOptions
        {
            Title = OpenVisionLanguageService.Tr("미적용 클릭 기록이 있습니다"),
            Message = OpenVisionLanguageService.Tr("현재 기록을 검토하거나 직접 취소한 뒤 레시피를 이동하세요."),
            Kind = WpfMessageDialogKind.Info,
            DefaultResult = WpfMessageDialogResult.Yes,
            PrimaryButtonText = OpenVisionLanguageService.Tr("기록 검토"),
            SecondaryButtonText = OpenVisionLanguageService.Tr("닫기")
        });
        if (result == WpfMessageDialogResult.Yes) Open(owner, recorder);
    }

    internal static void Open(Window? owner, SequenceClickRecorderViewModel recorder)
    {
        if (!recorder.IsActive) return;
        SequenceClickRecorderDialog? window = null;
        var viewModel = new SequenceClickRecordingReviewViewModel(recorder, (plan, apply) =>
            window is not null && SequenceDraftReviewDialog.Confirm(window, plan, "Seq.Record.ApplyReviewTitle",
                [OpenVisionLanguageService.Tr("기록 기본 목표는 축의 현재 설정 원점, 실린더는 원상 후진입니다. 공정 의도·위치·신호 조건을 점검하세요.")],
                apply, () => recorder.Editor.StructuralEditStatus));
        window = new SequenceClickRecorderDialog(viewModel) { Owner = owner };
        window.ShowDialog();
    }

    internal static LayoutComponentDefinition? Choose(Window? owner, IReadOnlyList<LayoutComponentDefinition> candidates)
    {
        var parts = new ListBox { ItemsSource = candidates, DisplayMemberPath = nameof(LayoutComponentDefinition.Name), SelectedIndex = 0, Margin = new Thickness(14) };
        var add = new Button { Content = OpenVisionLanguageService.T("Seq.Record.Choose"), IsDefault = true, MinHeight = 28, Margin = new Thickness(14, 0, 14, 14) };
        var panel = new DockPanel();
        DockPanel.SetDock(add, Dock.Bottom);
        panel.Children.Add(add);
        panel.Children.Add(parts);
        var dialog = new Window
        {
            Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            Title = OpenVisionLanguageService.T("Seq.Record.Choose"), Width = 390, Height = 415, Content = panel
        };
        add.Click += (_, _) => dialog.DialogResult = true;
        return dialog.ShowDialog() == true ? parts.SelectedItem as LayoutComponentDefinition : null;
    }
}
