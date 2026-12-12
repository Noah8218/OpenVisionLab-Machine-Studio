using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>
/// 역할: 내용 위에 겹친 스크롤 막대를 평소에는 숨기고, 스크롤 위치가 바뀌는 동안 · 포인터가 목록 위에 있는 동안 · 엄지를 끄는 동안만 보이게 하는 첨부 속성(AutoHide).
///   행이 막대 자리까지 닿아야 하는 목록(고른 행이 옆 [속성] 열과 한 조각으로 이어지는 장비 배치 장치 목록 · [스텝] 목록)에 쓴다.
/// 흐름: AutoHide=True를 ScrollViewer(키 스타일 Ovl.ScrollViewer.Overlay가 켠다)나 템플릿 안에 ScrollViewer를 가진 컨트롤(ListBox 등)에 건다.
///   Loaded에서 그 ScrollViewer의 PART_VerticalScrollBar · PART_HorizontalScrollBar를 찾아 투명 · 히트 테스트 끔으로 둔다.
///   스크롤 위치가 바뀌거나(휠 · 키보드 · 끌기 · ScrollIntoView) 포인터가 목록에 들어오면 막대가 나타나고(Ms120), 포인터가 나가고 엄지 끌기가 끝난 뒤
///   <see cref="HideDelay"/>(1 s)가 지나면 사라진다(Ms200). 동작 줄이기이면 전환 없이 바로 바꾼다. OvlPreview.State가 None이 아니면 계속 보인다(미리 보기 · 촬영용).
/// 상태: 요소마다 Tracker 하나(비공개 첨부 속성). 막대는 시각 트리 · 자동화 트리에 그대로 있고 ScrollViewer는 휠 · 키보드 · 자동화로 계속 스크롤된다.
///   바꾸는 것은 막대의 Opacity · IsHitTestVisible과 MinWidth(MinHeight)뿐이다. MinWidth는 0으로 둔다(기본 테마 스타일의 시스템 막대 폭 17이 테마 두께 11을 이기지 않게).
///   UI 스레드 전용.
/// 연관: OpenVisionLab.Controls.Containers.xaml(Ovl.ScrollViewer.Overlay, 암시적 ScrollBar 엄지 평소 n5 · 올림 · 끌기 n6), OvlPreview(State가 바뀌면 다시 판정).
/// </summary>
public static class OvlScroll
{
    public static readonly DependencyProperty AutoHideProperty = DependencyProperty.RegisterAttached(
        "AutoHide", typeof(bool), typeof(OvlScroll), new PropertyMetadata(false, OnAutoHideChanged));

    /// <summary>
    /// Ovl.ScrollViewer.Overlay 템플릿이 내용과 막대 사이에 그리는 층(뷰포트에 고정, 스크롤되지 않음). 목록 가장자리에 붙는 줄(고른 행의 축약 줄 등)을 두면
    /// 막대가 그 위에 그려져 엄지가 그 줄에 가려지지 않는다. 층의 빈 곳은 히트 테스트되지 않는다(바탕 없는 패널을 둘 것).
    /// </summary>
    public static readonly DependencyProperty LayerProperty = DependencyProperty.RegisterAttached(
        "Layer", typeof(object), typeof(OvlScroll), new PropertyMetadata(null));

    private static readonly DependencyPropertyKey IsBarShownPropertyKey = DependencyProperty.RegisterAttachedReadOnly(
        "IsBarShown", typeof(bool), typeof(OvlScroll), new PropertyMetadata(false, OnIsBarShownChanged));

    /// <summary>
    /// AutoHide를 건 요소에서 막대가 화면에 그려져 있는지(나타나는 중 · 사라지는 중 포함). 나타나기 시작할 때 true가 되고 사라지는 전환이 끝난 뒤 false가 된다.
    /// 막대 위에 겹쳐 그리는 쪽(셸 연결 층의 오목한 이음 등)이 막대가 보이는 동안 엄지 자리를 비우는 데 쓴다. 투명도만 바뀌어 레이아웃이 다시 돌지 않으므로
    /// 바뀔 때마다 <see cref="IsBarShownChangedEvent"/>를 올린다.
    /// </summary>
    public static readonly DependencyProperty IsBarShownProperty = IsBarShownPropertyKey.DependencyProperty;

    /// <summary>IsBarShown이 바뀌면 AutoHide를 건 요소에서 올라오는 이벤트(Bubble).</summary>
    public static readonly RoutedEvent IsBarShownChangedEvent = EventManager.RegisterRoutedEvent(
        "IsBarShownChanged", RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(OvlScroll));

    public static void AddIsBarShownChangedHandler(DependencyObject element, RoutedEventHandler handler) => (element as UIElement)?.AddHandler(IsBarShownChangedEvent, handler);

