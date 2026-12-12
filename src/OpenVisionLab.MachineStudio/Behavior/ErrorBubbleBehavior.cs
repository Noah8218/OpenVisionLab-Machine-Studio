using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OpenVisionLab.MachineStudio.Behavior;

/// <summary>
/// 역할: 장치 속성 인라인 폼의 칸 오류 말풍선(Popup)이 칸 · 창 상태를 따라가게 한다. 창 이동/크기 변경 때 다시 배치하고, 칸이 스크롤 영역 밖으로 나가면 IsClipped로 알리며, 말풍선을 누르면 IsDismissed로 치운다.
/// 흐름: IsAttached=True → Popup.Loaded에서 창 · ScrollViewer · PlacementTarget 이벤트 구독, Unloaded에서 모두 해제. IsOpen 조건은 XAML Style 트리거가 IsClipped · IsDismissed · 창 활성 · 칸 포커스와 함께 판단한다.
/// 상태: Popup마다 구독 묶음(Hook) 하나를 비공개 첨부 속성에 둔다. IsDismissed는 칸이 포커스를 잃으면 false로 돌아간다.
/// 연관 클래스: EquipmentOutlineView(OutlineFields · IoChannelFields 항목 템플릿).
/// </summary>
public static class ErrorBubbleBehavior
{
    public static readonly DependencyProperty IsAttachedProperty =
        DependencyProperty.RegisterAttached("IsAttached", typeof(bool), typeof(ErrorBubbleBehavior), new PropertyMetadata(false, OnIsAttachedChanged));

    public static readonly DependencyProperty IsClippedProperty =
        DependencyProperty.RegisterAttached("IsClipped", typeof(bool), typeof(ErrorBubbleBehavior), new PropertyMetadata(false));

    public static readonly DependencyProperty IsDismissedProperty =
        DependencyProperty.RegisterAttached("IsDismissed", typeof(bool), typeof(ErrorBubbleBehavior), new PropertyMetadata(false));

    private static readonly DependencyProperty HookProperty =
        DependencyProperty.RegisterAttached("Hook", typeof(Hook), typeof(ErrorBubbleBehavior), new PropertyMetadata(null));

    public static bool GetIsAttached(DependencyObject element) => (bool)element.GetValue(IsAttachedProperty);
    public static void SetIsAttached(DependencyObject element, bool value) => element.SetValue(IsAttachedProperty, value);
    public static bool GetIsClipped(DependencyObject element) => (bool)element.GetValue(IsClippedProperty);
    public static void SetIsClipped(DependencyObject element, bool value) => element.SetValue(IsClippedProperty, value);
    public static bool GetIsDismissed(DependencyObject element) => (bool)element.GetValue(IsDismissedProperty);
    public static void SetIsDismissed(DependencyObject element, bool value) => element.SetValue(IsDismissedProperty, value);

