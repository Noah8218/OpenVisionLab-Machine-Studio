using System.Windows;
using System.Windows.Controls;

namespace OpenVisionLab.MachineStudio.View.Shell;

public partial class EquipmentDockCollapsedStrip : UserControl
{
    // [1사이클 타이밍 기록]을 보였을 때의 자연 폭. 접어 둔 동안에는 잴 수 없어 보였을 때 잰 값을 쓴다.
    private double _recordButtonWidth;

    public EquipmentDockCollapsedStrip()
    {
        InitializeComponent();
        SizeChanged += (_, _) => UpdateRecordButtonVisibility();
        CollapsedDockButtons.SizeChanged += (_, _) => UpdateRecordButtonVisibility();
        CollapsedDockTabs.SizeChanged += (_, _) => UpdateRecordButtonVisibility();
    }

    // 가로 머리 줄에서 탭 4개와 [1사이클 타이밍 기록]이 오른쪽 단추 묶음 앞에 다 들어가지 않으면 이 단추를 접는다.
    // 자르면 글자가 중간에서 끊겨 보이고, 같은 기능이 메뉴 · 단계 막대에 있다. 판정은 탭 · 단추의 자연 폭과 줄 폭만 쓰므로 접어도 판정이 되돌아가지 않는다.
    private void UpdateRecordButtonVisibility()
    {
        if (DataContext is ViewModel.MainViewModel main && main.Navigation.IsDockRight) { CollapsedRecordTimingButton.ClearValue(VisibilityProperty); return; }
        if (CollapsedRecordTimingButton.Visibility == Visibility.Visible && CollapsedRecordTimingButton.DesiredSize.Width > 0) _recordButtonWidth = CollapsedRecordTimingButton.DesiredSize.Width;
        var tabsWidth = CollapsedDockTabs.Children.OfType<UIElement>().Where(child => child != CollapsedRecordTimingButton).Sum(child => child.DesiredSize.Width);
        var margin = CollapsedDockTabs.Margin.Left + CollapsedDockTabs.Margin.Right;
        var buttons = CollapsedDockButtons.DesiredSize.Width + CollapsedDockButtons.Margin.Left + CollapsedDockButtons.Margin.Right;
        var fits = ActualWidth <= 0 || tabsWidth + _recordButtonWidth + margin + buttons <= ActualWidth;
        if (fits) CollapsedRecordTimingButton.ClearValue(VisibilityProperty);
        else CollapsedRecordTimingButton.Visibility = Visibility.Collapsed;
    }
}
