using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using OpenVisionLab;
using OpenVisionLab.MachineStudio.Theme;
using OpenVisionLab.MachineStudio.ViewModel;
using OpenVisionLab.Wpf.MessageDialogs;

namespace OpenVisionLab.MachineStudio.View.Sequence;

/// <summary>
/// 역할: 하단 도크 "시퀀스" 탭의 레인 뷰. 현재 시퀀스를 앞 경로 · 분기 · OK · NG · 꼬리 · 기타 레인 칸으로 보여 준다(시안 r44Lanes).
/// 흐름: DataContext(DockSequenceLaneViewModel)의 레인 카드와 연결선을 그린다. 숫자 값 단추는 QuickEdit 팝업을 연다.
/// 연결선(시안 r48-wire): 카드의 이름 붙은 부분(카드 · 입력 점 · 출력 점)이 Loaded 때 등록되고, 레이아웃이 바뀔 때마다 점 중심 좌표로 베지어 Path를 다시 그린다(기하 문자열이 바뀐 때만). 좌표는 LaneBoardContent 기준이라 가로 스크롤에 함께 움직인다.
/// 접힌 단계(capsule이 보이는 단계)의 스텝으로 가는 · 에서 나오는 선은 카드 대신 capsule 사각형에 닿는다.
/// 상태: 등록된 카드 부분(_wireParts) · 접힌 단계 capsule(_capsules)과 마지막으로 그린 기하 서명뿐이다. 값 수정과 저장은 StepQuickEditViewModel이 한다.
/// 연관 클래스: DockSequenceLaneViewModel, EventJournalView(탭 안에서 IsLaneView로 켜고 끔).
/// </summary>
public partial class SequenceLaneBoardView : UserControl
{
    public SequenceLaneBoardView()
    {
        Actions = new SequenceLaneActions(() => DockEditor, () => Window.GetWindow(this)?.DataContext as MainViewModel,
            (sequenceEditing, model) =>
            {
                if (Window.GetWindow(this) is { } owner) sequenceEditing.OpenStepInsert(owner, model);
            }, ConfirmOpenFullFlow);
        InitializeComponent();
        Loaded += OnBoardLoaded;
        Unloaded += OnBoardUnloaded;
    }

    public SequenceLaneActions Actions { get; }

    public static readonly DependencyProperty EditorStepsProperty = DependencyProperty.Register(
        nameof(EditorSteps), typeof(IEnumerable<SequenceStepEditorItem>), typeof(SequenceLaneBoardView));

    public static readonly DependencyProperty SelectedStepProperty = DependencyProperty.Register(
        nameof(SelectedStep), typeof(SequenceStepEditorItem), typeof(SequenceLaneBoardView));

    public static readonly DependencyProperty OpenStepInSequenceCommandProperty = DependencyProperty.Register(
        nameof(OpenStepInSequenceCommand), typeof(ICommand), typeof(SequenceLaneBoardView));

    public static readonly DependencyProperty DockEditorProperty = DependencyProperty.Register(
        nameof(DockEditor), typeof(SequenceEditorViewModel), typeof(SequenceLaneBoardView));

    public static readonly DependencyProperty DockOnRightProperty = DependencyProperty.Register(
        nameof(DockOnRight), typeof(bool), typeof(SequenceLaneBoardView));

    public static readonly DependencyProperty ShowTwoRowCardsProperty = DependencyProperty.Register(
        nameof(ShowTwoRowCards), typeof(bool), typeof(SequenceLaneBoardView));

    public static readonly DependencyProperty StageIsOpenProperty = DependencyProperty.RegisterAttached(
        "StageIsOpen", typeof(bool?), typeof(SequenceLaneBoardView), new PropertyMetadata(null, OnStageIsOpenChanged));

    private static readonly DependencyProperty StageMotionTokenProperty = DependencyProperty.RegisterAttached(
        "StageMotionToken", typeof(object), typeof(SequenceLaneBoardView));

    public static bool? GetStageIsOpen(DependencyObject element) => (bool?)element.GetValue(StageIsOpenProperty);

