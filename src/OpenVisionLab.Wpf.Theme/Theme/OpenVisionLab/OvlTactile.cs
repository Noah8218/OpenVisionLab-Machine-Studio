using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>
/// 역할: 템플릿을 복제하지 않고 어떤 ButtonBase(RadioButton · ToggleButton · Button)에든 시안 tactile(hover 위로 1px + 그림자, 눌림 0.97 축소)을 켜는 첨부 속성 IsEnabled.
/// 흐름: IsEnabled=true → Loaded에서 RenderTransform(Scale · Translate) 설치 + MouseEnter · MouseLeave · IsEnabledChanged · IsPressed 변경 구독 → Update가 상태(0 평소, 1 hover, 2 눌림)를 계산해 OvlMotion.TactileState(변환 130ms)와 hover 그림자(Effect)에 반영. Unloaded에서 구독을 모두 해제하고 상태 0으로 되돌린다.
/// 상태: 요소별 값은 첨부 속성에만 둔다(변환 설치 여부, 우리가 단 DropShadowEffect). 동작 줄이기이면 변환은 OvlMotion이 무시하고 그림자는 달지 않는다. UI 스레드 전용.
/// 연관 클래스: OvlMotion(TactileState · Timing · IsReduced), OpenVisionLab.Controls.Buttons.xaml(Ovl.Button.Template의 OvlMotion.Tactile 트리거 — 템플릿이 따로 있는 단추용).
/// </summary>
public static class OvlTactile
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(OvlTactile), new PropertyMetadata(false, OnIsEnabledChanged));

    private static readonly DependencyProperty OwnsTransformProperty = DependencyProperty.RegisterAttached("OwnsTransform", typeof(bool), typeof(OvlTactile));
    private static readonly DependencyProperty ShadowProperty = DependencyProperty.RegisterAttached("Shadow", typeof(DropShadowEffect), typeof(OvlTactile));
    private static readonly DependencyProperty PreferenceHandlerProperty = DependencyProperty.RegisterAttached("PreferenceHandler", typeof(EventHandler), typeof(OvlTactile));

    private static readonly DependencyPropertyDescriptor Pressed = DependencyPropertyDescriptor.FromProperty(ButtonBase.IsPressedProperty, typeof(ButtonBase));
    private static readonly MouseEventHandler OnMouse = (s, _) => Update((ButtonBase)s);
    private static readonly DependencyPropertyChangedEventHandler OnEnabled = (s, _) => Update((ButtonBase)s);
    private static readonly EventHandler OnPressed = (s, _) => Update((ButtonBase)s!);
    private static readonly RoutedEventHandler OnLoaded = (s, _) => Connect((ButtonBase)s);
    private static readonly RoutedEventHandler OnUnloaded = (s, _) => { var b = (ButtonBase)s; Disconnect(b); Apply(b, 0); };

    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    // 눌림만 있고 마우스가 밖이면 0이다(기존 Tactile 템플릿의 MultiTrigger와 같다).
    internal static int StateFor(bool isEnabled, bool isMouseOver, bool isPressed) => !isEnabled ? 0 : isMouseOver && isPressed ? 2 : isMouseOver ? 1 : 0;

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ButtonBase button) return;
        button.Loaded -= OnLoaded;
        button.Unloaded -= OnUnloaded;
        if ((bool)e.NewValue)
        {
            button.Loaded += OnLoaded;
            button.Unloaded += OnUnloaded;
            if (button.IsLoaded) Connect(button);
            return;
        }
        Disconnect(button);
        Apply(button, 0);
        if ((bool)button.GetValue(OwnsTransformProperty))
        {
            button.ClearValue(UIElement.RenderTransformProperty);
            button.ClearValue(UIElement.RenderTransformOriginProperty);
            button.ClearValue(OwnsTransformProperty);
        }
        if (button.GetValue(ShadowProperty) is DropShadowEffect shadow)
        {
            if (ReferenceEquals(button.Effect, shadow)) button.Effect = null; // 끄는 즉시 뗀다(페이드 Completed를 기다리지 않는다).
            button.ClearValue(ShadowProperty);
        }
    }

    private static void Connect(ButtonBase button)
    {
        // 다른 변환이 이미 있으면 덮어쓰지 않고 그림자만 쓴다.
        if (!(bool)button.GetValue(OwnsTransformProperty) && ReferenceEquals(button.RenderTransform, Transform.Identity))
        {
            button.RenderTransform = new TransformGroup { Children = { new ScaleTransform(1, 1), new TranslateTransform(0, 0) } };
            if (button.RenderTransformOrigin == default) button.RenderTransformOrigin = new Point(0.5, 0.5);
            button.SetValue(OwnsTransformProperty, true);
        }
        Disconnect(button); // AddValueChanged는 중복 등록되므로 먼저 해제한다.
        button.MouseEnter += OnMouse;
        button.MouseLeave += OnMouse;
        button.IsEnabledChanged += OnEnabled;
        Pressed.AddValueChanged(button, OnPressed);
        EventHandler preference = (_, _) =>
        {
            void UpdatePreference()
            {
                if (!button.IsLoaded || !GetIsEnabled(button)) return;
                if ((bool)button.GetValue(OwnsTransformProperty)) OvlMotion.ResetTactileForReducedMotion(button);
                Update(button);
            }
            if (button.Dispatcher.CheckAccess()) UpdatePreference();
            else _ = button.Dispatcher.InvokeAsync(UpdatePreference);
        };
        button.SetValue(PreferenceHandlerProperty, preference);
        OvlMotion.PreferenceChanged += preference;
        Update(button);
    }

    private static void Disconnect(ButtonBase button)
    {
        button.MouseEnter -= OnMouse;
        button.MouseLeave -= OnMouse;
        button.IsEnabledChanged -= OnEnabled;
        Pressed.RemoveValueChanged(button, OnPressed);
        if (button.GetValue(PreferenceHandlerProperty) is EventHandler preference)
        {
            OvlMotion.PreferenceChanged -= preference;
            button.ClearValue(PreferenceHandlerProperty);
        }
    }

    private static void Update(ButtonBase button) => Apply(button, StateFor(button.IsEnabled, button.IsMouseOver, button.IsPressed));

    private static void Apply(ButtonBase button, int state)
    {
        if ((bool)button.GetValue(OwnsTransformProperty)) OvlMotion.SetTactileState(button, state);
        var shadow = button.GetValue(ShadowProperty) as DropShadowEffect;
        if (OvlMotion.IsReduced)
        {
            if (shadow is not null && ReferenceEquals(button.Effect, shadow)) button.Effect = null;
            button.ClearValue(ShadowProperty);
            return;
        }
        if (state == 1 && (button.Effect is null || (shadow is not null && ReferenceEquals(button.Effect, shadow))))
        {
            if (shadow is null)
            {
                shadow = new DropShadowEffect { BlurRadius = 8, ShadowDepth = 3, Direction = 270, Color = (Color)ColorConverter.ConvertFromString("#0F172A"), Opacity = 0, RenderingBias = RenderingBias.Performance };
                button.SetValue(ShadowProperty, shadow);
                button.Effect = shadow;
            }
            Fade(button, shadow, 0.08, null);
        }
        else if (shadow is not null && ReferenceEquals(button.Effect, shadow))
        {
            Fade(button, shadow, 0, () =>
            {
                // 그 사이 hover로 돌아왔으면 그대로 둔다.
                if (ReferenceEquals(button.Effect, shadow) && StateFor(button.IsEnabled, button.IsMouseOver, button.IsPressed) != 1) { button.Effect = null; button.ClearValue(ShadowProperty); }
            });
        }
    }

    private static void Fade(ButtonBase button, DropShadowEffect shadow, double to, Action? completed)
    {
        var (duration, spline) = OvlMotion.Timing(button, "Ovl.Motion.Ms130", "Ovl.Ease.ease", 130, new KeySpline(0.25, 0.1, 0.25, 1));
        var animation = new DoubleAnimationUsingKeyFrames { Duration = duration };
        animation.KeyFrames.Add(new SplineDoubleKeyFrame(to, KeyTime.FromPercent(1), spline));
        if (completed is not null) animation.Completed += (_, _) => completed();
        shadow.BeginAnimation(DropShadowEffect.OpacityProperty, animation);
    }
}
