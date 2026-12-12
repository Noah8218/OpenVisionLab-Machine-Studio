using System.Windows;
using System.Windows.Input;
using Microsoft.Xaml.Behaviors;

namespace OpenVisionLab.MachineStudio.Behavior;

public sealed class LibraryDragBehavior : Behavior<FrameworkElement>
{
    public static readonly DependencyProperty DragDataProperty = DependencyProperty.Register(
        nameof(DragData),
        typeof(object),
        typeof(LibraryDragBehavior),
        new PropertyMetadata(null));

    public static readonly DependencyProperty DragEffectsProperty = DependencyProperty.Register(
        nameof(DragEffects),
        typeof(DragDropEffects),
        typeof(LibraryDragBehavior),
        new PropertyMetadata(DragDropEffects.Copy));

    public object? DragData
    {
        get => GetValue(DragDataProperty);
        set => SetValue(DragDataProperty, value);
    }

    public DragDropEffects DragEffects
    {
        get => (DragDropEffects)GetValue(DragEffectsProperty);
        set => SetValue(DragEffectsProperty, value);
    }

    // 끌기 시작은 시스템 설정과 무관하게 6 px 넘게 움직일 때다(spec5:757). 그 전에 떼면 클릭(자동 위치 추가)으로 남는다.
    private const double DragStartPixels = 6d;
    internal static bool IsPastDragStart(Vector moved) => moved.Length > DragStartPixels;

    // spec5:763 놓은 뒤 0.4 s 동안 라이브러리 클릭을 무시한다(중복 추가 방지). 0.4 s 정각부터는 허용한다.
    private const long ClickGuardMilliseconds = 400;
    internal static bool IsWithinClickGuard(long dropEndedMs, long nowMs) => nowMs - dropEndedMs < ClickGuardMilliseconds;

    // 장면 위 놓기는 장면이 Copy로 받아 돌아오고, 장면 밖(받는 곳 없음)은 None이다. Esc 취소도 None이라 따로 가린다(spec5:764 취소는 안내 없음).
    public enum DragOutcome { Dropped, Outside, Cancelled }
    internal static DragOutcome Classify(DragDropEffects effects, bool escapePressed) =>
        escapePressed ? DragOutcome.Cancelled : effects == DragDropEffects.None ? DragOutcome.Outside : DragOutcome.Dropped;

    // 끌기가 끝나면(원본 단추, 결과) 알린다. 상태 안내 · 클릭 무시 시각은 구독한 뷰가 뷰모델에 반영한다.
    internal static event Action<FrameworkElement, DragOutcome>? DragEnded;

    // spec5:758 끄는 중 받는 곳이 없으면(장면 밖) 효과가 None이다. 이 상태가 바뀔 때 알려, 장면 문서가 "장면 위로 끌어 오세요" 안내를 켜고 끈다.
    internal static bool IsOutsideScene(DragDropEffects effects) => effects == DragDropEffects.None;
    internal static event Action<bool>? OutsideSceneChanged;
    private static bool _outsideScene;
    private static void SetOutsideScene(bool value)
    {
        if (_outsideScene == value) return;
        _outsideScene = value;
        OutsideSceneChanged?.Invoke(value);
    }

    private Point? _dragStart;
    private bool _isDragging;
    private bool _escapePressed;

    protected override void OnAttached()
    {
        base.OnAttached();
        AssociatedObject.QueryContinueDrag += OnQueryContinueDrag;
        AssociatedObject.GiveFeedback += OnGiveFeedback;
        AssociatedObject.PreviewMouseLeftButtonDown += OnMouseLeftButtonDown;
        AssociatedObject.PreviewMouseMove += OnMouseMove;
        AssociatedObject.PreviewMouseLeftButtonUp += OnMouseLeftButtonUp;
    }

    protected override void OnDetaching()
    {
        AssociatedObject.QueryContinueDrag -= OnQueryContinueDrag;
        AssociatedObject.GiveFeedback -= OnGiveFeedback;
        AssociatedObject.PreviewMouseLeftButtonDown -= OnMouseLeftButtonDown;
        AssociatedObject.PreviewMouseMove -= OnMouseMove;
        AssociatedObject.PreviewMouseLeftButtonUp -= OnMouseLeftButtonUp;
        base.OnDetaching();
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _isDragging = false;
        _dragStart = e.GetPosition(AssociatedObject);
    }

    private void OnMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _isDragging = false;
        _dragStart = null;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (_isDragging ||
            e.LeftButton != MouseButtonState.Pressed ||
            _dragStart is not { } dragStart ||
            GetEffectiveDragData() is not { } dragData)
        {
            return;
        }

        var current = e.GetPosition(AssociatedObject);
        if (!IsPastDragStart(current - dragStart))
        {
            return;
        }

        _isDragging = true;
        _dragStart = null;
        e.Handled = true;
        _escapePressed = false;
        var effects = DragDrop.DoDragDrop(
            (DependencyObject)sender,
            new DataObject(dragData.GetType(), dragData),
            DragEffects);
        SetOutsideScene(false);
        DragEnded?.Invoke(AssociatedObject, Classify(effects, _escapePressed));
    }

    private void OnQueryContinueDrag(object sender, QueryContinueDragEventArgs e)
    {
        if (e.EscapePressed) _escapePressed = true;
    }

    // GiveFeedback은 끌기 중 받는 곳이 정한 효과로 계속 온다. 커서 모양은 기본(복사/금지)을 그대로 쓴다.
    private static void OnGiveFeedback(object sender, GiveFeedbackEventArgs e) => SetOutsideScene(IsOutsideScene(e.Effects));

    private object? GetEffectiveDragData() =>
        DragData ?? AssociatedObject.DataContext;
}
