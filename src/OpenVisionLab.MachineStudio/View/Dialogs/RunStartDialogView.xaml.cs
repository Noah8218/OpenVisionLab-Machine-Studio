using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

/// <summary>
/// 역할: "실행 시작 확인" 전용 창의 표시와 단추 누름을 RunStartDialogViewModel 선택으로 옮긴다.
/// 흐름: MainMessageDialogHost가 만들어 Owner를 정하고 ShowDialog → 단추 누름에서 선택을 정하고 닫기.
/// 상태: 값은 DataContext(RunStartDialogViewModel)에만 두고, 배율은 만들 때 받은 한 번의 값을 내용에 건다.
/// 연관 클래스: RunStartDialogViewModel(값 · 선택), MainMessageDialogHost(창 수명), ShellScale(배율 규칙).
/// </summary>
public partial class RunStartDialogView : Window
{
    private readonly RunStartDialogViewModel _viewModel;

    public RunStartDialogView(RunStartDialogViewModel viewModel, double scale)
    {
        _viewModel = viewModel;
        DataContext = viewModel;
        InitializeComponent();
        ScaleRoot.LayoutTransform = new ScaleTransform(scale, scale);
        viewModel.PropertyChanged += OnViewModelPropertyChanged;
        viewModel.CloseRequested += OnCloseRequested;
        Closed += (_, _) =>
        {
            viewModel.CloseRequested -= OnCloseRequested;
            viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            viewModel.Dispose();
        };
        Loaded += (_, _) => { ApplyEmphasis(); FocusFirstFix(); };
        WindowWorkArea.Track(this, constrainWidth: false);
    }

    private void OnCheckRowsMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var inner = (ScrollViewer)sender;
        if (e.Delta < 0 && inner.VerticalOffset >= inner.ScrollableHeight - .5)
            DialogBodyScroll.LineDown();
        else if (e.Delta > 0 && inner.VerticalOffset <= .5)
            DialogBodyScroll.LineUp();
        else
            return;
        e.Handled = true;
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(RunStartDialogViewModel.IsStartPrimary): ApplyEmphasis(); break;
            // [이상 조건 모두 해제]는 누른 단추가 사라지므로 초점이 창 밖으로 떨어진다. 사라진 뒤 초점이 없으면 시작(또는 첫 고칠 단추 · 취소)으로 옮긴다.
            case nameof(RunStartDialogViewModel.HasConditions) when !_viewModel.HasConditions:
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () =>
                {
                    if (!IsLoaded) return;
                    if (System.Windows.Input.Keyboard.FocusedElement is UIElement { IsVisible: true } focused && IsAncestorOf(focused)) return;
                    FocusFirstFix();
                });
                break;
        }
    }

    // [시작]의 강조 모양은 같은 단추 안에서 스타일을 바꿔야 해 코드에서 고른다(IsDefault는 바인딩).
    private void ApplyEmphasis() => PrimaryButton.Style = (Style)FindResource(_viewModel.IsStartPrimary ? "Ovl.Button.Primary" : "Ovl.Button");

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled || e.Key != Key.F6 || Keyboard.Modifiers != ModifierKeys.None || _viewModel.IsBlocking ||
            !PrimaryButton.IsVisible || !PrimaryButton.IsEnabled) return;
        e.Handled = true;
        if (e.IsRepeat) return;
        if (PrimaryButton.IsKeyboardFocusWithin) FocusFirstFix();
        else PrimaryButton.Focus();
    }

    private void FocusFirstFix()
    {
        UpdateLayout();
        // 첫 고칠 단추 → 시작 → (시작이 숨은 차단 창은) 취소 순으로 첫 초점을 둔다.
        var target = _viewModel.HasVisibleFix ? FindFixButton(CheckRows) : null;
        (target ?? (_viewModel.IsBlocking ? CancelButton : PrimaryButton)).Focus();
    }

    private static Button? FindFixButton(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is Button { DataContext: RunCheckFixViewModel { IsEmphasized: true } } button) return button;
            if (FindFixButton(child) is { } found) return found;
        }
        return null;
    }

    private void OnCloseRequested(bool accepted) => DialogResult = accepted;
}