    public static void SetStageIsOpen(DependencyObject element, bool? value) => element.SetValue(StageIsOpenProperty, value);

    public IEnumerable<SequenceStepEditorItem>? EditorSteps
    {
        get => (IEnumerable<SequenceStepEditorItem>?)GetValue(EditorStepsProperty);
        set => SetValue(EditorStepsProperty, value);
    }

    public SequenceStepEditorItem? SelectedStep
    {
        get => (SequenceStepEditorItem?)GetValue(SelectedStepProperty);
        set => SetValue(SelectedStepProperty, value);
    }

    public ICommand? OpenStepInSequenceCommand
    {
        get => (ICommand?)GetValue(OpenStepInSequenceCommandProperty);
        set => SetValue(OpenStepInSequenceCommandProperty, value);
    }

    public SequenceEditorViewModel? DockEditor
    {
        get => (SequenceEditorViewModel?)GetValue(DockEditorProperty);
        set => SetValue(DockEditorProperty, value);
    }

    public bool DockOnRight
    {
        get => (bool)GetValue(DockOnRightProperty);
        set => SetValue(DockOnRightProperty, value);
    }

    public bool ShowTwoRowCards
    {
        get => (bool)GetValue(ShowTwoRowCardsProperty);
        set => SetValue(ShowTwoRowCardsProperty, value);
    }

    private double? _pendingHorizontalOffset;

