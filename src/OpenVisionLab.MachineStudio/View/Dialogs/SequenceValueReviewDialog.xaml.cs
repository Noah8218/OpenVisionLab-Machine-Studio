using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using OpenVisionLab.MachineStudio.Theme;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

internal partial class SequenceValueReviewDialog : Window
{
    private object? _focusedRow;

    internal SequenceValueReviewDialog(SequenceValueReview review)
    {
        DataContext = review;
        InitializeComponent();
        review.CloseRequested += OnCloseRequested;
        OvlTheme.PaletteChanged += OnPaletteChanged;
        Closed += (_, _) =>
        {
            OvlTheme.PaletteChanged -= OnPaletteChanged;
            review.CloseRequested -= OnCloseRequested;
        };
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        if (e.NewFocus != this)
            _focusedRow = (e.NewFocus as CheckBox)?.DataContext;
    }

    // 팔레트 교체로 셀이 다시 만들어져 창에 포커스가 남았을 때만 같은 체크박스로 돌린다.
    private void OnPaletteChanged(object? sender, EventArgs e)
    {
        if (_focusedRow is not { } row) return;
        Dispatcher.InvokeAsync(() =>
        {
            if (!IsKeyboardFocused || _focusedRow != row) return;
            if (UseGeneratedColumn.GetCellContent(row) is ContentPresenter cell
                && cell.ContentTemplate?.FindName("UseGeneratedValue", cell) is CheckBox box)
                box.Focus();
        }, DispatcherPriority.Background);
    }

    private void OnCloseRequested() => DialogResult = true;
}