    public static void RemoveIsBarShownChangedHandler(DependencyObject element, RoutedEventHandler handler) => (element as UIElement)?.RemoveHandler(IsBarShownChangedEvent, handler);

    private static void OnIsBarShownChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        (d as UIElement)?.RaiseEvent(new RoutedEventArgs(IsBarShownChangedEvent, d));

    private static readonly DependencyProperty TrackerProperty = DependencyProperty.RegisterAttached("Tracker", typeof(Tracker), typeof(OvlScroll));

    /// <summary>마지막 스크롤 · 포인터가 나간 때 · 끌기를 끝낸 때부터 막대를 숨기기까지 기다리는 시간.</summary>
    public static TimeSpan HideDelay { get; set; } = TimeSpan.FromSeconds(1);

    public static bool GetAutoHide(DependencyObject element) => (bool)element.GetValue(AutoHideProperty);

    public static void SetAutoHide(DependencyObject element, bool value) => element.SetValue(AutoHideProperty, value);

    public static object? GetLayer(DependencyObject element) => element.GetValue(LayerProperty);

    public static void SetLayer(DependencyObject element, object? value) => element.SetValue(LayerProperty, value);

    public static bool GetIsBarShown(DependencyObject element) => (bool)element.GetValue(IsBarShownProperty);