    private void OnLanePreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (DockEditor is null || DockOnRight || DockEditor.QuickEdit.IsOpen ||
            Mouse.Captured is ComboBox { IsDropDownOpen: true } ||
            Keyboard.FocusedElement is ComboBox { IsDropDownOpen: true } ||
            LaneHorizontalScroll.ScrollableWidth <= 1 || e.Delta == 0 ||
            (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Windows)) != 0) return;

        for (var source = e.OriginalSource as DependencyObject; source is not null && source != LaneHorizontalScroll;
            source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source))
        {
            if (source is TextBoxBase or ComboBox or ListBox or DataGrid or ScrollBar or ScrollViewer) return;
        }

        e.Handled = true;
        if (_pendingHorizontalOffset is null)
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (_pendingHorizontalOffset is { } offset && IsLoaded && !DockOnRight)
                    LaneHorizontalScroll.ScrollToHorizontalOffset(offset);
                _pendingHorizontalOffset = null;
            });

        _pendingHorizontalOffset = Math.Clamp((_pendingHorizontalOffset ?? LaneHorizontalScroll.HorizontalOffset) - e.Delta,
            0, LaneHorizontalScroll.ScrollableWidth);
    }

    private bool ConfirmOpenFullFlow(string message)
    {
        if (Window.GetWindow(this) is not { } owner) return false;
        return WpfMessageDialog.Show(owner, new WpfMessageDialogOptions
        {
            Title = OpenVisionLanguageService.Tr("스텝 흐름도로 다 그리지 못함"),
            Message = message,
            DefaultResult = WpfMessageDialogResult.Yes,
            PrimaryButtonText = OpenVisionLanguageService.Tr("스텝 흐름도에서 열기"),
            SecondaryButtonText = OpenVisionLanguageService.Tr("닫기")
        }) == WpfMessageDialogResult.Yes;
    }

    private void OnStepCardMouseUp(object sender, MouseButtonEventArgs e)
    {
        // The title and quick-edit buttons each own their Click.
        for (var source = e.OriginalSource as DependencyObject; source is Visual && !ReferenceEquals(source, sender); source = VisualTreeHelper.GetParent(source))
            if (source is ButtonBase) return;
        SelectCardStep(sender);
    }

    private void OnStepTitleClick(object sender, RoutedEventArgs e) => SelectCardStep(sender);

    private void OnStepTitleDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || ResolveCardStep(sender) is not { } step
            || OpenStepInSequenceCommand is not { } command || !command.CanExecute(step)) return;
        command.Execute(step);
        e.Handled = true;
    }

    private void SelectCardStep(object sender)
    {
        if (ResolveCardStep(sender) is { } step) SetCurrentValue(SelectedStepProperty, step);
    }

    private SequenceStepEditorItem? ResolveCardStep(object sender) => sender is FrameworkElement { DataContext: SequenceLaneStepItem item }
        ? EditorSteps?.FirstOrDefault(step => string.Equals(step.Id, item.StepId, StringComparison.Ordinal))
        : null;

    // (스텝 Id, 부분: card · in · out · ok · ng) -> 그 부분의 요소. DataTemplate 안 요소라 이름으로 찾을 수 없어 Loaded 때 스스로 등록한다.
    private readonly Dictionary<(string Id, string Role), FrameworkElement> _wireParts = new();
    private string _wireSignature = string.Empty;
    private bool _wiresQueued;

    private static SolidColorBrush Frozen(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    private static readonly Brush NextBrush = Frozen("#9ab3c3"), OkBrush = Frozen("#75ac98"), NgBrush = Frozen("#ce9aa4"), DotBrush = Frozen("#8baabb"), EndTextBrush = Frozen("#59636e"), AlarmBrush = Frozen("#c47b4b");

    // 알람 간선의 점선: 시안은 화면 4px · 3px이고 WPF 점선 단위는 StrokeThickness(1.4) 배수라 나눠 준다.
    private static readonly DoubleCollection AlarmDashes = new() { 4 / 1.4, 3 / 1.4 };

    // Loaded/Unloaded는 자식 것도 위로 올라오므로 자기 자신의 이벤트만 본다.
    private void OnBoardLoaded(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, this)) return;
        LayoutUpdated -= OnBoardLayoutUpdated;
        LayoutUpdated += OnBoardLayoutUpdated;
        QueueWires();
    }

    private void OnBoardUnloaded(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, this)) return;
        LayoutUpdated -= OnBoardLayoutUpdated;
    }

    private void OnBoardLayoutUpdated(object? sender, EventArgs e) => QueueWires();

    private void OnWirePartLoaded(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, sender)) return;
        if (sender is FrameworkElement { DataContext: SequenceLaneStepItem item, Tag: string role } part) _wireParts[(item.StepId, role)] = part;
        QueueWires();
    }

    private void OnWirePartUnloaded(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, sender)) return;
        foreach (var pair in _wireParts.Where(pair => ReferenceEquals(pair.Value, sender)).ToList()) _wireParts.Remove(pair.Key);
        QueueWires();
    }

    // 그리기는 레이아웃 이벤트 안이 아니라 레이아웃이 끝난 뒤(Background)에 한 번 한다. 다시 그려 레이아웃이 한 번 더 돌아도 서명이 같으면 멈춘다.
    private void QueueWires()
    {
        if (_wiresQueued) return;
        _wiresQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _wiresQueued = false;
            UpdateWires();
        });
    }

    // 접힌 단계의 capsule. 접힌 단계는 카드 목록이 Collapsed라 카드가 보이지 않으므로 스텝 Id로 이 사각형을 찾는다.
    private readonly HashSet<FrameworkElement> _capsules = new();

    private void OnStageCapsuleLoaded(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, sender)) return;
        if (sender is FrameworkElement capsule) _capsules.Add(capsule);
        QueueWires();
    }

    private void OnStageCapsuleUnloaded(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, sender)) return;
        if (sender is FrameworkElement capsule) _capsules.Remove(capsule);
        QueueWires();
    }

    // 단계 머리 누름. 단추(chevron)는 Click에서 Handled라 여기로 오지 않는다. 접기/펴기 뒤 레이아웃이 바뀌면 LayoutUpdated가 연결선을 다시 그린다.
    private void OnStageHeaderClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SequenceDockStageItem stage } && DataContext is DockSequenceLaneViewModel viewModel) viewModel.ToggleStageCommand.Execute(stage);
    }

    // R47: hold the rendered width while the new content is measured, so the next rendered frame cannot jump to the end before the clock starts.
    private static void OnStageIsOpenChanged(DependencyObject element, DependencyPropertyChangedEventArgs e)
    {
        if (element is not Border { IsLoaded: true, IsVisible: true } card || e.OldValue is not bool || e.NewValue is not bool) return;
        var from = card.ActualWidth;
        var opacity = card.GetValue(StageMotionTokenProperty) is null ? 0.8 : card.Opacity;
        card.BeginAnimation(WidthProperty, null);
        card.BeginAnimation(OpacityProperty, null);
        if (from <= 0 || OvlMotion.IsReduced)
        {
            RestoreNaturalSize();
            return;
        }

        var token = new object();
        card.SetValue(StageMotionTokenProperty, token);
        card.ClipToBounds = true;
        card.Width = from;
        card.Opacity = opacity;
        card.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (!ReferenceEquals(card.GetValue(StageMotionTokenProperty), token)) return;
            if (!card.IsVisible || OvlMotion.IsReduced || card.Child is not UIElement content)
            {
                RestoreNaturalSize();
                return;
            }

            content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var to = Math.Max(card.MinWidth, content.DesiredSize.Width + card.Padding.Left + card.Padding.Right
                + card.BorderThickness.Left + card.BorderThickness.Right);
            if (Math.Abs(to - from) <= 1)
            {
                RestoreNaturalSize();
                return;
            }

            var (duration, spline) = OvlMotion.Timing(card, "Ovl.Motion.Ms220", "Ovl.Ease.r47-dock", 220, new KeySpline(0.16, 1, 0.3, 1));
            var width = Transition(from, to);
            width.Completed += (_, _) =>
            {
                if (ReferenceEquals(card.GetValue(StageMotionTokenProperty), token))
                    RestoreNaturalSize();
            };
            card.BeginAnimation(WidthProperty, width);
            card.BeginAnimation(OpacityProperty, Transition(opacity, 1));

            DoubleAnimationUsingKeyFrames Transition(double start, double end)
            {
                var timeline = new DoubleAnimationUsingKeyFrames { Duration = duration };
                timeline.KeyFrames.Add(new LinearDoubleKeyFrame(start, KeyTime.FromPercent(0)));
                timeline.KeyFrames.Add(new SplineDoubleKeyFrame(end, KeyTime.FromPercent(1), spline));
                return timeline;
            }
        });

        void RestoreNaturalSize()
        {
            card.ClearValue(StageMotionTokenProperty);
            card.BeginAnimation(WidthProperty, null);
            card.BeginAnimation(OpacityProperty, null);
            card.ClearValue(WidthProperty);
            card.ClearValue(OpacityProperty);
            card.ClearValue(ClipToBoundsProperty);
        }
    }

    private bool TryRect(string id, string role, out Rect rect)
    {
        rect = Rect.Empty;
        if (!_wireParts.TryGetValue((id, role), out var part)) return false;
        return TryBoardRect(part, out rect);
    }

    private bool TryBoardRect(FrameworkElement part, out Rect rect)
    {
        rect = Rect.Empty;
        if (!part.IsVisible || part.ActualWidth <= 0) return false;
        try
        {
            rect = part.TransformToAncestor(LaneBoardContent).TransformBounds(new Rect(0, 0, part.ActualWidth, part.ActualHeight));
            return true;
        }
        catch (InvalidOperationException) // 보드 밖으로 빠진 요소
        {
            return false;
        }
    }

    // 보이는 capsule(= 접힌 단계)마다 그 단계 스텝 Id -> (단계, capsule 사각형, 스텝).
    private Dictionary<string, (SequenceDockStageItem Stage, Rect Rect, SequenceLaneStepItem Step)> CollapsedSteps()
    {
        var map = new Dictionary<string, (SequenceDockStageItem, Rect, SequenceLaneStepItem)>();
        foreach (var capsule in _capsules)
        {
            if (capsule.DataContext is not SequenceDockStageItem stage || !TryBoardRect(capsule, out var rect)) continue;
            foreach (var step in stage.Columns.SelectMany(column => column)) map[step.StepId] = (stage, rect, step);
        }

        return map;
    }

    private bool TryCenter(string id, string role, out Point center)
    {
        center = default;
        if (!TryRect(id, role, out var rect)) return false;
        center = new Point(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2);
        return true;
    }

    private static string F(double value) => value.ToString("0.0", CultureInfo.InvariantCulture);

    // 명세 4절: 가로는 3차 베지어(bend = max(24, min(180, |dx| x 0.5))), 같은 열 아래로 이어지는 다음 선은 카드 아래 가운데 -> 위 가운데 세로 베지어(bend = min(160, dy / 2)) + 끝점 작은 원 2개.
    private void UpdateWires()
    {
        if (!LaneBoardContent.IsLoaded) return;
        var endText = OpenVisionLanguageService.Tr("종료");
        var drawings = new List<(string Data, Brush Brush, Point[] Dots, Point? EndLabel, bool Dashed)>();
        // 접힌 단계의 스텝은 카드 대신 capsule 사각형이 선의 끝점이다(시작은 오른쪽 변, 도착은 왼쪽 변 가운데). 같은 접힌 단계 안 선은 그리지 않고, 같은 단계에서 나가는 같은 모양의 선은 한 번만 그린다.
        var collapsed = CollapsedSteps();
        var seen = new HashSet<string>();
        var items = _wireParts.Where(pair => pair.Key.Role == "card" && pair.Value.IsVisible).Select(pair => pair.Value.DataContext).OfType<SequenceLaneStepItem>()
            .Where(item => !collapsed.ContainsKey(item.StepId)).Concat(collapsed.Values.Select(entry => entry.Step)).OrderBy(item => item.Number);
        foreach (var item in items)
        {
            var hasSource = collapsed.TryGetValue(item.StepId, out var source);
            foreach (var edge in item.Edges)
            {
                var alarm = edge.Kind == "alarm";
                Point a;
                if (hasSource) a = new Point(source.Rect.Right, source.Rect.Top + source.Rect.Height / 2);
                else if (alarm)
                {
                    // 알람 선은 출력 점(out)이 아니라 카드 오른쪽 변 가운데에서 시작한다.
                    if (!TryRect(item.StepId, "card", out var cardRect)) continue;
                    a = new Point(cardRect.Right, cardRect.Top + cardRect.Height / 2);
                }
                else if (!TryCenter(item.StepId, edge.Port, out a)) continue;

                var brush = alarm ? AlarmBrush : edge.Kind switch { "ok" => OkBrush, "ng" or "failure" => NgBrush, _ => NextBrush };
                if (edge.ToEnd || edge.IsMissing)
                {
                    var end = new Point(a.X + 32, a.Y); // 대상이 없으면 (a.x+32, a.y)
                    var endData = $"M {F(a.X)} {F(a.Y)} C {F(a.X + 24)} {F(a.Y)}, {F(end.X - 24)} {F(end.Y)}, {F(end.X)} {F(end.Y)}";
                    if (hasSource && !seen.Add(endData + edge.Kind)) continue;
                    drawings.Add((endData, brush, [], edge.IsMissing ? null : end, alarm));
                    continue;
                }

                Rect from, to;
                Point b;
                var hasTarget = collapsed.TryGetValue(edge.TargetId, out var target);
                if (hasSource && hasTarget && ReferenceEquals(source.Stage, target.Stage)) continue;
                if (hasSource) from = source.Rect;
                else if (!TryRect(item.StepId, "card", out from)) continue;
                if (hasTarget)
                {
                    to = target.Rect;
                    b = new Point(to.Left, to.Top + to.Height / 2);
                }
                else if (!TryRect(edge.TargetId, "card", out to) || !TryCenter(edge.TargetId, "in", out b)) continue;

                if (edge.Kind == "next" && Math.Abs(from.Left - to.Left) < 24 && to.Top > from.Top)
                {
                    Point top = new(from.Left + from.Width / 2, from.Bottom), bottom = new(to.Left + to.Width / 2, to.Top);
                    var bend = Math.Min(160, (bottom.Y - top.Y) / 2);
                    var verticalData = $"M {F(top.X)} {F(top.Y)} C {F(top.X)} {F(top.Y + bend)}, {F(bottom.X)} {F(bottom.Y - bend)}, {F(bottom.X)} {F(bottom.Y)}";
                    if ((hasSource || hasTarget) && !seen.Add(verticalData + edge.Kind)) continue;
                    drawings.Add((verticalData, brush, [top, bottom], null, false));
                    continue;
                }

                var dx = Math.Max(24, Math.Min(180, Math.Abs(b.X - a.X) * 0.5));
                var data = $"M {F(a.X)} {F(a.Y)} C {F(a.X + dx)} {F(a.Y)}, {F(b.X - dx)} {F(b.Y)}, {F(b.X)} {F(b.Y)}";
                if ((hasSource || hasTarget) && !seen.Add(data + edge.Kind)) continue;
                drawings.Add((data, brush, [], null, alarm));
            }
        }

        var signature = endText + string.Join("|", drawings.Select(d => d.Data + (d.EndLabel is null ? "" : "E") + (d.Dashed ? "D" : "")));
        if (signature == _wireSignature) return;
        _wireSignature = signature;

        LaneBoardWires.Children.Clear();
        foreach (var (data, brush, dots, endLabel, dashed) in drawings)
        {
            var path = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(data),
                Stroke = brush,
                StrokeThickness = 1.4,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                IsHitTestVisible = false
            };
            if (dashed)
            {
                path.StrokeDashArray = AlarmDashes;
                path.StrokeDashCap = PenLineCap.Flat;
            }

            LaneBoardWires.Children.Add(path);
            foreach (var dot in dots)
            {
                var circle = new Ellipse { Width = 6.2, Height = 6.2, Stroke = DotBrush, StrokeThickness = 1.2, IsHitTestVisible = false };
                circle.SetResourceReference(Shape.FillProperty, "Ovl.n0");
                Canvas.SetLeft(circle, dot.X - 3.1);
                Canvas.SetTop(circle, dot.Y - 3.1);
                LaneBoardWires.Children.Add(circle);
            }

            if (endLabel is not { } label) continue;
            var text = new TextBlock { Text = endText, FontSize = 11, Foreground = EndTextBrush, IsHitTestVisible = false };
            Canvas.SetLeft(text, label.X - 3); // SVG 글자 위치 (b.x - 3, b.y - 5)는 글자 밑줄 기준이라 위쪽 칸은 글자 높이만큼 올린다.
            Canvas.SetTop(text, label.Y - 17);
            LaneBoardWires.Children.Add(text);
        }
    }

    private Button? _editInvoker;

    // ✎ 단추의 Click은 Command보다 먼저 와서 여기서 팝업 위치를 정한다: 마우스면 포인터 자리, 키보드면 그 단추 아래.
    private void OnEditStepClick(object sender, RoutedEventArgs e)
    {
        _editInvoker = sender as Button;
        bool byKeyboard = InputManager.Current.MostRecentInputDevice is KeyboardDevice;
        StepQuickEditPopup.PlacementTarget = byKeyboard ? _editInvoker : null;
        StepQuickEditPopup.Placement = byKeyboard ? PlacementMode.Bottom : PlacementMode.MousePoint;
    }

    // 취소 · 적용 · Esc로 닫히면 ✎ 단추로 포커스를 돌려준다. 바깥의 다른 컨트롤을 눌러 닫혔으면(포커스가 이미 거기 있으면) 빼앗지 않는다.
    private void OnStepQuickEditClosed(object? sender, EventArgs e)
    {
        if (_editInvoker is not { IsLoaded: true, IsVisible: true } invoker) return;
        if (Keyboard.FocusedElement is Visual focused && !StepQuickEditPanel.IsAncestorOf(focused)) return;
        invoker.Focus();
    }

    // 팝업이 열리면 값 입력칸에 포커스를 주고 전체 선택한다. Popup 안 요소는 레이아웃이 끝난 뒤에야 포커스를 받는다.
    private void OnStepQuickEditOpened(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            StepQuickEditValueBox.Focus();
            StepQuickEditValueBox.SelectAll();
        }, System.Windows.Threading.DispatcherPriority.Input);
    }
}
