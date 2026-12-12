using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>Draws a pointer spotlight and tilted edge on a card without transforming its content or input bounds.</summary>
public static class OvlCardInteraction
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(OvlCardInteraction), new PropertyMetadata(false, OnIsEnabledChanged));

    private static readonly DependencyProperty InteractionProperty = DependencyProperty.RegisterAttached(
        "Interaction", typeof(CardInteraction), typeof(OvlCardInteraction), new PropertyMetadata(null));

    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);
    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not FrameworkElement card) return;
        (card.GetValue(InteractionProperty) as CardInteraction)?.Detach();
        card.SetValue(InteractionProperty, (bool)args.NewValue ? new CardInteraction(card) : null);
    }

    internal static void SetPointer(FrameworkElement card, Point? position) =>
        (card.GetValue(InteractionProperty) as CardInteraction)?.SetPointer(position);

    private sealed class CardInteraction
    {
        private readonly FrameworkElement _card;
        private AdornerLayer? _layer;
        private CardChrome? _chrome;

        internal CardInteraction(FrameworkElement card)
        {
            _card = card;
            card.Loaded += OnLoaded;
            card.Unloaded += OnUnloaded;
            card.MouseEnter += OnPointer;
            card.MouseMove += OnPointer;
            card.MouseLeave += OnLeave;
            card.IsEnabledChanged += OnCardChanged;
            card.DataContextChanged += OnCardChanged;
            if (card.IsLoaded) AttachChrome();
        }

        internal void Detach()
        {
            _card.Loaded -= OnLoaded;
            _card.Unloaded -= OnUnloaded;
            _card.MouseEnter -= OnPointer;
            _card.MouseMove -= OnPointer;
            _card.MouseLeave -= OnLeave;
            _card.IsEnabledChanged -= OnCardChanged;
            _card.DataContextChanged -= OnCardChanged;
            RemoveChrome();
        }

        private void OnLoaded(object sender, RoutedEventArgs args) => AttachChrome();
        private void OnUnloaded(object sender, RoutedEventArgs args) => RemoveChrome();
        private void OnLeave(object sender, MouseEventArgs args) => SetPointer(null);
        private void OnCardChanged(object sender, DependencyPropertyChangedEventArgs args) => _chrome?.Reset();

        private void OnPointer(object sender, MouseEventArgs args)
        {
            if (args.StylusDevice?.TabletDevice.Type == TabletDeviceType.Touch) return;
            var position = args.GetPosition(_card);
            if (new Rect(_card.RenderSize).Contains(position)) SetPointer(position);
        }

        internal void SetPointer(Point? position)
        {
            if (_chrome is not null && _card.IsEnabled) _chrome.SetPointer(position, OvlMotion.IsReduced);
        }

        private void AttachChrome()
        {
            if (_chrome is not null) return;
            _layer = AdornerLayer.GetAdornerLayer(_card);
            if (_layer is null) return;
            _chrome = new CardChrome(_card);
            _layer.Add(_chrome);
        }

        private void RemoveChrome()
        {
            if (_chrome is null) return;
            _chrome.Reset();
            _layer?.Remove(_chrome);
            _chrome = null;
            _layer = null;
        }
    }

    internal sealed class CardChrome : Adorner
    {
        private static readonly DependencyProperty XAngleProperty = AngleProperty("XAngle");
        private static readonly DependencyProperty YAngleProperty = AngleProperty("YAngle");
        private static readonly Duration TiltDuration = new(TimeSpan.FromMilliseconds(250));
        private static readonly Duration SpotlightDuration = new(TimeSpan.FromMilliseconds(350));
        private static readonly CubicEase EaseOut = new() { EasingMode = EasingMode.EaseOut };
        private readonly RadialGradientBrush _spotlight = new()
        {
            MappingMode = BrushMappingMode.Absolute, RadiusX = 380, RadiusY = 380,
            GradientStops = new GradientStopCollection
            {
                new(Color.FromArgb(23, 11, 118, 111), 0),
                new(Color.FromArgb(0, 11, 118, 111), 0.7)
            }
        };
        private readonly Pen _edge = new(new SolidColorBrush(Color.FromArgb(64, 11, 118, 111)), 1);

        static CardChrome() => EaseOut.Freeze();

        internal CardChrome(UIElement card) : base(card)
        {
            IsHitTestVisible = false;
            Focusable = false;
            Opacity = 0;
        }

        internal Point Center => _spotlight.Center;
        internal double XAngle => (double)GetValue(XAngleProperty);
        internal double YAngle => (double)GetValue(YAngleProperty);

        internal void SetPointer(Point? position, bool reduced)
        {
            var size = AdornedElement.RenderSize;
            if (size.Width <= 0 || size.Height <= 0) return;
            if (position is { } point)
            {
                _spotlight.Center = _spotlight.GradientOrigin = reduced
                    ? new Point(size.Width / 2, size.Height / 2) : point;
                InvalidateVisual();
            }

            var target = reduced ? null : position;
            Animate(OpacityProperty, position.HasValue ? 1 : 0, SpotlightDuration, reduced);
            Animate(XAngleProperty, target is { } x ? (0.5 - Math.Clamp(x.Y / size.Height, 0, 1)) * 8 : 0, TiltDuration, reduced);
            Animate(YAngleProperty, target is { } y ? (Math.Clamp(y.X / size.Width, 0, 1) - 0.5) * 8 : 0, TiltDuration, reduced);
        }

        internal void Reset()
        {
            Animate(OpacityProperty, 0, SpotlightDuration, immediate: true);
            Animate(XAngleProperty, 0, TiltDuration, immediate: true);
            Animate(YAngleProperty, 0, TiltDuration, immediate: true);
        }

        protected override void OnRender(DrawingContext drawing)
        {
            var size = AdornedElement.RenderSize;
            if (size.Width <= 4 || size.Height <= 4) return;
            var bounds = new Rect(size);
            drawing.PushClip(new RectangleGeometry(bounds, 6, 6));
            drawing.DrawRectangle(_spotlight, null, bounds);
            if (XAngle != 0 || YAngle != 0)
            {
                double cx = size.Width / 2, cy = size.Height / 2;
                var (sx, cosineX) = Math.SinCos(XAngle * Math.PI / 180);
                var (sy, cosineY) = Math.SinCos(YAngle * Math.PI / 180);
                Point Project(Point point)
                {
                    double x = point.X - cx, y = point.Y - cy;
                    double depth = y * sx * cosineY - x * sy;
                    double projection = 1000 / (1000 + depth);
                    return new Point(cx + (x * cosineY + y * sx * sy) * projection, cy + y * cosineX * projection);
                }

                var edge = new StreamGeometry();
                using (var figure = edge.Open())
                {
                    figure.BeginFigure(Project(new Point(2, 2)), isFilled: false, isClosed: true);
                    figure.LineTo(Project(new Point(size.Width - 2, 2)), true, false);
                    figure.LineTo(Project(new Point(size.Width - 2, size.Height - 2)), true, false);
                    figure.LineTo(Project(new Point(2, size.Height - 2)), true, false);
                }
                drawing.DrawGeometry(null, _edge, edge);
            }
            drawing.Pop();
        }

        private void Animate(DependencyProperty property, double target, Duration duration, bool immediate)
        {
            double current = (double)GetValue(property);
            if (!immediate && (double)GetAnimationBaseValue(property) == target) return;
            BeginAnimation(property, null);
            SetValue(property, target);
            if (!immediate && current != target)
                BeginAnimation(property, new DoubleAnimation(current, target, duration) { EasingFunction = EaseOut, FillBehavior = FillBehavior.Stop });
        }

        private static DependencyProperty AngleProperty(string name) => DependencyProperty.Register(
            name, typeof(double), typeof(CardChrome), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
    }
}