    private static void OnIsAttachedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not System.Windows.Controls.Primitives.Popup popup) return;
        popup.Loaded -= OnPopupLoaded;
        popup.Unloaded -= OnPopupUnloaded;
        (popup.GetValue(HookProperty) as Hook)?.Detach();
        popup.ClearValue(HookProperty);
        if (e.NewValue is not true) return;
        popup.Loaded += OnPopupLoaded;
        popup.Unloaded += OnPopupUnloaded;
        if (popup.IsLoaded) OnPopupLoaded(popup, new RoutedEventArgs());
    }

    private static void OnPopupLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Primitives.Popup popup) return;
        (popup.GetValue(HookProperty) as Hook)?.Detach();
        var hook = new Hook(popup);
        popup.SetValue(HookProperty, hook);
        hook.Attach();
    }

    private static void OnPopupUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Primitives.Popup popup) return;
        (popup.GetValue(HookProperty) as Hook)?.Detach();
        popup.ClearValue(HookProperty);
    }

    /// <summary>한 Popup의 구독 묶음. Attach와 Detach가 같은 대상에 대칭이 되도록 대상을 필드에 잡아 둔다.</summary>
    private sealed class Hook(System.Windows.Controls.Primitives.Popup popup)
    {
        private Window? _window;
        private ScrollViewer? _scroll;
        private FrameworkElement? _target;
        private UIElement? _child;

        public void Attach()
        {
            _window = Window.GetWindow(popup);
            if (_window is not null)
            {
                _window.LocationChanged += OnWindowMoved;
                _window.SizeChanged += OnWindowSized;
            }
            _target = popup.PlacementTarget as FrameworkElement;
            if (_target is not null)
            {
                _target.IsKeyboardFocusWithinChanged += OnTargetFocusWithinChanged;
                for (DependencyObject? p = _target; p is not null; p = VisualTreeHelper.GetParent(p))
                {
                    if (p is ScrollViewer sv) { _scroll = sv; break; }
                }
                if (_scroll is not null)
                {
                    _scroll.ScrollChanged += OnScrollChanged;
                    _scroll.SizeChanged += OnScrollSized;
                    UpdateClipped();
                }
            }
            popup.Opened += OnOpened;
            _child = popup.Child;
            if (_child is not null) _child.MouseLeftButtonDown += OnBubbleMouseDown;
        }

        public void Detach()
        {
            if (_window is not null)
            {
                _window.LocationChanged -= OnWindowMoved;
                _window.SizeChanged -= OnWindowSized;
                _window = null;
            }
            if (_target is not null)
            {
                _target.IsKeyboardFocusWithinChanged -= OnTargetFocusWithinChanged;
                _target = null;
            }
            if (_scroll is not null)
            {
                _scroll.ScrollChanged -= OnScrollChanged;
                _scroll.SizeChanged -= OnScrollSized;
                _scroll = null;
            }
            popup.Opened -= OnOpened;
            if (_child is not null)
            {
                _child.MouseLeftButtonDown -= OnBubbleMouseDown;
                _child = null;
            }
        }

        // Popup은 창과 따로 그려지므로 오프셋을 1 흔들어 위치를 다시 계산하게 한다.
        private void Reposition()
        {
            if (!popup.IsOpen) return;
            var offset = popup.HorizontalOffset;
            popup.HorizontalOffset = offset + 1;
            popup.HorizontalOffset = offset;
        }

        private void OnWindowMoved(object? sender, EventArgs e) => Reposition();
        private void OnWindowSized(object sender, SizeChangedEventArgs e) => Reposition();
        private void OnScrollChanged(object sender, ScrollChangedEventArgs e) { UpdateClipped(); Reposition(); }
        private void OnScrollSized(object sender, SizeChangedEventArgs e) { UpdateClipped(); Reposition(); }

        private void OnTargetFocusWithinChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.NewValue is false) SetIsDismissed(popup, false);
        }

        private void OnBubbleMouseDown(object sender, System.Windows.Input.MouseButtonEventArgs e) => SetIsDismissed(popup, true);

        private void OnOpened(object? sender, EventArgs e)
        {
            // 말풍선이 칸 폭을 넘지 않게 한다. 120 미만으로는 줄이지 않는다.
            if (popup.Child is FrameworkElement bubble && popup.PlacementTarget is FrameworkElement target)
                bubble.MaxWidth = Math.Max(120, target.ActualWidth - popup.HorizontalOffset);
        }

        // 칸이 보이는 영역 밖이거나 일부만 걸치면 true. 반올림 오차 0.5px는 허용한다.
        private void UpdateClipped()
        {
            if (_target is null || _scroll is null) return;
            bool clipped;
            try
            {
                var bounds = _target.TransformToAncestor(_scroll).TransformBounds(new Rect(_target.RenderSize));
                var view = new Rect(-0.5, -0.5, _scroll.ActualWidth + 1, _scroll.ActualHeight + 1);
                clipped = !view.Contains(bounds);
            }
            catch (InvalidOperationException)
            {
                return; // 아직 시각 트리에 연결되지 않음. 다음 스크롤/크기 변경에서 다시 계산한다.
            }
            SetIsClipped(popup, clipped);
        }
    }
}
