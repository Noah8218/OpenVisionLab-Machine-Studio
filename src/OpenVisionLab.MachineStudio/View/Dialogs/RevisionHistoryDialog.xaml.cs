using System.Windows;
using System.Windows.Input;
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
        WindowWorkArea.Track(this, onFit: ConstrainCardToWorkArea);
        model.CloseRequested += OnCloseRequested;
        Closed += (_, _) => model.CloseRequested -= OnCloseRequested;
    }

    public static bool? Show(Window? owner, IEnumerable<RevisionHistoryItem>? revisions = null) =>
        Create(owner, new RevisionHistoryDialogViewModel(revisions)).ShowDialog();

    internal static bool SelectRevision(Window? owner, RevisionHistoryDialogViewModel model) =>
        Create(owner, model).ShowDialog() == true;

    private static RevisionHistoryDialog Create(Window? owner, RevisionHistoryDialogViewModel model)
    {
        var dialog = new RevisionHistoryDialog(model);
        if (owner is not null) { dialog.Owner = owner; dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner; }
        else dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        return dialog;
    }

    private void ConstrainCardToWorkArea()
    {
        double available = MaxWidth - DialogRoot.Margin.Left - DialogRoot.Margin.Right;
        RevisionCard.MaxWidth = Math.Max(1, available / DialogRoot.LayoutTransform.Value.M11);
    }

    private void OnChangeSelection(object sender, RoutedEventArgs e)
    {
        if (RevisionChangesGrid is { IsLoaded: true, SelectedItem: { } item }) RevisionChangesGrid.ScrollIntoView(item);
    }

    // 표에서 Tab으로 나갈 때 다음 셀로 넘어가 다른 행이 선택되지 않게 한다.
    private void OnChangeGridKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Tab || Keyboard.Modifiers is not (ModifierKeys.None or ModifierKeys.Shift)) return;
        if (Keyboard.Modifiers == ModifierKeys.Shift)
        {
            if (RevisionCombo.IsVisible) e.Handled = RevisionCombo.Focus();
            else if (TeachingNext.IsVisible && TeachingNext.IsEnabled) e.Handled = TeachingNext.Focus();
            else if (TeachingPrevious.IsVisible && TeachingPrevious.IsEnabled) e.Handled = TeachingPrevious.Focus();
            else if (ReviewOnly.IsVisible && ReviewOnly.IsEnabled) e.Handled = ReviewOnly.Focus();
            else if (TeachingPositionsOnly.IsVisible) e.Handled = TeachingPositionsOnly.Focus();
            else e.Handled = RevisionClose.Focus();
        }
        else if (RevisionRestorePosition.IsVisible && RevisionRestorePosition.IsEnabled) e.Handled = RevisionRestorePosition.Focus();
        else if (TeachingMethod.IsVisible) e.Handled = TeachingMethod.Focus();
        else if (RevisionOpenTarget.IsEnabled) e.Handled = RevisionOpenTarget.Focus();
        else if (TeachingMoveChoice.IsVisible && TeachingMoveChoice.IsEnabled) e.Handled = TeachingMoveChoice.Focus();
        else if (OpenTeachingMove.IsVisible && OpenTeachingMove.IsEnabled) e.Handled = OpenTeachingMove.Focus();
        else if (RevisionRestoreAll.IsVisible && RevisionRestoreAll.IsEnabled) e.Handled = RevisionRestoreAll.Focus();
        else e.Handled = RevisionClose.Focus();
    }

    private void OnCloseRequested() => DialogResult = true;
}
