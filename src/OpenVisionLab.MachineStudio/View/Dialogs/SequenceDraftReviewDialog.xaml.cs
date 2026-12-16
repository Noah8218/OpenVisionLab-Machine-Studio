using System.Windows;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

public partial class SequenceDraftReviewDialog : Window
{
    private SequenceDraftReviewDialog(SequenceDraftReviewDialogViewModel model)
    {
        DataContext = model;
        InitializeComponent();
        model.Applied += OnApplied;
        Closed += (_, _) => model.Applied -= OnApplied;
        if (model.IsCycleReview)
        {
            Loaded += (_, _) =>
            {
                if (Owner is { } owner)
                {
                    Width = Math.Min(owner.ActualWidth - 36, 940);
                    Height = Math.Min(Height, Math.Max(MinHeight, owner.ActualHeight - 30));
                    WindowWorkArea.CenterOnOwnerAfterLayout(this);
                }
                Steps.Tag = ActualWidth >= 720 ? 2 : 1;
            };
            SizeChanged += (_, _) => Steps.Tag = ActualWidth >= 720 ? 2 : 1;
        }
    }

    internal static bool Confirm(Window owner, SequenceDraftInsertion plan, string titleKey, IReadOnlyList<string> notes, Func<bool> apply, Func<string> rejection) =>
        new SequenceDraftReviewDialog(new SequenceDraftReviewDialogViewModel(plan, titleKey, notes, apply, rejection)) { Owner = owner }.ShowDialog() == true;

    private void OnApplied() => DialogResult = true;
}

/// <summary>
/// 적용 전 검토 창의 스텝 한 줄. 대상은 장치 · 축 · 유닛 이름(ScreenNames.TryTarget), 다음 스텝은 적용 뒤 순서의 "#번호 이름"(ScreenNames.Step)이다.
/// 대상 · 다음 스텝 ID는 도움말(IdTip)에만 둔다(사용자 지시 2026-12-03).
/// </summary>
public sealed record SequenceDraftReviewRow(string Name, string DetailText, string? IdTip);