    private static void OnAutoHideChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;
        if (element.GetValue(TrackerProperty) is Tracker previous)
        {
            previous.Detach();
            element.ClearValue(TrackerProperty);
            element.ClearValue(IsBarShownPropertyKey);
        }
        if (e.NewValue is true) element.SetValue(TrackerProperty, new Tracker(element));
    }

    /// <summary>OvlPreview.State가 바뀌면 부른다. AutoHide를 건 요소 자신이나 그 요소 템플릿의 ScrollViewer에 건 값을 모두 본다.</summary>
    internal static void OnPreviewStateChanged(DependencyObject d)
    {
        if (d.GetValue(TrackerProperty) is Tracker tracker) tracker.Update();
        else if (d is ScrollViewer { TemplatedParent: FrameworkElement owner } && owner.GetValue(TrackerProperty) is Tracker ownerTracker) ownerTracker.Update();
    }

    private sealed class Tracker
    {
        private static readonly string[] BarNames = ["PART_VerticalScrollBar", "PART_HorizontalScrollBar"];
        private readonly FrameworkElement _host;
        private readonly DispatcherTimer _timer;
        private ScrollViewer? _viewer;
        private ScrollBar[] _bars = [];
        private bool? _shown;

        public Tracker(FrameworkElement host)
        {
            _host = host;
            _timer = new DispatcherTimer(DispatcherPriority.Background, host.Dispatcher) { Interval = HideDelay };
            _timer.Tick += OnTimerTick;
            host.Loaded += OnHostLoaded;
            host.Unloaded += OnHostUnloaded;
            if (host.IsLoaded) Attach();
        }

        public void Detach()
        {
            _host.Loaded -= OnHostLoaded;
            _host.Unloaded -= OnHostUnloaded;
            _timer.Stop();
            _timer.Tick -= OnTimerTick;
            // AutoHide를 끄면 막대를 보통 겹친 막대로 되돌린다(늘 보임 · 누를 수 있음 · 스타일이 정한 최소 두께).
            foreach (var bar in _bars)
            {
                bar.BeginAnimation(UIElement.OpacityProperty, null);
                bar.ClearValue(UIElement.OpacityProperty);
                bar.ClearValue(UIElement.IsHitTestVisibleProperty);
                bar.ClearValue(FrameworkElement.MinWidthProperty);
                bar.ClearValue(FrameworkElement.MinHeightProperty);
            }
            UnhookViewer();
            _bars = [];
        }

        private void OnHostLoaded(object sender, RoutedEventArgs e) => Attach();

        // 언로드된 동안에는 시간 재기 · 이벤트를 멈춘다. 다시 Loaded되면 템플릿이 바뀌었을 수 있어 막대를 새로 찾는다.
        private void OnHostUnloaded(object sender, RoutedEventArgs e)
        {
            _timer.Stop();
            UnhookViewer();
        }

        private void OnTimerTick(object? sender, EventArgs e)
        {
            _timer.Stop();
            Update();
        }

        private void Attach()
        {
            var viewer = FindViewer(_host);
            if (viewer is null) return;
            UnhookViewer();
            _viewer = viewer;
            viewer.ScrollChanged += OnScrollChanged;
            viewer.MouseEnter += OnPointerChanged;
            viewer.MouseLeave += OnPointerLeft;
            viewer.IsMouseCaptureWithinChanged += OnCaptureChanged;
            viewer.ApplyTemplate();
            _bars = BarNames.Select(name => viewer.Template?.FindName(name, viewer)).OfType<ScrollBar>().ToArray();
            foreach (var bar in _bars)
            {
                if (bar.Orientation == Orientation.Vertical) bar.MinWidth = 0;
                else bar.MinHeight = 0;
            }
            _shown = null;
            Update();
        }

        private void UnhookViewer()
        {
            if (_viewer is null) return;
            _viewer.ScrollChanged -= OnScrollChanged;
            _viewer.MouseEnter -= OnPointerChanged;
            _viewer.MouseLeave -= OnPointerLeft;
            _viewer.IsMouseCaptureWithinChanged -= OnCaptureChanged;
            _viewer = null;
        }

        // ScrollChanged는 올라오는 이벤트라 항목 안 ScrollViewer(입력 칸 등)의 변화도 온다. 이 목록의 ScrollViewer 것만 보고, 내용 길이만 바뀐 경우(위치 그대로)는 무시한다.
        private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (!ReferenceEquals(e.OriginalSource, _viewer) || (e.VerticalChange == 0 && e.HorizontalChange == 0)) return;
            RestartTimer();
            Update();
        }

        private void OnPointerChanged(object sender, MouseEventArgs e) => Update();

        private void OnPointerLeft(object sender, MouseEventArgs e)
        {
            RestartTimer();
            Update();
        }

        private void OnCaptureChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.NewValue is false) RestartTimer();
            Update();
        }

        private void RestartTimer()
        {
            _timer.Stop();
            _timer.Interval = HideDelay;
            _timer.Start();
        }

        public void Update()
        {
            if (_viewer is not { } viewer) return;
            bool wanted = viewer.IsMouseOver || viewer.IsMouseCaptureWithin || _timer.IsEnabled
                || OvlPreview.GetState(_host) != OvlPreviewState.None || OvlPreview.GetState(viewer) != OvlPreviewState.None;
            if (_shown == wanted) return;
            bool first = _shown is null;
            _shown = wanted;
            int fade = ++_fade;
            // IsBarShown은 막대가 화면에 남아 있는 동안 true다. 나타날 때는 바로 켜고, 사라질 때는 전환이 끝난 뒤 끈다(그 사이 다시 나타나면 끄지 않는다).
            if (wanted) SetOnScreen(true);
            bool animated = false;
            foreach (var bar in _bars)
                animated |= Fade(bar, wanted, immediate: first || OvlMotion.IsReduced || !bar.IsLoaded, wanted ? null : () => { if (fade == _fade && _shown == false) SetOnScreen(false); });
            if (!wanted && !animated) SetOnScreen(false);
        }

        private int _fade;

        private void SetOnScreen(bool value)
        {
            if (GetIsBarShown(_host) != value) _host.SetValue(IsBarShownPropertyKey, value);
        }

        /// <summary>막대 투명도를 바꾼다. 전환을 걸었으면 true이고, 전환이 끝나면 completed를 부른다.</summary>
        private static bool Fade(ScrollBar bar, bool show, bool immediate, Action? completed)
        {
            // 숨은 막대는 누를 수 없게 해 그 자리의 행이 클릭 · 올림을 받는다. 포인터가 목록에 들어오면 곧 보이므로 막대를 쓰는 데 지장이 없다.
            bar.IsHitTestVisible = show;
            double to = show ? 1 : 0;
            if (immediate)
            {
                bar.BeginAnimation(UIElement.OpacityProperty, null);
                bar.Opacity = to;
                return false;
            }
            var duration = bar.TryFindResource(show ? "Ovl.Motion.Ms120" : "Ovl.Motion.Ms200") is Duration found
                ? found : new Duration(TimeSpan.FromMilliseconds(show ? 120 : 200));
            var animation = new DoubleAnimation(to, duration) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            if (completed is not null) animation.Completed += (_, _) => completed();
            bar.BeginAnimation(UIElement.OpacityProperty, animation);
            return true;
        }

        /// <summary>요소 자신이 ScrollViewer이면 그것, 아니면 그 요소 템플릿에서 만든 ScrollViewer(TemplatedParent가 요소인 것) 가운데 가장 바깥 것.</summary>
        private static ScrollViewer? FindViewer(FrameworkElement host)
        {
            if (host is ScrollViewer self) return self;
            (host as Control)?.ApplyTemplate();
            var queue = new Queue<DependencyObject>();
            queue.Enqueue(host);
            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                int count = VisualTreeHelper.GetChildrenCount(current);
                for (int index = 0; index < count; index++)
                {
                    var child = VisualTreeHelper.GetChild(current, index);
                    if (child is ScrollViewer viewer && ReferenceEquals(viewer.TemplatedParent, host)) return viewer;
                    if (child is FrameworkElement { TemplatedParent: var parent } && ReferenceEquals(parent, host)) queue.Enqueue(child);
                }
            }
            return null;
        }
    }
}
