using System.Windows;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

public partial class SequenceCycleDraftDialog : Window
{
    private SequenceCycleDraftDialog(SequenceCycleDraftDialogViewModel model)
    {
        DataContext = model;
        InitializeComponent();
        model.ReviewRequested += OnReviewRequested;
        Closed += (_, _) => model.ReviewRequested -= OnReviewRequested;
        Loaded += (_, _) =>
        {
            if (Owner is { } owner)
            {
                Width = Math.Min(owner.ActualWidth - 52, owner.ActualWidth >= 1600 ? 1100 : 812);
                Height = Math.Min(Height, Math.Max(MinHeight, owner.ActualHeight - 48));
                WindowWorkArea.CenterOnOwnerAfterLayout(this);
            }
            UpdateRoleColumns();
        };
        SizeChanged += (_, _) => UpdateRoleColumns();
    }

    internal static void Open(Window? owner, SequenceEditorViewModel editor)
    {
        if (SequenceCycleDraftDialogViewModel.Create(editor) is { } model)
            new SequenceCycleDraftDialog(model) { Owner = owner }.ShowDialog();
    }

    private void UpdateRoleColumns() => Roles.Tag = ActualWidth >= 930 ? 4 : ActualWidth >= 560 ? 2 : 1;

    private void OnReviewRequested(SequenceCycleDraftReview review)
    {
        if (SequenceDraftReviewDialog.Confirm(this, review.Plan, "Seq.Draft.CycleReviewTitle",
            review.Notes, review.Apply, review.Rejection)) Close();
    }
}
