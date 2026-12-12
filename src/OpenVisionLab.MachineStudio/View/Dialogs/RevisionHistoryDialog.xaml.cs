using System.Windows;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

public partial class RevisionHistoryDialog : Window
{
    public RevisionHistoryDialog() : this(new RevisionHistoryDialogViewModel())
    {
    }

    private RevisionHistoryDialog(RevisionHistoryDialogViewModel model)
    {
        DataContext = model;
        InitializeComponent();
        model.CloseRequested += OnCloseRequested;
        Closed += (_, _) => model.CloseRequested -= OnCloseRequested;
    }

    public static bool? Show(Window? owner, IEnumerable<RevisionHistoryItem>? revisions = null) =>
        Create(owner, new RevisionHistoryDialogViewModel(revisions)).ShowDialog();

    internal static RevisionHistoryItem? SelectRevision(
        Window? owner, MachineProjectDocument current, long currentRevision, IReadOnlyList<ProjectEditRevision> edits)
    {
        var model = new RevisionHistoryDialogViewModel(current, currentRevision, edits);
        return Create(owner, model).ShowDialog() == true ? model.AcceptedRevision : null;
    }

    private static RevisionHistoryDialog Create(Window? owner, RevisionHistoryDialogViewModel model)
    {
        var dialog = new RevisionHistoryDialog(model);
        if (owner is not null) { dialog.Owner = owner; dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner; }
        else dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        return dialog;
    }

    private void OnCloseRequested() => DialogResult = true;
}
