using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Sequence;

public partial class SequenceTaskOverviewView : UserControl, ISequenceFlowView
{
    private sealed record FlowPan(MouseButton Button, Point Start, Vector Scroll, Vector Translation);
    private FlowPan? _flowPan;

    private void OnFlowPanDown(object sender, MouseButtonEventArgs args)
    {
        if (_flowPan is not null || Mouse.Captured is not null ||
            args.ChangedButton is not (MouseButton.Left or MouseButton.Middle)) return;

        for (var source = args.OriginalSource as DependencyObject; source is not null && source != FlowViewport;
            source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source))
        {
            if (source is System.Windows.Controls.Primitives.ScrollBar ||
                (args.ChangedButton == MouseButton.Left && source is
                    (Border { Name: "FlowNodeCard" } or System.Windows.Controls.Primitives.ButtonBase or
                    System.Windows.Controls.Primitives.TextBoxBase or System.Windows.Controls.Primitives.Selector or
                    System.Windows.Documents.Hyperlink))) return;
        }

        if (!FlowViewport.CaptureMouse()) return;
        NoteUserFlowScroll();
        _flowPan = new FlowPan(args.ChangedButton, args.GetPosition(FlowViewport),
            new Vector(FlowViewport.HorizontalOffset, FlowViewport.VerticalOffset),
            new Vector(FlowTranslation.X, FlowTranslation.Y));
        Focus();
        args.Handled = true;
    }

    private void OnFlowPanMove(object sender, MouseEventArgs args)
    {
        if (_flowPan is not { } pan) return;
        if ((pan.Button == MouseButton.Left ? args.LeftButton : args.MiddleButton) != MouseButtonState.Pressed)
        {
            EndFlowPan();
            return;
        }

        Vector delta = args.GetPosition(FlowViewport) - pan.Start;
        if (FlowViewport.ScrollableWidth > 0) FlowViewport.ScrollToHorizontalOffset(pan.Scroll.X - delta.X);
        else FlowTranslation.X = pan.Translation.X + delta.X;
        if (FlowViewport.ScrollableHeight > 0) FlowViewport.ScrollToVerticalOffset(pan.Scroll.Y - delta.Y);
        else FlowTranslation.Y = pan.Translation.Y + delta.Y;
        args.Handled = true;
    }

    private void OnFlowPanUp(object sender, MouseButtonEventArgs args)
    {
        if (_flowPan?.Button != args.ChangedButton) return;
        EndFlowPan();
        args.Handled = true;
    }

    private void OnFlowPanLostCapture(object sender, MouseEventArgs args)
    {
        if (!FlowViewport.IsMouseCaptured) _flowPan = null;
    }

    private void EndFlowPan()
    {
        _flowPan = null;
        if (FlowViewport.IsMouseCaptured) FlowViewport.ReleaseMouseCapture();
    }

    internal void ResetFlowPan()
    {
        EndFlowPan();
        FlowTranslation.X = FlowTranslation.Y = 0;
        FlowViewport.ScrollToHorizontalOffset(0);
        FlowViewport.ScrollToVerticalOffset(0);
    }

    private void OnFlowPreviewMouseWheel(object sender, MouseWheelEventArgs args)
    {
        NoteUserFlowScroll();
        // 시안 v24(사용자 2026-12-04 "흐름도 내에서 마우스 휠로 ZOOM IN/OUT"): 휠만 돌려도 커서 위치를 중심으로 확대 · 축소한다.
        // Ctrl+휠도 그대로 되고, Shift+휠은 스크롤로 남긴다. 화면 이동은 빈 곳을 끌어서 한다.
        if (DataContext is not SequenceEditorViewModel editor || (Keyboard.Modifiers & ModifierKeys.Shift) != 0 || args.Delta == 0) return;

        for (var source = args.OriginalSource as DependencyObject; source is not null && source != FlowViewport;
            source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source))
        {
            if (source is TextBoxBase or ComboBox or ListBox or DataGrid or ScrollBar or ScrollViewer) return;
        }

        args.Handled = true;
        string direction = args.Delta > 0 ? "+" : "-";
        if (!editor.ChangeFlowZoomCommand.CanExecute(direction)) return;

        var anchor = args.GetPosition(FlowCanvas);
        var pointer = args.GetPosition(FlowViewport);
        editor.ChangeFlowZoomCommand.Execute(direction);
        FlowViewport.UpdateLayout();
        Vector drift = FlowCanvas.TranslatePoint(anchor, FlowViewport) - pointer;
        double desiredX = FlowViewport.HorizontalOffset + drift.X;
        double desiredY = FlowViewport.VerticalOffset + drift.Y;
        double x = Math.Clamp(desiredX, 0, FlowViewport.ScrollableWidth);
        double y = Math.Clamp(desiredY, 0, FlowViewport.ScrollableHeight);
        FlowViewport.ScrollToHorizontalOffset(x);
        FlowViewport.ScrollToVerticalOffset(y);
        FlowTranslation.X += x - desiredX;
        FlowTranslation.Y += y - desiredY;
    }

    public static readonly DependencyProperty LaneWidthProperty = DependencyProperty.Register(nameof(LaneWidth), typeof(double), typeof(SequenceTaskOverviewView), new PropertyMetadata(1000d));
    private readonly Dictionary<Grid, LaneLayout?> _laneLayouts = new();
    private int _cardMembershipVersion;

    private sealed class LaneLayout(SequenceTaskLaneViewModel lane, Border[] cards, int membershipVersion)
    {
        public SequenceTaskLaneViewModel Lane { get; } = lane;
        public Border[] Cards { get; } = cards;
        public int MembershipVersion { get; } = membershipVersion;
        public LaneGeometry? Drawn { get; set; }
    }

    private sealed record LaneGeometry(double Width, double SurfaceWidth, bool SideBySide,
        DpiScale Dpi, Rect End, CardGeometry[] Cards, IReadOnlyDictionary<SequenceTaskRoute, BranchPortGeometry> BranchPorts);

    private readonly record struct BranchPortGeometry(Button Button, double CenterY);

    private readonly record struct CardGeometry(Rect Bounds, IReadOnlyList<SequenceTaskRoute> Routes, bool Selected);
    private readonly HashSet<Border> _selectedCards = new();

    public SequenceTaskOverviewView()
    {
        Actions = new SequenceFlowActions(
            editor => View.Dialogs.SequenceCycleDraftDialog.Open(Window.GetWindow(this), editor),
            model => new SequenceStepDetailDialog { Owner = Window.GetWindow(this), DataContext = model }.ShowDialog());
        InitializeComponent();
        // 스크롤 막대(끌기 · 화살표 · 빈 곳 누르기)로 옮긴 것도 사용자 스크롤로 보고 실행 중 카드 따라가기를 잠시 멈춘다.
        FlowViewport.AddHandler(ScrollBar.ScrollEvent, new ScrollEventHandler((_, _) => NoteUserFlowScroll()));
        DataContextChanged += (_, args) =>
        {
            if (IsLoaded) AttachFlow(args.NewValue as SequenceEditorViewModel);
        };
        Loaded += (_, _) =>
        {
            AttachFlow(DataContext as SequenceEditorViewModel);
            OpenVisionLab.MachineStudio.Theme.OvlMotion.PreferenceChanged -= OnMotionPreferenceChanged;
            OpenVisionLab.MachineStudio.Theme.OvlMotion.PreferenceChanged += OnMotionPreferenceChanged;
            if (_ownerWindow is not null) _ownerWindow.SizeChanged -= UpdateCompactWidth;
            _ownerWindow = Window.GetWindow(this);
            if (_ownerWindow is not null)
            {
                _ownerWindow.SizeChanged += UpdateCompactWidth;
                UpdateCompactWidth(null, null);
            }
        };
        Unloaded += (_, _) =>
        {
            AttachFlow(null);
            OpenVisionLab.MachineStudio.Theme.OvlMotion.PreferenceChanged -= OnMotionPreferenceChanged;
            if (_ownerWindow is not null) _ownerWindow.SizeChanged -= UpdateCompactWidth;
            _ownerWindow = null;
        };
    }

    private Window? _ownerWindow;
    private SequenceEditorViewModel? _attachedEditor;
    public SequenceFlowActions Actions { get; }

    private void AttachFlow(SequenceEditorViewModel? editor)
    {
        if (ReferenceEquals(_attachedEditor, editor)) return;
        if (_attachedEditor is not null)
        {
            _attachedEditor.StepInsertRequested -= OnStepInsertRequested;
            _attachedEditor.BranchExitRevealRequested -= OnBranchExitRevealRequested;
        }
        _attachedEditor = editor;
        Actions.AttachEditor(editor);
        if (editor is null) return;
        editor.StepInsertRequested += OnStepInsertRequested;
        editor.BranchExitRevealRequested += OnBranchExitRevealRequested;
    }

    // 같은 배출 스텝을 다시 찾을 때는 선택 알림이 없으므로 이미 선택된 카드도 화면에 돌려놓는다.
    private void OnBranchExitRevealRequested(object? sender, EventArgs e)
    {
        if (IsVisible && _selectedCards.FirstOrDefault(candidate => candidate.IsVisible && candidate.Tag is true) is { } card)
            RevealCard(card);
    }

    // spec5:876 "장치 → 동작 · 여기에 스텝 추가". 창 소유자가 없으면(화면에 올리기 전) 열지 않는다.
    // 흐름도 · 스텝 표의 두 보기가 같은 요청을 받으므로 요청을 먼저 가져간 보기 하나만 연다(SequenceEditorViewModel.ClaimStepInsertRequest).
    private void OnStepInsertRequested(object? sender, SequenceStepEditorItem? anchor)
    {
        if (sender is not SequenceEditorViewModel editor || Window.GetWindow(this) is not { } owner) return;
        var insertedStep = SequenceFlowActions.ShowInsert(editor, anchor, owner.DataContext as MainViewModel,
            SequenceStepInsertPopup.ActivateIfOpen, model => Modules.SequenceEditing.SequenceEditingModule.ShowInsertPopup(owner, model));
        // 시간 대기(1 s) · 반복(2회)은 정해진 값으로 들어가므로, 넣은 직후 그 카드의 편집 칸을 열어 값을 바로 고치게 한다(역할 실습 R1).
        if (insertedStep is { } stepId)
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() => OpenEditorForInsertedStep(owner, editor, stepId)));
    }

    // 보이는 흐름도 보기에서 그 스텝 카드를 찾아 편집 칸을 연다. 흐름도가 보이지 않으면(스텝 표 탭 등) 새 스텝이 선택된 채로 둔다.
    private static void OpenEditorForInsertedStep(Window owner, SequenceEditorViewModel editor, string stepId)
    {
        if (editor.SelectedStep?.Id != stepId) return;
        var view = Descendants(owner).OfType<SequenceTaskOverviewView>().FirstOrDefault(candidate => candidate.IsVisible && ReferenceEquals(candidate.DataContext, editor));
        if (view is null) return;
        view.UpdateLayout();
        var card = FindLaneCards(view).FirstOrDefault(candidate => candidate.IsVisible
            && candidate.DataContext is SequenceTaskGroupViewModel group && group.Steps.Any(step => step.Id == stepId));
        if (card is null) return;
        card.BringIntoView();
        view.UpdateLayout();
        view.OpenStepEditor(card, card);
    }

    // 창 폭 1100 px 이하는 빠른 작업 단추 줄이 항상 보인다(spec5 R5ZJ0).
    public static readonly DependencyProperty IsCompactWidthProperty = DependencyProperty.Register(nameof(IsCompactWidth), typeof(bool), typeof(SequenceTaskOverviewView), new PropertyMetadata(false));
    public bool IsCompactWidth { get => (bool)GetValue(IsCompactWidthProperty); private set => SetValue(IsCompactWidthProperty, value); }

    private void UpdateCompactWidth(object? sender, EventArgs? args)
    {
        if (Window.GetWindow(this) is { } window) IsCompactWidth = window.ActualWidth > 0 && window.ActualWidth <= 1100;
    }

    public double LaneWidth { get => (double)GetValue(LaneWidthProperty); private set => SetValue(LaneWidthProperty, value); }

    private void OnLaneLoaded(object sender, RoutedEventArgs args)
    {
        _laneLayouts.TryAdd((Grid)sender, null);
        UpdateLane((Grid)sender);
    }

    private void OnFlowLayoutUpdated(object? sender, EventArgs args)
    {
        foreach (var surface in _laneLayouts.Keys.ToArray()) UpdateLane(surface);
    }

    private void OnLaneUnloaded(object sender, RoutedEventArgs args)
    {
        _laneLayouts.Remove((Grid)sender);
        _selectedCards.RemoveWhere(card => !card.IsLoaded);
    }

    private void OnCardSelectionUpdated(object sender, DataTransferEventArgs args)
    {
        if (sender is not Border card || args.Property != TagProperty) return;
        if (card.Tag is not true) { _selectedCards.Remove(card); return; }
        if (!_selectedCards.Add(card)) return;
        RevealCard(card);
    }

    private void OnCardLoaded(object sender, RoutedEventArgs args)
    {
        if (sender is Border card)
        {
            _cardMembershipVersion++;
            WatchCardAlarm(card);
            SpawnIfNew(card);
            // 다시 올린 카드(검색 · 접기 · 레인 전환)가 이미 실행 중이면 맥박을 이어서 보인다. 이미 실행 중이던 카드라 따라가기는 하지 않는다.
            if (card.DataContext is SequenceTaskGroupViewModel { IsExecuting: true }) SetExecutingPulse(card, true);
        }
        if (sender is Border { Tag: true } selected) RevealCard(selected);
    }

    private void OnCardUnloaded(object sender, RoutedEventArgs args)
    {
        _cardMembershipVersion++;
        var card = (Border)sender;
        _selectedCards.Remove(card);
        if (_alarmCards.Remove(card, out var watch)) watch.Group.PropertyChanged -= watch.Handler;
        SetExecutingPulse(card, false);
    }

    // 시안 r85Shake: 카드가 알람이 되는 순간 한 번만 흔든다. 알람이 계속되는 동안은 다시 흔들지 않고, 알람이 풀리면 다음 알람을 위해 표시를 지운다.
    // 카드를 올릴 때 이미 알람이면 이미 흔든 것으로 본다(다시 올린 카드가 흔들리지 않게). Group.Refresh가 string.Empty로 알리므로 빈 이름도 받는다.
    private sealed class CardAlarmWatch(SequenceTaskGroupViewModel group)
    {
        public SequenceTaskGroupViewModel Group { get; } = group;
        public PropertyChangedEventHandler Handler { get; set; } = null!;
        public bool Shaken { get; set; } = group.IsAlarm;
        public bool Executing { get; set; } = group.IsExecuting;
    }

    private readonly Dictionary<Border, CardAlarmWatch> _alarmCards = new();

    private void WatchCardAlarm(Border card)
    {
        if (card.DataContext is not SequenceTaskGroupViewModel group || _alarmCards.ContainsKey(card)) return;
        var watch = new CardAlarmWatch(group);
        watch.Handler = (_, e) =>
        {
            if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(SequenceTaskGroupViewModel.IsExecuting)) OnExecutingChanged(card, watch);
            if (!string.IsNullOrEmpty(e.PropertyName) && e.PropertyName != nameof(SequenceTaskGroupViewModel.IsAlarm)) return;
            if (!watch.Group.IsAlarm) { watch.Shaken = false; return; }
            if (watch.Shaken) return;
            watch.Shaken = true;
            OpenVisionLab.MachineStudio.Theme.OvlMotion.Play(card, "r85Shake");
        };
        group.PropertyChanged += watch.Handler;
        _alarmCards[card] = watch;
    }

    // 시안 r48 observed 배선: 실행이 한 카드에서 다음 카드로 옮겨 가는 순간 둘을 잇는 선을 teal 점선으로 바꾸고 420ms 번쩍인다(r48-wire-flash).
    // 이전 실행 카드를 알 수 있을 때만(시안도 old가 있을 때만) 한다. 시안의 같은 run · 사이클 조건은 카드가 사이클 번호를 몰라,
    // 실행 중인 카드가 하나도 없게 되면(런 종료 · 사이클 끝) 이전 카드 기억을 지워 다음 사이클 첫 카드가 깜빡이지 않게 근사한다.
    private readonly Dictionary<SequenceTaskLaneViewModel, SequenceTaskGroupViewModel> _lastExecuted = new();

    private void OnExecutingChanged(Border card, CardAlarmWatch watch)
    {
        bool executing = watch.Group.IsExecuting;
        if (executing == watch.Executing) return;
        watch.Executing = executing;
        SetExecutingPulse(card, executing);
        if (executing) FollowExecutingCard(card);
        if (!executing)
        {
            // 다음 카드의 IsExecuting이 같은 턴에 켜지므로 유휴 시점에 아무 카드도 실행 중이 아닐 때만 지운다.
            if (FindLaneSurface(card) is { DataContext: SequenceTaskLaneViewModel idleLane })
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, new Action(() => { if (!idleLane.Groups.Any(group => group.IsExecuting)) _lastExecuted.Remove(idleLane); }));
            return;
        }
        if (FindLaneSurface(card) is not { DataContext: SequenceTaskLaneViewModel lane } surface) return;
        _lastExecuted.TryGetValue(lane, out var previous);
        _lastExecuted[lane] = watch.Group;
        if (previous is null || ReferenceEquals(previous, watch.Group)) return;
        foreach (var wire in Descendants(surface).OfType<Polyline>().Where(line => line.Tag is SequenceTaskRoute route && ReferenceEquals(route.Target, watch.Group) && previous.Steps.Contains(route.Source)))
        {
            wire.SetResourceReference(Shape.StrokeProperty, "Ovl.teal-700");
            wire.StrokeThickness = 2;
            wire.StrokeDashArray = new DoubleCollection { 3, 2 };
            OpenVisionLab.MachineStudio.Theme.OvlMotion.Play(wire, "r48-wire-flash");
        }
    }

    // 설정 변경을 받은 스레드에서 올 수 있어 자기 스레드가 아니면 Dispatcher로 넘긴다. 실행 중인 카드만 다시 맞추고 진행 상태 값은 건드리지 않는다.
    private void OnMotionPreferenceChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.CheckAccess()) ReapplyExecutingPulses();
        else _ = Dispatcher.InvokeAsync(ReapplyExecutingPulses);
    }

    private void ReapplyExecutingPulses()
    {
        foreach (var (card, watch) in _alarmCards.ToArray())
            if (watch.Group.IsExecuting) SetExecutingPulse(card, true);
    }

    // 시안 v21 r91: 실행 중 카드는 떠올랐다 내려오고(r91ExecFloat) 바깥으로 띠가 퍼진다(r91ExecRing). 동작 줄이기면 움직이지 않고 2px 띠만 고정한다.
    // 실행이 다음 카드로 넘어가거나 끝나면 둘 다 멈추고 템플릿 값(띠 숨김)으로 돌린다. 알람 흔들림(r85Shake)은 이 뒤에 같은 처리기에서 재생된다.
    private static void SetExecutingPulse(Border card, bool executing)
    {
        var ring = Descendants(card).OfType<Border>().FirstOrDefault(border => border.Name == "ExecPulseRing");
        if (!executing)
        {
            OpenVisionLab.MachineStudio.Theme.OvlMotion.Stop(card);
            if (ring is null) return;
            OpenVisionLab.MachineStudio.Theme.OvlMotion.Stop(ring);
            ring.ClearValue(Border.BorderThicknessProperty);
            ring.ClearValue(MarginProperty);
            ring.ClearValue(OpacityProperty);
            return;
        }
        if (OpenVisionLab.MachineStudio.Theme.OvlMotion.IsReduced)
        {
            // 전환 시점에 돌고 있던 떠오름 · 띠 애니메이션을 떼고, 켠 채로 시작한 실행과 같은 고정 상태로 둔다.
            OpenVisionLab.MachineStudio.Theme.OvlMotion.Stop(card);
            if (ring is null) return;
            OpenVisionLab.MachineStudio.Theme.OvlMotion.Stop(ring);
            ring.BorderThickness = new Thickness(2);
            ring.Margin = new Thickness(-3);
            ring.Opacity = 1;
            return;
        }
        OpenVisionLab.MachineStudio.Theme.OvlMotion.Play(card, "r91ExecFloat");
        if (ring is not null) OpenVisionLab.MachineStudio.Theme.OvlMotion.Play(ring, "r91ExecRing");
    }

    // 시안 v21: 실행 중 카드가 흐름도 밖으로 나가면 보이는 곳까지만 옮긴다(scrollIntoView nearest, 가장자리 12px 여유).
    // 사용자가 4초 안에 휠 · 스크롤 막대 · 끌기로 직접 옮겼으면 그 화면을 존중해 따라가지 않는다.
    private const long FollowPauseAfterUserScrollMs = 4000;
    private long _userFlowScrollAt = long.MinValue / 2;

    private void NoteUserFlowScroll() => _userFlowScrollAt = Environment.TickCount64;

    private void FollowExecutingCard(Border card)
    {
        if (Environment.TickCount64 - _userFlowScrollAt < FollowPauseAfterUserScrollMs) return;
        Dispatcher.InvokeAsync(() =>
        {
            if (!card.IsLoaded || !card.IsVisible) return;
            if (Descendants(FlowViewport).OfType<ScrollContentPresenter>().FirstOrDefault(part => ReferenceEquals(part.TemplatedParent, FlowViewport)) is not { } viewport
                || !viewport.IsAncestorOf(card)) return;
            Rect bounds = card.TransformToAncestor(viewport).TransformBounds(new Rect(card.RenderSize));
            bounds.Inflate(12, 12);
            static double Nearest(double start, double end, double extent) =>
                start < 0 ? start : end > extent ? Math.Min(end - extent, start) : 0;
            double dx = Nearest(bounds.Left, bounds.Right, viewport.ActualWidth);
            double dy = Nearest(bounds.Top, bounds.Bottom, viewport.ActualHeight);
            if (dx != 0) FlowViewport.ScrollToHorizontalOffset(Math.Clamp(FlowViewport.HorizontalOffset + dx, 0, FlowViewport.ScrollableWidth));
            if (dy != 0) FlowViewport.ScrollToVerticalOffset(Math.Clamp(FlowViewport.VerticalOffset + dy, 0, FlowViewport.ScrollableHeight));
        }, DispatcherPriority.ContextIdle);
    }

    private static Grid? FindLaneSurface(DependencyObject element)
    {
        for (var owner = VisualTreeHelper.GetParent(element); owner is not null; owner = VisualTreeHelper.GetParent(owner))
            if (owner is Grid { Name: "FlowLaneSurface" } surface) return surface;
        return null;
    }

    // 시안 r47SpawnMotion: 이미 보이던 스텝은 그대로 두고, 새로 생긴 스텝의 카드만 220ms 등장 연출(r47-spawn)을 한다.
    // 흐름도를 처음 올리거나 다른 시퀀스로 바꿀 때(기존 스텝과 겹치지 않음)는 기준만 새로 잡고 연출하지 않는다. 검색으로 줄었다 돌아온 스텝도 새 스텝이 아니다.
    private readonly Dictionary<string, HashSet<string>> _seenStepIds = new();
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<SequenceTaskLaneViewModel, HashSet<string>> _spawnIds = new();

    private HashSet<string> NewStepIds(SequenceTaskLaneViewModel lane)
    {
        if (_spawnIds.TryGetValue(lane, out var cached)) return cached;
        var ids = lane.Groups.SelectMany(group => group.Steps).Select(step => step.Id).ToHashSet();
        var added = new HashSet<string>();
        if (!_seenStepIds.TryGetValue(lane.Name, out var seen) || seen.Count == 0 || !seen.Overlaps(ids)) _seenStepIds[lane.Name] = ids;
        else
        {
            added.UnionWith(ids.Except(seen));
            seen.UnionWith(ids);
        }
        _spawnIds.Add(lane, added);
        return added;
    }

    private void SpawnIfNew(Border card)
    {
        if (card.DataContext is not SequenceTaskGroupViewModel group || FindLaneSurface(card)?.DataContext is not SequenceTaskLaneViewModel lane) return;
        if (!group.Steps.Any(step => NewStepIds(lane).Contains(step.Id))) return;
        Dispatcher.InvokeAsync(() => { if (card.IsLoaded) OpenVisionLab.MachineStudio.Theme.OvlMotion.Play(card, "r47-spawn"); }, DispatcherPriority.ContextIdle);
    }

    // 끌어서 순서 바꾸기(F5-12): 카드의 빈 자리에서 시작해 같은 작업 줄의 다른 카드 위에 놓는다. 단일 스텝 카드만 옮긴다.
    private Point? _dragStart;

    // Ctrl+A · Esc(입력란 밖): 다중 선택. 대화상자가 떠 있으면 셸이 먼저 막는다.
    private void OnFlowKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key == Key.Escape && _flowPan is not null)
        {
            EndFlowPan();
            args.Handled = true;
            return;
        }

        if (Keyboard.FocusedElement is TextBoxBase or ComboBox) return;
        bool handled = args.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None ? Actions.ClearSelection()
            : args.Key == Key.A && Keyboard.Modifiers == ModifierKeys.Control && Actions.SelectAll();
        if (handled) args.Handled = true;
    }

    private void OnCardMouseDown(object sender, MouseButtonEventArgs args)
    {
        _dragStart = null;
        // 수정자 클릭은 다중 선택(선택 규칙은 VM). 선택 대상이 아닌 카드는 보통 클릭으로 넘어간다.
        var modifiers = Keyboard.Modifiers;
        bool toggle = modifiers.HasFlag(ModifierKeys.Control) || modifiers.HasFlag(ModifierKeys.Windows);
        bool range = modifiers.HasFlag(ModifierKeys.Shift) && !modifiers.HasFlag(ModifierKeys.Control);
        if ((toggle || range) && sender is Border picked && Actions.SelectWithModifiers(picked.DataContext as SequenceTaskGroupViewModel, toggle, range))
        {
            args.Handled = true;
            Focus();
            return;
        }
        for (var source = args.OriginalSource as DependencyObject; source is not null && !ReferenceEquals(source, sender); source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source))
        {
            if (source is System.Windows.Controls.Primitives.ButtonBase or System.Windows.Controls.Primitives.TextBoxBase or System.Windows.Controls.Primitives.Selector) return;
        }
        // 시안 v24(12차): 카드 더블클릭 = 연필 단추와 같이 편집 칸을 연다.
        if (args.ClickCount == 2 && sender is Border card)
        {
            OpenStepEditor(card, card);
            args.Handled = true;
            return;
        }
        _dragStart = args.GetPosition((IInputElement)sender);
    }

    private void OnCardEditClick(object sender, RoutedEventArgs args)
    {
        for (var current = sender as DependencyObject; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is Border { Name: "FlowNodeCard" } card)
            {
                OpenStepEditor(card, (IInputElement)sender);
                break;
            }
        }
        args.Handled = true;
    }

    /// <summary>고른 자리 편집 칸: 카드 옆(흐름도 칸 안)에 뜬다. 묶음 카드는 그 안에서 고른 스텝, 없으면 첫 스텝.</summary>
    private void OpenStepEditor(Border card, IInputElement returnFocus)
    {
        if (card.DataContext is not SequenceTaskGroupViewModel group || Actions.ResolveEditorStep(group) is not { } stepId
            || Window.GetWindow(this) is not Shell.ShellWindow shell) return;
        var anchor = shell.ToOverlay(card, new Rect(card.RenderSize));
        var region = shell.ToOverlay(FlowViewport, new Rect(FlowViewport.RenderSize));
        shell.OpenSequenceStepEditor(stepId, anchor, region, sideFirst: true, returnFocus);
    }

    private void OnCardMouseMove(object sender, MouseEventArgs args)
    {
        if (_dragStart is not { } start || args.LeftButton != MouseButtonState.Pressed || sender is not Border { DataContext: SequenceTaskGroupViewModel { IsGroup: false } group } card) return;
        Point now = args.GetPosition(card);
        if (Math.Abs(now.X - start.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(now.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _dragStart = null;
        if (!Actions.CanDragStep(group, LaneOf(card))) return;
        DragDrop.DoDragDrop(card, new DataObject(typeof(SequenceTaskGroupViewModel), group), DragDropEffects.Move);
    }

    private void OnCardDragOver(object sender, DragEventArgs args)
    {
        args.Effects = FindDrop((Border)sender, args) is not null ? DragDropEffects.Move : DragDropEffects.None;
        args.Handled = true;
    }

    private void OnCardDrop(object sender, DragEventArgs args)
    {
        if (FindDrop((Border)sender, args) is { } move) Actions.MoveStep(move.StepId, move.TargetIndex);
        args.Handled = true;
    }

    private (string StepId, int TargetIndex)? FindDrop(Border target, DragEventArgs args) => Actions.FindDrop(
        args.Data.GetData(typeof(SequenceTaskGroupViewModel)) as SequenceTaskGroupViewModel,
        target.DataContext as SequenceTaskGroupViewModel, LaneOf(target), args.GetPosition(target).Y >= target.ActualHeight / 2);

    private static SequenceTaskLaneViewModel? LaneOf(DependencyObject card)
    {
        for (var owner = VisualTreeHelper.GetParent(card); owner is not null; owner = VisualTreeHelper.GetParent(owner))
        {
            if (owner is Grid { Name: "FlowLaneSurface", DataContext: SequenceTaskLaneViewModel lane }) return lane;
        }
        return null;
    }

    private void RevealCard(Border card)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (!card.IsLoaded || card.Tag is not true) return;
            FlowViewport.UpdateLayout();
            if (Descendants(FlowViewport).OfType<ScrollContentPresenter>().FirstOrDefault(part => ReferenceEquals(part.TemplatedParent, FlowViewport)) is not { } viewport) return;
            Rect bounds = card.TransformToAncestor(viewport).TransformBounds(new Rect(card.RenderSize));
            for (DependencyObject? owner = VisualTreeHelper.GetParent(card); owner is not null && owner != FlowViewport; owner = VisualTreeHelper.GetParent(owner))
            {
                if (owner is Grid { Name: "FlowLaneSurface" } surface && surface.DataContext is SequenceTaskLaneViewModel lane && ReferenceEquals(card.DataContext, lane.Groups[0]))
                {
                    var start = surface.Children.OfType<TextBlock>().First();
                    // 시작 표시는 시안에 없어 접혀 있다. 접힌 표시의 영역을 합치면 선택 카드가 가운데에서 벗어난다.
                    if (start.IsVisible) bounds.Union(start.TransformToAncestor(viewport).TransformBounds(new Rect(start.RenderSize)));
                }
                if (Tag is not true || owner is not Border { Name: "FlowLaneFrame" } frame) continue;
                Rect laneBounds = frame.TransformToAncestor(viewport).TransformBounds(new Rect(frame.RenderSize));
                if (laneBounds.Width <= viewport.ActualWidth) bounds = new Rect(laneBounds.Left, bounds.Top, laneBounds.Width, bounds.Height);
                break;
            }
            // Keep both exits in view when the selected decision and its immediate targets fit at the user's zoom.
            if (card.DataContext is SequenceTaskGroupViewModel group && DecisionTargets(group) is { } targets &&
                LaneOf(card) is { } currentLane)
            {
                var region = bounds;
                foreach (var next in FindLaneCards(FlowViewport).Where(item => item.IsVisible &&
                    (ReferenceEquals(item.DataContext, targets.Ok) || ReferenceEquals(item.DataContext, targets.Ng)) &&
                    ReferenceEquals(LaneOf(item), currentLane)))
                    region.Union(next.TransformToAncestor(viewport).TransformBounds(new Rect(next.RenderSize)));
                if (region.Width + 8 <= viewport.ActualWidth)
                    bounds = new Rect(region.Left, bounds.Top, region.Width, bounds.Height);
                if (region.Height + 4 <= viewport.ActualHeight)
                    bounds = new Rect(bounds.Left, region.Top, bounds.Width, region.Height);
            }
            // R40 scrollToStep centers the selected graph node; a node larger than the viewport keeps its leading edge visible.
            double x = FlowViewport.HorizontalOffset + (bounds.Width > viewport.ActualWidth ? bounds.Left : bounds.Left + (bounds.Width - viewport.ActualWidth) / 2);
            double y = FlowViewport.VerticalOffset + (bounds.Height > viewport.ActualHeight ? bounds.Top : bounds.Top + (bounds.Height - viewport.ActualHeight) / 2);
            FlowViewport.ScrollToHorizontalOffset(Math.Clamp(x, 0, FlowViewport.ScrollableWidth));
            FlowViewport.ScrollToVerticalOffset(Math.Clamp(y, 0, FlowViewport.ScrollableHeight));
        }, DispatcherPriority.ContextIdle);
    }

    private void UpdateLane(Grid surface)
    {
        if (!surface.IsLoaded || surface.DataContext is not SequenceTaskLaneViewModel lane || surface.ActualWidth <= 0) return;
        bool sideBySide = Tag is true && ProcessTaskCards.Items.Count > 1;
        double width = sideBySide ? 390 : Math.Max(350, FlowViewport.ViewportWidth / FlowScale.ScaleX - 10);
        if (double.IsFinite(width) && Math.Abs(width - LaneWidth) > 0.5) { LaneWidth = width; return; }
        var items = surface.Children.OfType<ItemsControl>().First(control => control.Name == "LaneTaskCards");
        if (!_laneLayouts.TryGetValue(surface, out var state)) return;
        if (state is not null && !ReferenceEquals(state.Lane, lane))
        {
            // Old wires own routes from the old lane, even when it has the same step IDs.
            surface.Children.OfType<Canvas>().Single().Children.Clear();
            _laneLayouts[surface] = state = null;
        }
        if (state is null || state.MembershipVersion != _cardMembershipVersion || !HasCurrentCards(surface, lane, state.Cards))
        {
            var realized = FindLaneCards(items).ToArray();
            if (!HasCurrentCards(surface, lane, realized)) return;
            _laneLayouts[surface] = state = new(lane, realized, _cardMembershipVersion);
        }
        var cards = state.Cards;
        if (cards.Any(card => card.ActualHeight <= 0)) return;
        var endMarker = surface.Children.OfType<Button>().FirstOrDefault(button => button.Name == "FlowEndMarker");
        if (endMarker is null || !surface.Children.OfType<TextBlock>().Any()) return;
        Rect end = BoundsOf(endMarker, surface);
        var dpi = VisualTreeHelper.GetDpi(surface);
        if (state.Drawn is { } drawn && drawn.Width == width && drawn.SurfaceWidth == surface.ActualWidth
            && drawn.SideBySide == sideBySide && drawn.End == end
            && drawn.Dpi.DpiScaleX == dpi.DpiScaleX && drawn.Dpi.DpiScaleY == dpi.DpiScaleY
            && HasCurrentGeometry(surface, lane, cards, drawn.Cards)
            && drawn.BranchPorts.All(pair => ReferenceEquals(pair.Value.Button.CommandParameter, pair.Key)
                && PortCenterY(pair.Value.Button, surface).Equals(pair.Value.CenterY))) return;

        var orderedGroups = lane.Groups;
        var order = orderedGroups.Select((group, index) => (group, index)).ToDictionary(item => item.group, item => item.index);
        bool linear = false, horizontal = true;
        var sizes = cards.ToDictionary(card => (SequenceTaskGroupViewModel)card.DataContext, card => new Size(card.ActualWidth, card.ActualHeight));
        // 단계 컬럼 배치(시안 상태 20): 깊이별로 가로, 같은 깊이는 세로로 쌓고 노드는 두 하위 열에 열 우선으로 채운다.
        const double pad = 10, headerHeight = 26, gap = 24, nodeGap = 28;
        bool compactFork = width < 700 && orderedGroups.Any(group => DecisionTargets(group) is not null);
        double stackGap = compactFork ? 6 : 10, rowGap = compactFork ? 8 : 16;
        double nodeWidth = sizes.Values.Max(size => size.Width);
        double FrameWidth(SequenceFlowColumn column) => 2 * pad + (column.SubColumns - 1) * (nodeWidth + nodeGap) + nodeWidth;
        var rowTops = new Dictionary<SequenceFlowColumn, double[]>();
        var frameHeights = new Dictionary<SequenceFlowColumn, double>();
        foreach (var column in lane.Columns)
        {
            var tops = new double[column.Rows];
            double y = headerHeight + pad;
            for (int row = 0; row < tops.Length; row++)
            {
                tops[row] = y;
                double height = sizes[column.Groups[row]].Height;
                int second = row + column.Rows;
                if (second < column.Groups.Count) height = Math.Max(height, sizes[column.Groups[second]].Height);
                y += height + rowGap;
            }
            rowTops[column] = tops;
            frameHeights[column] = y - rowGap + pad;
        }
        var depthX = new Dictionary<int, double>();
        var depths = lane.Columns.Select(column => column.Depth).Distinct().OrderBy(depth => depth).ToArray();
        double DepthWidth(int depth) => lane.Columns.Where(column => column.Depth == depth).Max(FrameWidth);
        // 레인이 하나일 때만 남는 가로 공간 가운데에 배치한다.
        double cursorX = sideBySide ? 0 : Math.Max(0, (width - (depths.Sum(DepthWidth) + gap * (depths.Length - 1))) / 2);
        foreach (var depth in depths)
        {
            depthX[depth] = cursorX;
            cursorX += DepthWidth(depth) + gap;
        }
        var positions = new Dictionary<SequenceTaskGroupViewModel, Point>();
        var ranks = orderedGroups.ToDictionary(group => group, _ => 0);
        var frames = new Dictionary<SequenceFlowColumn, Rect>();
        var depthY = new Dictionary<int, double>();
        // 시안 r49: 분기 단계(가운데 깊이)는 양옆 쌓임 높이의 가운데에 둔다. 양옆이 더 높을 때만 내린다.
        if (depths.Length >= 3)
        {
            double Stack(int depth) => lane.Columns.Where(column => column.Depth == depth).Sum(column => frameHeights[column] + stackGap);
            int fork = depths[1];
            double sideMax = depths.Where(depth => depth != fork).Max(Stack);
            depthY[fork] = Math.Max(0, (sideMax - Stack(fork)) / 2);
        }
        foreach (var column in lane.Columns)
        {
            double top = depthY.GetValueOrDefault(column.Depth);
            double frameHeight = frameHeights[column];
            frames[column] = new Rect(depthX[column.Depth], top, FrameWidth(column), frameHeight);
            depthY[column.Depth] = top + frameHeight + stackGap;
            for (int index = 0; index < column.Groups.Count; index++)
            {
                var group = column.Groups[index];
                ranks[group] = column.Depth;
                positions[group] = new Point(depthX[column.Depth] + pad + index / column.Rows * (nodeWidth + nodeGap), top + rowTops[column][index % column.Rows]);
            }
        }
        // A long NG chain should not drag its decision down past the OK and NG entries.
        foreach (var column in lane.Columns)
        {
            if (column.Groups is not [var decision] || DecisionTargets(decision) is not { } targets ||
                !positions.TryGetValue(targets.Ok, out var ok) || !positions.TryGetValue(targets.Ng, out var ng) ||
                ranks[targets.Ok] <= column.Depth || ranks[targets.Ng] <= column.Depth ||
                lane.Columns.Count(other => other.Depth == column.Depth) != 1) continue;
            var mid = (ok.Y + sizes[targets.Ok].Height / 2 + ng.Y + sizes[targets.Ng].Height / 2) / 2;
            var frame = frames[column];
            var top = Math.Max(0, mid - sizes[decision].Height / 2 - rowTops[column][0]);
            positions[decision] = new Point(positions[decision].X, top + rowTops[column][0]);
            frames[column] = new Rect(frame.X, top, frame.Width, frame.Height);
        }
        double extentWidth = Math.Max(width, frames.Values.Max(frame => frame.Right) + 20);
        double extentHeight = frames.Values.Max(frame => frame.Bottom) + 20;
        var frameItems = surface.Children.OfType<ItemsControl>().First(control => control.Name == "LaneColumnFrames");
        bool arranged = false;
        foreach (var host in new[] { items, frameItems })
        {
            if (Math.Abs(host.Width - extentWidth) > 0.5 || double.IsNaN(host.Width)) { host.Width = extentWidth; arranged = true; }
            if (Math.Abs(host.Height - extentHeight) > 0.5 || double.IsNaN(host.Height)) { host.Height = extentHeight; arranged = true; }
        }
        foreach (var (column, frame) in frames)
        {
            if (frameItems.ItemContainerGenerator.ContainerFromItem(column) is not FrameworkElement container) return;
            if (container.Width != frame.Width || container.Height != frame.Height) { container.Width = frame.Width; container.Height = frame.Height; arranged = true; }
            if (Canvas.GetLeft(container) != frame.X) { Canvas.SetLeft(container, frame.X); arranged = true; }
            if (Canvas.GetTop(container) != frame.Y) { Canvas.SetTop(container, frame.Y); arranged = true; }
        }
        foreach (var group in orderedGroups)
        {
            if (items.ItemContainerGenerator.ContainerFromItem(group) is not FrameworkElement container) return;
            Point position = positions[group];
            if (Canvas.GetLeft(container) != position.X) { Canvas.SetLeft(container, position.X); arranged = true; }
            if (Canvas.GetTop(container) != position.Y) { Canvas.SetTop(container, position.Y); arranged = true; }
        }
        if (arranged)
        {
            state.Drawn = null;
            return;
        }
        var geometry = new CardGeometry[cards.Length];
        var boxes = new Dictionary<SequenceTaskGroupViewModel, Rect>(cards.Length);
        var branchPorts = new Dictionary<SequenceTaskRoute, BranchPortGeometry>(ReferenceEqualityComparer.Instance);
        for (int index = 0; index < cards.Length; index++)
        {
            var group = orderedGroups[index];
            Rect bounds = BoundsOf(cards[index], surface);
            geometry[index] = new(bounds, group.Routes, group.IsSelected);
            boxes.Add(group, bounds);
            if (!group.Routes.Any(route => FindDecisionMate(route, group.Routes) is not null)) continue;
            foreach (var port in Descendants(cards[index]).OfType<Button>().Where(button => button.Name == "FlowRoutePort"))
                if (port.CommandParameter is SequenceTaskRoute route && FindDecisionMate(route, group.Routes) is not null)
                    branchPorts[route] = new(port, PortCenterY(port, surface));
        }
        var canvas = surface.Children.OfType<Canvas>().Single();
        canvas.Children.Clear();
        var labelBounds = new List<Rect>();
        var branchLabels = new List<(TextBlock Text, Point[] Points)>();
        var sharedRoutes = new HashSet<SequenceTaskRoute>(ReferenceEqualityComparer.Instance);
        foreach (var group in orderedGroups)
        {
            Rect from = boxes[group];
            for (int index = 0; index < group.Routes.Count; index++)
            {
                var route = group.Routes[index];
                Rect to = route.IsTerminal ? end : route.Target is { } target && boxes.TryGetValue(target, out Rect box) ? box : Rect.Empty;
                if (!route.IsValid || to.IsEmpty || sharedRoutes.Contains(route)) continue;
                var mate = FindDecisionMate(route, group.Routes);
                bool converges = mate is not null && ReferenceEquals(mate.Target, route.Target);
                if (converges && route.Label == "OK" && TryDrawSharedDestination(route, mate!, from, to, group.IsSelected))
                {
                    sharedRoutes.Add(mate!);
                    continue;
                }
                if (!converges && to.Left - from.Right >= 24 && branchPorts.TryGetValue(route, out var port)
                    && double.IsFinite(port.CenterY))
                {
                    var curve = BranchCurve(new(from.Right, port.CenterY), new(to.Left, to.Top + to.Height / 2));
                    if (!Crosses(curve))
                    {
                        Draw(curve, route.DisplayLabel, false, group.IsSelected, route, curvedBranch: true);
                        continue;
                    }
                }
                bool failure = route.PropertyName == nameof(SequenceStepEditorItem.FailureStepId);
                double offset = failure ? 22 : route.PropertyName == nameof(SequenceStepEditorItem.NextStepId) && route.Source.HasFailureRoute ? -22 : 0;
                Point[] points;
                bool sameRow = Math.Abs(from.Top - to.Top) < 2;
                bool adjacent = route.Target is { } next && ReferenceEquals(orderedGroups.ElementAtOrDefault(order[group] + 1), next);
                bool nextRank = route.Target is { } targetGroup && ranks[targetGroup] == ranks[group] + 1;
                bool labeledAtPort = false;
                if (offset != 0 && Math.Abs(from.Left - to.Left) < 2 && to.Top > from.Bottom)
                {
                    // 같은 열의 세로 배선에는 연결점 옆의 OK/NG를 다시 쓰지 않는다.
                    labeledAtPort = branchPorts.TryGetValue(route, out var stackedPort) && double.IsFinite(stackedPort.CenterY);
                    double sourceY = labeledAtPort ? stackedPort.CenterY : from.Top + from.Height / 2 + offset / 2;
                    double targetY = to.Top + to.Height / 2;
                    double gutter = from.Right + nodeGap * (failure ? 0.75 : 0.25);
                    points = [new(from.Right, sourceY), new(gutter, sourceY), new(gutter, targetY), new(to.Right, targetY)];
                }
                else if (Math.Abs(from.Left - to.Left) < 2 && to.Top > from.Bottom)
                {
                    points = [new(from.Left + from.Width / 2, from.Bottom), new(to.Left + to.Width / 2, to.Top)];
                }
                else if (route.Target is not null && ranks[route.Target] == ranks[group] && to.Top > from.Bottom)
                {
                    double y = (from.Bottom + to.Top) / 2;
                    points = [new(from.Left + from.Width / 2, from.Bottom), new(from.Left + from.Width / 2, y), new(to.Left + to.Width / 2, y), new(to.Left + to.Width / 2, to.Top)];
                }
                else if (!linear && horizontal && (nextRank || route.Target is not null && ranks[route.Target] == ranks[group]) && to.Left > from.Right)
                {
                    double x = (from.Right + to.Left) / 2;
                    points = [new(from.Right, from.Top + 40 + offset), new(x, from.Top + 40 + offset), new(x, to.Top + 40 + offset), new(to.Left, to.Top + 40 + offset)];
                }
                else if (!linear && horizontal && route.IsTerminal)
                {
                    double bottom = boxes.Values.Max(box => box.Bottom) + 14 + index * 7;
                    points = [new(from.Right, from.Top + 40), new(from.Right + 12, from.Top + 40), new(from.Right + 12, bottom), new(to.Left + to.Width / 2, bottom), new(to.Left + to.Width / 2, to.Top)];
                }
                else if (!linear && horizontal)
                {
                    double bottom = boxes.Values.Max(box => box.Bottom) + 14 + index * 7;
                    points = [new(from.Right, from.Top + 40 + offset), new(from.Right + 12, from.Top + 40 + offset), new(from.Right + 12, bottom), new(to.Left - 12, bottom), new(to.Left - 12, to.Top + 40 + offset), new(to.Left, to.Top + 40 + offset)];
                }
                else if (!linear && !horizontal && nextRank && to.Top > from.Bottom)
                {
                    double y = boxes.Where(pair => ranks[pair.Key] == ranks[group]).Max(pair => pair.Value.Bottom) + 14 + index * 7;
                    points = [new(from.Left + from.Width / 2 + offset, from.Bottom), new(from.Left + from.Width / 2 + offset, y), new(to.Left + to.Width / 2 + offset, y), new(to.Left + to.Width / 2 + offset, to.Top)];
                }
                else if (sameRow && adjacent && to.Left > from.Right)
                {
                    double x = (from.Right + to.Left) / 2;
                    points = [new(from.Right, from.Top + 40 + offset), new(x, from.Top + 40 + offset), new(x, to.Top + 40 + offset), new(to.Left, to.Top + 40 + offset)];
                }
                else if (to.Top >= from.Bottom && (adjacent || route.IsTerminal && ReferenceEquals(group, lane.Groups[^1])))
                {
                    double y = (from.Bottom + to.Top) / 2;
                    points = [new(from.Left + from.Width / 2 + offset, from.Bottom), new(from.Left + from.Width / 2 + offset, y), new(to.Left + to.Width / 2 + offset, y), new(to.Left + to.Width / 2 + offset, to.Top)];
                }
                else
                {
                    double bottom = boxes.Values.Where(box => Math.Abs(box.Top - from.Top) < 2).Max(box => box.Bottom) + 14 + index * 7;
                    double gutter = surface.ActualWidth - 7 - index * 6;
                    double top = Math.Max(3, to.Top - 12 - index * 6);
                    points = [new(from.Left + from.Width / 2 + offset, from.Bottom), new(from.Left + from.Width / 2 + offset, bottom), new(gutter, bottom), new(gutter, top), new(to.Left + to.Width / 2 + offset, top), new(to.Left + to.Width / 2 + offset, to.Top)];
                }
                // 가까운 규칙의 직선·꺾은선이 다른 카드를 지나면(같은 컬럼의 둘째 하위 열 등) 카드 아래 여백으로 돌아간다.
                if (!route.IsTerminal && route.Target is not null && Crosses(points))
                {
                    double bottom = boxes.Values.Max(box => box.Bottom) + 14 + index * 7;
                    if (to.Left > from.Right) points = [new(from.Right, from.Top + 40 + offset), new(from.Right + 12, from.Top + 40 + offset), new(from.Right + 12, bottom), new(to.Left - 12, bottom), new(to.Left - 12, to.Top + 40 + offset), new(to.Left, to.Top + 40 + offset)];
                }
                bool plainNext = route.PropertyName == nameof(SequenceStepEditorItem.NextStepId) && !route.Source.HasFailureRoute
                    && route.Target is { } destination && order[destination] > order[group];
                Draw(points, route.IsTerminal || converges || labeledAtPort || plainNext && !route.IsBackwardDisplay ? string.Empty : route.DisplayLabel,
                    failure || route.IsBackwardDisplay, group.IsSelected, route);
            }
        }

        var drawnWires = canvas.Children.OfType<Polyline>().Select(line => line.Points).ToArray();
        foreach (var (text, points) in branchLabels)
        {
            Point midpoint = points[points.Length / 2];
            double labelWidth = text.DesiredSize.Width, labelHeight = text.DesiredSize.Height;
            double leftEdge = points[0].X + 5, rightEdge = points[^1].X - 5;
            if (rightEdge - leftEdge < labelWidth) continue;
            double[] columns = [rightEdge - labelWidth, leftEdge, midpoint.X - labelWidth / 2];
            bool placed = false;
            for (int attempt = 0; attempt < 16 && !placed; attempt++)
            {
                double distance = labelHeight / 2 + 5 + attempt / 2 * (labelHeight + 3);
                double offset = attempt % 2 == 0 ? -distance : distance;
                foreach (double left in columns)
                {
                    var bounds = new Rect(new Point(left, midpoint.Y + offset - labelHeight / 2), text.DesiredSize);
                    if (bounds.Top < 0 || bounds.Bottom >= surface.ActualHeight
                        || boxes.Values.Any(box => box.IntersectsWith(bounds))
                        || labelBounds.Any(prior => prior.IntersectsWith(bounds))
                        || drawnWires.Any(wire => LineTouches(wire, bounds))) continue;

                    Canvas.SetLeft(text, bounds.Left);
                    Canvas.SetTop(text, bounds.Top);
                    canvas.Children.Add(text);
                    labelBounds.Add(bounds);
                    placed = true;
                    break;
                }
            }
        }

        state.Drawn = new(width, surface.ActualWidth, sideBySide, dpi, end, geometry, branchPorts);

        bool TryDrawSharedDestination(SequenceTaskRoute ok, SequenceTaskRoute ng, Rect from, Rect target, bool selected)
        {
            if (!branchPorts.TryGetValue(ok, out var okPort) || !branchPorts.TryGetValue(ng, out var ngPort)
                || !double.IsFinite(okPort.CenterY) || !double.IsFinite(ngPort.CenterY)) return false;

            var join = new Point(from.Right + 8, (okPort.CenterY + ngPort.CenterY) / 2);
            double targetY = target.Top + target.Height / 2;
            Point[] trunk;
            Vector arrow;
            if (target.Left - from.Right >= 24)
            {
                trunk = BranchCurve(join, new(target.Left, targetY));
                arrow = new(1, 0);
            }
            else if (Math.Abs(target.Right - from.Right) < 2 && target.Top - from.Bottom >= 7)
            {
                double outside = from.Right + 20;
                double gapY = target.Top - 5;
                double targetX = target.Left + target.Width / 2;
                var approach = SampleBezier(join, new(outside, join.Y), new(outside, gapY), new(target.Right + 4, gapY));
                // Enter above the next card so the incoming arrow cannot be mistaken for an outgoing verdict.
                trunk = [.. approach, new(targetX, gapY), new(targetX, target.Top)];
                arrow = new(0, 1);
            }
            else return false;

            var okLead = BranchCurve(new(from.Right, okPort.CenterY), join);
            var ngLead = BranchCurve(new(from.Right, ngPort.CenterY), join);
            if (Crosses(trunk) || Crosses(okLead) || Crosses(ngLead)) return false;

            // Each editable port keeps its own route identity. The common part has a single arrow.
            Draw(okLead.Concat(trunk.Skip(1)).ToArray(), string.Empty, false, selected, ok, arrowDirection: arrow);
            Draw(ngLead, string.Empty, false, selected, ng, showArrow: false);
            return true;
        }

        bool Crosses(Point[] points)
        {
            for (int i = 1; i < points.Length; i++)
            {
                var segment = new Rect(points[i - 1], points[i]);
                segment.Inflate(0.1, 0.1);
                foreach (var box in boxes.Values)
                {
                    var interior = box; interior.Inflate(-0.5, -0.5);
                    if (interior.IntersectsWith(segment)) return true;
                }
            }
            return false;
        }

        void Draw(Point[] points, string label, bool dashed, bool selected, SequenceTaskRoute route, bool curvedBranch = false,
            bool showArrow = true, Vector? arrowDirection = null)
        {
            string? branchBrush = curvedBranch ? route.Label == "OK" ? "State.Running" : "State.Fault" : null;
            string brush = branchBrush ?? (route.IsBackwardDisplay ? "State.Fault" : selected ? "Accent.Primary" : "Text.Secondary");
            string labelBrush = branchBrush ?? (route.IsBackwardDisplay ? "State.Fault" : selected ? "Accent.Primary" : "Ovl.muted");
            var line = new Polyline { Points = new PointCollection(points), StrokeThickness = curvedBranch && selected ? 2 : 1.5, StrokeLineJoin = PenLineJoin.Round, Tag = route };
            line.SetResourceReference(Shape.StrokeProperty, brush);
            if (dashed) line.StrokeDashArray = new DoubleCollection { 3, 2 };
            canvas.Children.Add(line);
            Point tip = points[^1], previous = points.Reverse().Skip(1).FirstOrDefault(point => (tip - point).Length > 0.5);
            Vector direction = arrowDirection ?? (curvedBranch ? new(1, 0) : tip - previous);
            if (showArrow && direction.Length > 0)
            {
                direction.Normalize();
                Vector side = new(-direction.Y, direction.X);
                var arrow = new Polyline { Points = new PointCollection { tip - direction * 6 + side * 3, tip, tip - direction * 6 - side * 3 }, StrokeThickness = 1.5 };
                arrow.SetResourceReference(Shape.StrokeProperty, brush);
                canvas.Children.Add(arrow);
            }
            if (label.Length == 0) return;
            var text = new TextBlock { Text = label, FontSize = 11, FontWeight = FontWeights.Normal, Padding = new Thickness(2, 0, 2, 0) };
            text.SetResourceReference(TextBlock.ForegroundProperty, labelBrush);
            text.SetResourceReference(TextBlock.BackgroundProperty, "Surface.Panel");
            text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            if (curvedBranch)
            {
                text.Tag = route;
                branchLabels.Add((text, points));
                return;
            }
            canvas.Children.Add(text);
            var bounds = new Rect(new Point(points[0].X + 3, points[0].Y + 2), text.DesiredSize);
            while (labelBounds.Any(previous => previous.IntersectsWith(bounds))) bounds.Offset(0, text.DesiredSize.Height + 2);
            Canvas.SetLeft(text, bounds.Left);
            Canvas.SetTop(text, bounds.Top);
            labelBounds.Add(bounds);
        }
    }

    private static (SequenceTaskGroupViewModel Ok, SequenceTaskGroupViewModel Ng)? DecisionTargets(SequenceTaskGroupViewModel group)
    {
        var route = group.Routes.FirstOrDefault(r => r.Label == "OK" && r.IsValid && !r.IsBackwardDisplay);
        return route?.Target is { } ok && FindDecisionMate(route, group.Routes)?.Target is { } ng && !ReferenceEquals(ok, ng)
            ? (ok, ng) : null;
    }

    private static SequenceTaskRoute? FindDecisionMate(SequenceTaskRoute route, IReadOnlyList<SequenceTaskRoute> routes) =>
        route.IsValid && !route.IsBackwardDisplay && route.Label is "OK" or "NG"
            ? routes.FirstOrDefault(other => other.Source == route.Source && other.IsValid && !other.IsBackwardDisplay
                && other.Label is "OK" or "NG" && other.Label != route.Label)
            : null;

    private static double PortCenterY(Button port, Grid surface) => port.IsVisible && surface.IsAncestorOf(port)
        ? port.TranslatePoint(new Point(0, port.ActualHeight / 2), surface).Y : double.NaN;

    private static Point[] BranchCurve(Point source, Point target)
    {
        double tangent = (target.X - source.X) * 0.55;
        return SampleBezier(source, new(source.X + tangent, source.Y), new(target.X - tangent, target.Y), target);
    }

    private static Point[] SampleBezier(Point source, Point firstControl, Point secondControl, Point target)
    {
        const int segments = 32;
        var points = new Point[segments + 1];
        for (int index = 0; index <= segments; index++)
        {
            double t = (double)index / segments, remaining = 1 - t;
            double startWeight = remaining * remaining * remaining, endWeight = t * t * t;
            double firstWeight = 3 * remaining * remaining * t, secondWeight = 3 * remaining * t * t;
            points[index] = new(startWeight * source.X + firstWeight * firstControl.X + secondWeight * secondControl.X + endWeight * target.X,
                startWeight * source.Y + firstWeight * firstControl.Y + secondWeight * secondControl.Y + endWeight * target.Y);
        }
        return points;
    }

    private static bool LineTouches(PointCollection points, Rect box)
    {
        box.Inflate(1, 1);
        for (int index = 1; index < points.Count; index++)
            if (new Rect(points[index - 1], points[index]).IntersectsWith(box)) return true;
        return false;
    }

    private static bool HasCurrentCards(Grid surface, SequenceTaskLaneViewModel lane, Border[] cards)
    {
        if (cards.Length == 0 || cards.Length != lane.Groups.Count) return false;
        for (int index = 0; index < cards.Length; index++)
            if (!ReferenceEquals(cards[index].DataContext, lane.Groups[index]) || !surface.IsAncestorOf(cards[index])) return false;
        return true;
    }

    private static bool HasCurrentGeometry(Grid surface, SequenceTaskLaneViewModel lane, Border[] cards, CardGeometry[] drawn)
    {
        for (int index = 0; index < cards.Length; index++)
        {
            var group = lane.Groups[index];
            var prior = drawn[index];
            if (!ReferenceEquals(group.Routes, prior.Routes) || group.IsSelected != prior.Selected
                || BoundsOf(cards[index], surface) != prior.Bounds) return false;
        }
        return true;
    }

    // 배치 위치만 쓴다. 카드 자신의 RenderTransform(등장 연출 r47-spawn의 0.88배 · 알람 흔들기 r85Shake)은 빼야
    // 연출 도중 그린 연결선이 연출이 끝난 카드 안으로 파고들지 않는다. 연출이 끝나도 배치는 바뀌지 않아 선을 다시 그리지 않기 때문이다.
    private static Rect BoundsOf(FrameworkElement element, Grid surface)
    {
        var layoutBounds = new Rect((Point)VisualTreeHelper.GetOffset(element), element.RenderSize);
        return VisualTreeHelper.GetParent(element) is Visual parent && !ReferenceEquals(parent, surface)
            ? parent.TransformToAncestor(surface).TransformBounds(layoutBounds)
            : layoutBounds;
    }

    // The card root is the wire anchor. Its template children cannot supply any other anchor.
    private static IEnumerable<Border> FindLaneCards(DependencyObject root)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is Border { Name: "FlowNodeCard" } card) yield return card;
            else foreach (var descendant in FindLaneCards(child)) yield return descendant;
        }
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

}

// 카드 빠른 작업 단추의 CommandParameter: 삽입은 카드의 마지막 스텝, 연결은 다음 연결(NextStepId) 경로.
public sealed class CardCommandParameterConverter : System.Windows.Data.IValueConverter
{
    public static readonly CardCommandParameterConverter Last = new(false);
    public static readonly CardCommandParameterConverter NextRoute = new(true);
    private readonly bool _route;
    private CardCommandParameterConverter(bool route) => _route = route;

    public object? Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) => _route
        ? (value as IEnumerable<SequenceTaskRoute>)?.FirstOrDefault(route => route.PropertyName == nameof(SequenceStepEditorItem.NextStepId))
        : (value as IReadOnlyList<SequenceStepEditorItem>)?.LastOrDefault();

    public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
}
