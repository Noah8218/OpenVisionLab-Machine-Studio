using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>
/// 누를 자리를 알리는 청록 펄스 링. IsTarget=True를 단 요소 둘레에 겹쳐 그린다(s6Pulse 1.2s · 퍼짐 8). 셸과 모듈 화면이 함께 쓴다.
/// ScrollIntoView=True이면 링을 처음 그릴 때 그 요소가 보이도록 스크롤한다.
/// </summary>
public static class OvlPulse
{
    private sealed record PulseAttachment(AdornerLayer Layer, PulseAdorner Adorner);
    private static readonly ConditionalWeakTable<FrameworkElement, PulseAttachment> Active = new();
    public static readonly DependencyProperty IsTargetProperty = DependencyProperty.RegisterAttached(
        "IsTarget", typeof(bool), typeof(OvlPulse), new PropertyMetadata(false, OnIsTargetChanged));

    public static bool GetIsTarget(DependencyObject element) => (bool)element.GetValue(IsTargetProperty);
    public static void SetIsTarget(DependencyObject element, bool value) => element.SetValue(IsTargetProperty, value);

    public static readonly DependencyProperty ScrollIntoViewProperty = DependencyProperty.RegisterAttached(
        "ScrollIntoView", typeof(bool), typeof(OvlPulse), new PropertyMetadata(false));

    public static bool GetScrollIntoView(DependencyObject element) => (bool)element.GetValue(ScrollIntoViewProperty);
    public static void SetScrollIntoView(DependencyObject element, bool value) => element.SetValue(ScrollIntoViewProperty, value);

    private static void OnIsTargetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;
        element.Loaded -= OnTargetLoaded;
        element.Unloaded -= OnTargetUnloaded;
        element.IsVisibleChanged -= OnTargetVisibilityChanged;
        RemovePulse(element);
        if (!(bool)e.NewValue) return;
        element.Loaded += OnTargetLoaded;
        element.Unloaded += OnTargetUnloaded;
        element.IsVisibleChanged += OnTargetVisibilityChanged;
        if (element.IsLoaded && element.IsVisible) AddPulse(element);
    }

    private static void OnTargetLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { IsVisible: true } element) AddPulse(element);
    }

    private static void OnTargetVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not FrameworkElement element) return;
        if (element.IsLoaded && element.IsVisible) AddPulse(element);
        else RemovePulse(element);
    }
    private static void OnTargetUnloaded(object sender, RoutedEventArgs e) => RemovePulse((FrameworkElement)sender);

    private static void AddPulse(FrameworkElement element)
    {
        var layer = AdornerLayer.GetAdornerLayer(element);
        if (layer is null) return;
        if (Active.TryGetValue(element, out var existing))
        {
            if (ReferenceEquals(existing.Layer, layer) && layer.GetAdorners(element)?.Contains(existing.Adorner) == true) return;
            RemovePulse(element);
        }
        if (layer.GetAdorners(element)?.OfType<PulseAdorner>().Any() == true) return;
        var adorner = new PulseAdorner(element);
        Active.AddOrUpdate(element, new PulseAttachment(layer, adorner));
        layer.Add(adorner);
        if (GetScrollIntoView(element)) element.BringIntoView();
    }

    private static void RemovePulse(FrameworkElement element)
    {
        if (Active.TryGetValue(element, out var attachment))
        {
            Active.Remove(element);
            attachment.Adorner.Stop();
            attachment.Layer.Remove(attachment.Adorner);
        }
        var layer = AdornerLayer.GetAdornerLayer(element);
        if (layer?.GetAdorners(element) is not { } adorners) return;
        foreach (var adorner in adorners.OfType<PulseAdorner>()) { adorner.Stop(); layer.Remove(adorner); }
    }

    /// <summary>요소 둘레에 퍼짐 0→8 · 투명도 .5→0을 되풀이하는 링. 시안 `0%,100% 0 spread / 50% 8px 투명`을 AutoReverse로 옮겼다.</summary>
    private sealed class PulseAdorner : Adorner
    {
        private static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
            nameof(Progress), typeof(double), typeof(PulseAdorner), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

        private readonly double _spread;
        private readonly Color _color;
        private bool _stopped;

        public PulseAdorner(UIElement adorned) : base(adorned)
        {
            IsHitTestVisible = false;
            _spread = TryFindResource("Ovl.Motion.s6Pulse.SpreadTo") is double spread ? spread : 8;
            _color = TryFindResource("Ovl.Motion.s6Pulse.Color") is Color color ? color : Color.FromArgb(0x80, 0x0F, 0x76, 0x6E);
            // 실행 중 동작 줄이기 전환을 받는다. 구독은 Loaded에서 걸고 Unloaded · Stop에서 풀어 링이 쌓이지 않게 한다.
            Loaded += (_, _) =>
            {
                if (_stopped) return;
                OvlMotion.PreferenceChanged -= OnPreferenceChanged;
                OvlMotion.PreferenceChanged += OnPreferenceChanged;
                Apply();
            };
            Unloaded += (_, _) => OvlMotion.PreferenceChanged -= OnPreferenceChanged;
            Apply();
        }

        private void OnPreferenceChanged(object? sender, EventArgs e)
        {
            if (_stopped) return;
            if (Dispatcher.CheckAccess()) ApplyIfActive();
            else _ = Dispatcher.InvokeAsync(ApplyIfActive);
        }

        private void ApplyIfActive()
        {
            if (!_stopped && IsLoaded) Apply();
        }

        // 동작 줄이기이면 움직이지 않고 링을 고정해 위치만 알린다. 꺼지면 다시 반복 애니메이션을 건다.
        private void Apply()
        {
            if (_stopped) return;
            if (OvlMotion.IsReduced)
            {
                BeginAnimation(ProgressProperty, null);
                Progress = 0.5;
                return;
            }
            var half = TryFindResource("Ovl.Motion.s6Pulse.Duration") is Duration duration && duration.HasTimeSpan ? duration.TimeSpan / 2 : TimeSpan.FromSeconds(0.6);
            BeginAnimation(ProgressProperty, new DoubleAnimation(0, 1, half)
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut },
            });
        }

        private double Progress
        {
            get => (double)GetValue(ProgressProperty);
            set => SetValue(ProgressProperty, value);
        }

        public void Stop()
        {
            _stopped = true;
            OvlMotion.PreferenceChanged -= OnPreferenceChanged;
            BeginAnimation(ProgressProperty, null);
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            var spread = _spread * Progress;
            if (spread <= 0) return;
            var brush = new SolidColorBrush(Color.FromArgb((byte)(_color.A * (1 - Progress)), _color.R, _color.G, _color.B));
            brush.Freeze();
            var inner = new Rect(AdornedElement.RenderSize);
            var ring = new CombinedGeometry(GeometryCombineMode.Exclude,
                new RectangleGeometry(Rect.Inflate(inner, spread, spread), 5 + spread, 5 + spread),
                new RectangleGeometry(inner, 5, 5));
            drawingContext.DrawGeometry(brush, null, ring);
        }
    }
}
