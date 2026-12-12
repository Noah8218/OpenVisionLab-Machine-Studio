using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Sequence;

public sealed class SequenceStepContextMenu : ContextMenu
{
    protected override void OnOpened(RoutedEventArgs e)
    {
        base.OnOpened(e);
        Items.Clear();
        if (PlacementTarget is not FrameworkElement target || Window.GetWindow(target) is not { } owner
            || FindEditor(target) is not { } editor || StepOf(target) is not { } clicked || !editor.SelectStepForContextMenu(clicked))
        {
            IsOpen = false;
            return;
        }

        var step = editor.Steps.First(item => item.Id == clicked.Id);
        var main = owner.DataContext as MainViewModel;
        var before = editor.Steps.ElementAtOrDefault(editor.Steps.IndexOf(step) - 1);
        bool canEdit = editor.IsEditable && main?.IsEditLockedByRun != true;
        var insert = editor.RequestStepInsertCommand;

        Add("R5N4.Rename", "F2", canEdit && !step.IsTerminal, () => ShowProperties(owner, editor, step, focusName: true));
        Add("Seq.StepCopy", "Ctrl+C", editor.CopyStepCommand.CanExecute(null), () => editor.CopyStepCommand.Execute(null));
        var paste = main?.PasteStepMenuCommand ?? editor.PasteStepCommand;
        Add("Seq.StepPaste", "Ctrl+V", canEdit && paste.CanExecute(null), () => paste.Execute(null));
        Add("Seq.StepDuplicate", null, editor.CanDuplicateSteps(step), () => editor.DuplicateSteps(step));
        var delete = editor.DeleteSelectionCommand;
        Add("Shell.Delete", "Delete", canEdit && delete.CanExecute(null), () => delete.Execute(null));
        Items.Add(new Separator());
        Add("Seq.ContextMenu.InsertAbove", null, canEdit && CanInsertAfter(before) && insert.CanExecute(before), () => insert.Execute(before));
        Add("Seq.ContextMenu.InsertBelow", null, canEdit && CanInsertAfter(step) && insert.CanExecute(step), () => insert.Execute(step));
        Items.Add(new Separator());
        var test = editor.TestSelectedStepCommand;
        Add("Sequence.TestSelectedStep", null, canEdit && editor.CanTestStep(step), () =>
        {
            if (editor.SelectStepForContextMenu(step, selectIndividual: true) && test.CanExecute(null)) test.Execute(null);
        });
        Add("Shell.Properties", null, true, () => ShowProperties(owner, editor, step, focusName: false));
        if (Placement == PlacementMode.Center) FocusItem(first: true);
    }

    protected override void OnClosed(RoutedEventArgs e)
    {
        base.OnClosed(e);
        ClearValue(PlacementProperty);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Tab) { IsOpen = false; e.Handled = true; }
        else if (e.Key is Key.Home or Key.End) { FocusItem(e.Key == Key.Home); e.Handled = true; }
    }

    internal static bool OpenForSelectedStep(Window owner, SequenceStepEditorItem step)
    {
        var target = Descendants(owner).OfType<FrameworkElement>().FirstOrDefault(element => element.IsVisible
            && element.ContextMenu is SequenceStepContextMenu && ReferenceEquals(StepOf(element), step));
        if (target?.ContextMenu is not SequenceStepContextMenu menu) return false;
        target.BringIntoView();
        menu.PlacementTarget = target;
        menu.Placement = PlacementMode.Center;
        menu.IsOpen = true;
        return true;
    }

    internal static void ShowProperties(Window owner, SequenceEditorViewModel editor, SequenceStepEditorItem step, bool focusName)
    {
        if (focusName && (step.IsTerminal || !editor.IsEditable || editor.BlockIfEditLocked())) return;
        if (!editor.ShowStepListProperties(step)) return;
        if (owner.DataContext is MainViewModel main) main.Navigation.IsLeftPanelOpen = true;
        if (focusName && editor.SelectedStep is { } selected)
            Descendants(owner).OfType<SequenceStepListView>().FirstOrDefault()?.FocusStepName(selected);
    }

    internal static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private static SequenceEditorViewModel? FindEditor(FrameworkElement target)
    {
        for (DependencyObject? current = target; current is not null; current = VisualTreeHelper.GetParent(current))
            if (current is FrameworkElement { DataContext: SequenceEditorViewModel editor }) return editor;
        return null;
    }

    private static SequenceStepEditorItem? StepOf(FrameworkElement element) => element.DataContext switch
    {
        SequenceStepEditorItem step => step,
        SequenceTaskGroupViewModel { IsGroup: false } group => group.FirstStep,
        _ => null
    };

    private static bool CanInsertAfter(SequenceStepEditorItem? step) => step is not null && !step.IsTerminal
        && step.Action is not (SequenceStepAction.BranchInspection or SequenceStepAction.IfSignal or SequenceStepAction.BranchAnalogRange);

    private void Add(string key, string? gesture, bool enabled, Action execute)
    {
        var item = new MenuItem { Header = OpenVisionLanguageService.T(key), InputGestureText = gesture ?? string.Empty, IsEnabled = enabled };
        item.Click += (_, _) => execute();
        Items.Add(item);
    }

    private void FocusItem(bool first)
    {
        var available = Items.OfType<MenuItem>().Where(item => item.IsEnabled);
        (first ? available.FirstOrDefault() : available.LastOrDefault())?.Focus();
    }
}
