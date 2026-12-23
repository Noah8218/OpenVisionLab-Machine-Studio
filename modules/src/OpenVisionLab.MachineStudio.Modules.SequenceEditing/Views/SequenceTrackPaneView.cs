using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;

namespace OpenVisionLab.MachineStudio.View.Sequence;

/// <summary>2. 시퀀스 편집의 '장치별 트랙' 도킹 칸. 줄이 많으면 세로로 스크롤한다. DataContext는 MainViewModel이다.</summary>
public sealed class SequenceTrackPaneView : UserControl
{
    public SequenceTrackPaneView()
    {
        Canvas = new SequenceTrackCanvas { Name = "SequenceTrackCanvas" };
        Canvas.SetBinding(SequenceTrackCanvas.PlaybackProperty, new Binding("SequencePlayback"));
        AutomationProperties.SetName(Canvas, OpenVisionLanguageService.T("Seq.Pane.Tracks"));
        Scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
            Content = Canvas
        };
        // 전역 ScrollViewer(WPF-UI)는 세로 막대를 내용 위에 겹쳐 트랙 오른쪽 끝의 블록 · 손잡이를 가렸다(시각 QA P-06).
        // 장치 × 스텝 표(DeviceStepMatrixView)와 같이 막대를 자기 열에 두는 Ovl.ScrollViewer.Thin을 쓴다. 트랙 폭은 막대만큼 줄어든다.
        Scroll.SetResourceReference(StyleProperty, "Ovl.ScrollViewer.Thin");
        // 시각 QA N-05(2026-12-05): 테마 기본 ScrollBar 스타일의 MinWidth(시스템 폭 17)가 Ovl.ScrollBar.Thin의 폭 11을 이겨 막대가 약 13 px로 굵었다.
        // 장비 배치 목록 막대(EquipmentOutlineView, 시각 QA E-10)와 같이 MinWidth를 0으로 두어 설계한 폭(막대 11 · 엄지 7)을 쓴다.
        Scroll.Loaded += (_, _) =>
        {
            Scroll.ApplyTemplate();
            if (Scroll.Template?.FindName("PART_VerticalScrollBar", Scroll) is System.Windows.Controls.Primitives.ScrollBar bar) bar.MinWidth = 0;
        };
        SetResourceReference(BackgroundProperty, "Surface.Panel");
        var selection = new TextBlock
        {
            Margin = new Thickness(8, 2, 8, 3),
            TextTrimming = TextTrimming.CharacterEllipsis,
            FontWeight = FontWeights.SemiBold
        };
        selection.SetResourceReference(TextBlock.ForegroundProperty, "Ovl.cta-bg");
        selection.SetResourceReference(TextBlock.FontSizeProperty, "Ovl.FontSize.Label");
        selection.SetBinding(TextBlock.TextProperty, new Binding("SequencePlayback.SelectedInterval"));
        selection.SetBinding(ToolTipProperty, new Binding("Text") { Source = selection });
        var style = new Style(typeof(TextBlock));
        var empty = new DataTrigger { Binding = new Binding("Text") { RelativeSource = RelativeSource.Self }, Value = "" };
        empty.Setters.Add(new Setter(VisibilityProperty, Visibility.Collapsed));
        style.Triggers.Add(empty);
        selection.Style = style;
        DockPanel.SetDock(selection, Dock.Top);
        Content = new DockPanel { Children = { selection, Scroll } };
        // 연필 · 블록 더블클릭: 블록 아래(공간이 없으면 위 · 옆)에 편집 칸을 띄운다(시안 v24 트랙 자리 규칙).
        Canvas.EditRequested += (_, request) =>
        {
            if (Window.GetWindow(this) is not Shell.ShellWindow shell) return;
            shell.OpenSequenceStepEditor(request.StepId, shell.ToOverlay(Canvas, request.Bounds),
                shell.ToOverlay(Scroll, new Rect(Scroll.RenderSize)), sideFirst: false, Canvas);
        };
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
    }

    public SequenceTrackCanvas Canvas { get; }
    public ScrollViewer Scroll { get; }
}
