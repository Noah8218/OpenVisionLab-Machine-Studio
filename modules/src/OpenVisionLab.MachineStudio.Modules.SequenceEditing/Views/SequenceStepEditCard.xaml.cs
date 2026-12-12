using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace OpenVisionLab.MachineStudio.View.Sequence;

/// <summary>
/// 고른 자리 편집 칸. 자리 잡기 · 닫기 판단은 셸(<see cref="Shell.ShellWindow"/>)이 하고, 이 칸은 머리 끌기와 닫기 요청만 알린다.
/// </summary>
public partial class SequenceStepEditCard : UserControl, ISequenceEditCard
{
    private Point? _dragStart;

    public SequenceStepEditCard()
    {
        InitializeComponent();
        EditCardCloseButton.Click += (_, _) => CloseRequested?.Invoke(this, EventArgs.Empty);
        EditCardHeader.MouseLeftButtonDown += OnHeaderDown;
        EditCardHeader.MouseMove += OnHeaderMove;
        EditCardHeader.MouseLeftButtonUp += (_, _) => EndDrag();
        EditCardHeader.LostMouseCapture += (_, _) => _dragStart = null;
        PreviewKeyDown += (_, e) =>
        {
            // Esc: 안쪽 선택 목록이 열려 있으면 그것부터 닫히게 두고, 아니면 편집 칸을 닫는다.
            if (e.Key == Key.Escape && Keyboard.FocusedElement is not ComboBox { IsDropDownOpen: true })
            {
                e.Handled = true;
                CloseRequested?.Invoke(this, EventArgs.Empty);
            }
        };
    }

    /// <summary>닫기 단추 · Esc.</summary>
    public event EventHandler? CloseRequested;

    /// <summary>머리를 끈 만큼(DIP) 옮겨 달라는 요청.</summary>
    public event EventHandler<Vector>? MoveRequested;

    /// <summary>열린 뒤 첫 입력칸에 초점을 둔다(키보드로 바로 고칠 수 있게).</summary>
    public void FocusFirstField()
    {
        Dispatcher.BeginInvoke(new Action(() => EditCardInspector.MoveFocus(new TraversalRequest(FocusNavigationDirection.First))),
            System.Windows.Threading.DispatcherPriority.Input);
    }

    private void OnHeaderDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && IsInside<Button>(source)) return;
        _dragStart = e.GetPosition(Parent as IInputElement ?? this);
        EditCardHeader.CaptureMouse();
        e.Handled = true;
    }

    private void OnHeaderMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not { } start || e.LeftButton != MouseButtonState.Pressed) return;
        var now = e.GetPosition(Parent as IInputElement ?? this);
        MoveRequested?.Invoke(this, now - start);
        _dragStart = now;
    }

    private void EndDrag()
    {
        _dragStart = null;
        if (EditCardHeader.IsMouseCaptured) EditCardHeader.ReleaseMouseCapture();
    }

    private static bool IsInside<T>(DependencyObject source) where T : DependencyObject
    {
        for (var current = source; current is not null; current = System.Windows.Media.VisualTreeHelper.GetParent(current))
            if (current is T) return true;
        return false;
    }
}
