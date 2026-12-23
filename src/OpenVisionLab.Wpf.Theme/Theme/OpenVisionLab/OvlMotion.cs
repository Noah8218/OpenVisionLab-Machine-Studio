using System;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>
/// 역할: OpenVisionLab.Motion.xaml의 시안 keyframes(Storyboard)를 요소 하나에 한 번 재생하고, 끝나면 속성을 붙잡지 않게 정리한다. 또 상태 덧씌움층(hover · 선택 · 눌림)의 Opacity 전환(StateOpacity)과 가로 위치 전환(OffsetX, 설정 창 스위치 손잡이)을 맡는다.
/// 흐름: Enter 첨부 속성 → Loaded/보이게 될 때 Play(PlayWhen은 값이 true로 바뀔 때 PlayName을 Play) → 자원 복제 + 변환 준비 → Begin → 끝나면 Remove, Unloaded에서 Stop. StateOpacity 값이 바뀌면 동작 줄이기는 즉시 대입, 아니면 StateDuration/StateEase 자원으로 Opacity를 애니메이션한다.
/// 상태: 정적이며 값을 두지 않는다. 요소별 진행 중 Storyboard와 변환 준비 여부는 첨부 속성에만 보관한다(UI 스레드 전용).
/// 연관 클래스: OpenVisionLab.Motion.xaml(Storyboard 자원), RunStartDialogView · RunSettingsDialogView(대화상자 등장 r85DlgIn), OpenVisionLab.Controls.Buttons.xaml · Inputs.xaml(StateOpacity를 템플릿 트리거가 설정).
/// </summary>
public static class OvlMotion
{
    private const string Prefix = "Ovl.Motion.";

    static OvlMotion()
    {
        SystemParameters.StaticPropertyChanged += (_, change) =>
        {
            if (change.PropertyName == nameof(SystemParameters.ClientAreaAnimation) && _reducedOverride is null)
                PreferenceChanged?.Invoke(null, EventArgs.Empty);
        };
    }

    // 셸·모듈 어셈블리의 반복 효과(제목 줄 빛줄기, 흐름도 실행 카드)가 실행 중 전환을 받아야 해서 internal에서 넓혔다. 시스템 설정 알림 스레드에서 올 수 있다.
    public static event EventHandler? PreferenceChanged;

    public static readonly DependencyProperty EnterProperty = DependencyProperty.RegisterAttached(
        "Enter", typeof(string), typeof(OvlMotion), new PropertyMetadata(null, OnEnterChanged));

    /// <summary>재생할 모션 이름(시안 keyframes 이름). PlayWhen과 함께 쓴다.</summary>
    public static readonly DependencyProperty PlayNameProperty = DependencyProperty.RegisterAttached(
        "PlayName", typeof(string), typeof(OvlMotion), new PropertyMetadata(null));

    /// <summary>PlayWhen이 true로 바뀔 때 PlayName 모션을 1회 재생한다. 요소가 항상 보이고 상태만 바뀌는 막대용(Enter는 보이게 될 때만 재생).</summary>
    public static readonly DependencyProperty PlayWhenProperty = DependencyProperty.RegisterAttached(
        "PlayWhen", typeof(bool), typeof(OvlMotion), new PropertyMetadata(false, OnPlayWhenChanged));

    private static readonly DependencyProperty RunningProperty = DependencyProperty.RegisterAttached("Running", typeof(Storyboard), typeof(OvlMotion));
    private static readonly DependencyProperty GroupProperty = DependencyProperty.RegisterAttached("Group", typeof(TransformGroup), typeof(OvlMotion));

    /// <summary>상태 덧씌움층(별도 Border)에 거는 목표 Opacity. 값이 바뀌면 시안 `transition: ... var(--dur-1) var(--ease-std)`처럼 전환하고, 동작 줄이기이면 즉시 대입한다. 기본 0(꺼짐).</summary>
    public static readonly DependencyProperty StateOpacityProperty = DependencyProperty.RegisterAttached(
        "StateOpacity", typeof(double), typeof(OvlMotion), new PropertyMetadata(0d, OnStateOpacityChanged));

    /// <summary>StateOpacity 전환 시간 자원 키(Duration). 시안 선언이 dur-1이 아니면 요소에서 바꾼다(예: .r61-item-row의 0.1s = Ovl.Motion.Ms100).</summary>
    public static readonly DependencyProperty StateDurationProperty = DependencyProperty.RegisterAttached(
        "StateDuration", typeof(string), typeof(OvlMotion), new PropertyMetadata("Ovl.Duration.dur-1"));

    /// <summary>StateOpacity 전환 가감속 자원 키(KeySpline).</summary>
    public static readonly DependencyProperty StateEaseProperty = DependencyProperty.RegisterAttached(
        "StateEase", typeof(string), typeof(OvlMotion), new PropertyMetadata("Ovl.Ease.ease-std"));

    /// <summary>true이고 동작 줄이기이면 StateOpacity가 아무것도 하지 않는다. 시안 hover 그림자는 prefers-reduced-motion: no-preference 안에서만 정의돼 줄이기에서는 아예 없다.</summary>
    public static readonly DependencyProperty SkipWhenReducedProperty = DependencyProperty.RegisterAttached(
        "SkipWhenReduced", typeof(bool), typeof(OvlMotion), new PropertyMetadata(false));

    /// <summary>단추 템플릿이 읽는 표시용 값(장면 도구 단추의 hover 들림 · 눌림 축소를 쓸지). 이 속성 자체에는 핸들러가 없다.</summary>
    public static readonly DependencyProperty TactileProperty = DependencyProperty.RegisterAttached(
        "Tactile", typeof(bool), typeof(OvlMotion), new PropertyMetadata(false));

    /// <summary>단추 Face(RenderTransform = TransformGroup[ScaleTransform, TranslateTransform])의 상태. 0 평소, 1 hover(위로 1px), 2 눌림(0.97 축소). 시안 transform 130ms r42-smooth 전환이며 동작 줄이기에서는 무시한다.</summary>
    public static readonly DependencyProperty TactileStateProperty = DependencyProperty.RegisterAttached(
        "TactileState", typeof(int), typeof(OvlMotion), new PropertyMetadata(0, OnTactileStateChanged));

    public static double GetStateOpacity(DependencyObject element) => (double)element.GetValue(StateOpacityProperty);

    public static void SetStateOpacity(DependencyObject element, double value) => element.SetValue(StateOpacityProperty, value);

    public static string GetStateDuration(DependencyObject element) => (string)element.GetValue(StateDurationProperty);

    public static void SetStateDuration(DependencyObject element, string value) => element.SetValue(StateDurationProperty, value);

    public static string GetStateEase(DependencyObject element) => (string)element.GetValue(StateEaseProperty);

    public static void SetStateEase(DependencyObject element, string value) => element.SetValue(StateEaseProperty, value);

    public static bool GetSkipWhenReduced(DependencyObject element) => (bool)element.GetValue(SkipWhenReducedProperty);

    public static void SetSkipWhenReduced(DependencyObject element, bool value) => element.SetValue(SkipWhenReducedProperty, value);

    public static bool GetTactile(DependencyObject element) => (bool)element.GetValue(TactileProperty);

    public static void SetTactile(DependencyObject element, bool value) => element.SetValue(TactileProperty, value);

    /// <summary>요소를 가로로 옮길 목표 X(px, TranslateTransform.X). 값이 바뀌면 StateDuration/StateEase 자원으로 옮기고, Loaded 전이거나 동작 줄이기이면 바로 대입한다.
    /// 시안 설정 창 스위치 손잡이(`#r57Set .sw::after{transition:left .12s}`)처럼 위치만 미끄러지는 곳에 쓴다. 요소에 다른 RenderTransform이 이미 있으면 아무것도 하지 않는다.</summary>
    public static readonly DependencyProperty OffsetXProperty = DependencyProperty.RegisterAttached(
        "OffsetX", typeof(double), typeof(OvlMotion), new PropertyMetadata(0d, OnOffsetXChanged));

    public static double GetOffsetX(DependencyObject element) => (double)element.GetValue(OffsetXProperty);

    public static void SetOffsetX(DependencyObject element, double value) => element.SetValue(OffsetXProperty, value);

    public static int GetTactileState(DependencyObject element) => (int)element.GetValue(TactileStateProperty);

    public static void SetTactileState(DependencyObject element, int value) => element.SetValue(TactileStateProperty, value);

    // 시험에서 운영체제 설정과 무관하게 동작 줄이기를 고정하는 지점이다.
    private static bool? _reducedOverride;
    internal static bool? ReducedOverride
    {
        get => _reducedOverride;
        set
        {
            bool wasReduced = IsReduced;
            _reducedOverride = value;
            if (IsReduced != wasReduced) PreferenceChanged?.Invoke(null, EventArgs.Empty);
        }
    }

    /// <summary>시안 prefers-reduced-motion: reduce에 해당한다. 앱 안의 별도 끄기 옵션은 시안에 없다.</summary>
    public static bool IsReduced => ReducedOverride ?? !SystemParameters.ClientAreaAnimation;

    public static string? GetEnter(DependencyObject element) => (string?)element.GetValue(EnterProperty);

    public static void SetEnter(DependencyObject element, string? value) => element.SetValue(EnterProperty, value);

    public static string? GetPlayName(DependencyObject element) => (string?)element.GetValue(PlayNameProperty);

    public static void SetPlayName(DependencyObject element, string? value) => element.SetValue(PlayNameProperty, value);

    public static bool GetPlayWhen(DependencyObject element) => (bool)element.GetValue(PlayWhenProperty);

    public static void SetPlayWhen(DependencyObject element, bool value) => element.SetValue(PlayWhenProperty, value);

    /// <summary>name(시안 keyframes 이름)을 한 번 재생한다. 동작 줄이기이거나 자원이 없으면 null이다.</summary>
    public static Storyboard? Play(FrameworkElement element, string name)
    {
        Stop(element);
        if (element.TryFindResource(Prefix + name) is not Storyboard template) return null;
        if (IsReduced)
        {
            // 끝 값이 평소 값이 아닌 모션만 시안의 reduce 규칙 값(.ReducedOpacity)을 적용한다.
            if (element.TryFindResource(Prefix + name + ".ReducedOpacity") is double opacity) element.Opacity = opacity;
            return null;
        }
        var storyboard = template.Clone();
        if (!PrepareTransform(element))
        {
            Debug.WriteLine($"OvlMotion: {element.GetType().Name} already has a RenderTransform; '{name}' plays opacity only.");
            foreach (var child in storyboard.Children.Where(c => Storyboard.GetTargetProperty(c)?.Path.Contains("RenderTransform") == true).ToList()) storyboard.Children.Remove(child);
        }
        bool holdsEnd = storyboard.Children.Any(c => c.FillBehavior == FillBehavior.HoldEnd);
        if (!holdsEnd && storyboard.RepeatBehavior != RepeatBehavior.Forever)
            storyboard.Completed += (_, _) => { if (ReferenceEquals(element.GetValue(RunningProperty), storyboard)) Stop(element); };
        element.SetValue(RunningProperty, storyboard);
        storyboard.Begin(element, HandoffBehavior.SnapshotAndReplace, true);
        return storyboard;
    }

    /// <summary>진행 중인 재생을 멈추고 애니메이션 시계를 속성에서 뗀다.</summary>
    public static void Stop(FrameworkElement element)
    {
        if (element.GetValue(RunningProperty) is not Storyboard running) return;
        element.ClearValue(RunningProperty);
        try
        {
            running.Stop(element);
            running.Remove(element);
        }
        catch (InvalidOperationException) { } // 이미 떼어진 시계(Begin 전 해제 등)는 무시한다.
    }

    // 덧씌움층은 Setter 값이 아니라 Opacity만 바뀌므로 동결된 공유 브러시를 건드리지 않는다. 줄이기는 진행 중 애니메이션도 떼어 바로 대입한다.
    private static void OnStateOpacityChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;
        if (IsReduced && GetSkipWhenReduced(element)) return;
        double to = (double)e.NewValue;
        if (IsReduced)
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            element.Opacity = to;
            return;
        }
        element.BeginAnimation(UIElement.OpacityProperty, CreateStateAnimation(element, to));
    }

    // 자원을 못 찾으면(사전 병합 전) 150ms 선형으로 대신한다. 시험이 시간 · 가감속을 확인하는 지점이기도 하다.
    public static DoubleAnimationUsingKeyFrames CreateStateAnimation(FrameworkElement element, double to)
    {
        var (duration, spline) = Timing(element, GetStateDuration(element), GetStateEase(element), 150, new KeySpline(0, 0, 1, 1));
        var animation = new DoubleAnimationUsingKeyFrames { Duration = duration };
        animation.KeyFrames.Add(new SplineDoubleKeyFrame(to, KeyTime.FromPercent(1), spline));
        return animation;
    }

    // OvlFade가 글자 · 바탕 · 테두리색을 전환할 때 쓴다. 시간 · 가감속은 StateOpacity와 같은 자원(dur-1 / ease-std)이다.
    internal static ColorAnimationUsingKeyFrames CreateColorAnimation(FrameworkElement element, Color to)
    {
        var (duration, spline) = Timing(element, GetStateDuration(element), GetStateEase(element), 150, new KeySpline(0, 0, 1, 1));
        var animation = new ColorAnimationUsingKeyFrames { Duration = duration };
        animation.KeyFrames.Add(new SplineColorKeyFrame(to, KeyTime.FromPercent(1), spline));
        return animation;
    }

    public static (Duration, KeySpline) Timing(FrameworkElement element, string durationKey, string easeKey, double fallbackMs, KeySpline fallbackSpline) =>
        (element.TryFindResource(durationKey) is Duration found ? found : new Duration(TimeSpan.FromMilliseconds(fallbackMs)), element.TryFindResource(easeKey) as KeySpline ?? fallbackSpline);

    // 템플릿 트리거가 값을 바꾸므로 첫 적용은 Loaded 전이다. 그때는 처음 그릴 때부터 목표 위치에 있어야 하므로 애니메이션 없이 대입한다.
    private static void OnOffsetXChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;
        if (element.RenderTransform is not TranslateTransform { IsFrozen: false } move)
        {
            if (!ReferenceEquals(element.RenderTransform, Transform.Identity)) return;
            move = new TranslateTransform();
            element.RenderTransform = move;
        }
        double to = (double)e.NewValue;
        if (IsReduced || !element.IsLoaded)
        {
            move.BeginAnimation(TranslateTransform.XProperty, null);
            move.X = to;
            return;
        }
        double from = move.X; // 진행 중이면 애니메이션이 반영된 현재 위치다.
        move.X = to; // 기본값을 먼저 목표로 두면 애니메이션이 떼어져도 목표에 머문다.
        var (duration, spline) = Timing(element, GetStateDuration(element), GetStateEase(element), 150, new KeySpline(0, 0, 1, 1));
        var animation = new DoubleAnimationUsingKeyFrames { Duration = duration };
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(from, KeyTime.FromPercent(0)));
        animation.KeyFrames.Add(new SplineDoubleKeyFrame(to, KeyTime.FromPercent(1), spline));
        move.BeginAnimation(TranslateTransform.XProperty, animation);
    }

    // 시안 `transition: transform 130ms cubic-bezier(.22,1,.36,1)`: hover translateY(-1px), active scale(.97). 대상 구성이 다르면 아무것도 하지 않는다.
    private static void OnTactileStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;
        ApplyTactileState(element, (int)e.NewValue);
    }

    internal static void ResetTactileForReducedMotion(FrameworkElement element)
    {
        if (IsReduced) ApplyTactileState(element, 0);
    }

    private static void ApplyTactileState(FrameworkElement element, int state)
    {
        if (element.RenderTransform is not TransformGroup { Children.Count: >= 2 } group || group.Children[0] is not ScaleTransform scale || group.Children[1] is not TranslateTransform move) return;
        if (group.IsFrozen || scale.IsFrozen || move.IsFrozen)
        {
            var local = group.Clone();
            element.SetCurrentValue(UIElement.RenderTransformProperty, local);
            scale = (ScaleTransform)local.Children[0];
            move = (TranslateTransform)local.Children[1];
        }
        if (IsReduced)
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            move.BeginAnimation(TranslateTransform.YProperty, null);
            scale.ScaleX = scale.ScaleY = 1;
            move.Y = 0;
            return;
        }
        double scaleTo = state == 2 ? 0.97 : 1, moveTo = state == 1 ? -1 : 0;
        var (duration, spline) = Timing(element, "Ovl.Motion.Ms130", "Ovl.Ease.r42-smooth", 130, new KeySpline(0.22, 1, 0.36, 1));
        DoubleAnimationUsingKeyFrames To(double value)
        {
            var animation = new DoubleAnimationUsingKeyFrames { Duration = duration };
            animation.KeyFrames.Add(new SplineDoubleKeyFrame(value, KeyTime.FromPercent(1), spline));
            return animation;
        }
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, To(scaleTo));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, To(scaleTo));
        move.BeginAnimation(TranslateTransform.YProperty, To(moveTo));
    }

    private static void OnEnterChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;
        element.Loaded -= OnLoaded;
        element.Unloaded -= OnUnloaded;
        element.IsVisibleChanged -= OnVisibleChanged;
        if (e.NewValue is not string)
        {
            Stop(element);
            return;
        }
        element.Loaded += OnLoaded;
        element.Unloaded += OnUnloaded;
        element.IsVisibleChanged += OnVisibleChanged;
        if (element.IsLoaded && element.IsVisible) PlayEnter(element);
    }

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        var element = (FrameworkElement)sender;
        if (element.IsVisible) PlayEnter(element);
    }

    private static void OnUnloaded(object sender, RoutedEventArgs e) => Stop((FrameworkElement)sender);

    private static void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        var element = (FrameworkElement)sender;
        if (e.NewValue is true && element.IsLoaded) PlayEnter(element);
    }

    private static void OnPlayWhenChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && d is FrameworkElement { IsLoaded: true, IsVisible: true } element && GetPlayName(element) is { Length: > 0 } name) Play(element, name);
    }

    private static void PlayEnter(FrameworkElement element)
    {
        if (GetEnter(element) is { Length: > 0 } name) Play(element, name);
    }

    // 다른 변환이 이미 있으면 건드리지 않고 false(그 요소에는 opacity만 재생)를 돌려준다.
    private static bool PrepareTransform(FrameworkElement element)
    {
        if (element.GetValue(GroupProperty) is TransformGroup group && ReferenceEquals(element.RenderTransform, group)) return true;
        if (!ReferenceEquals(element.RenderTransform, Transform.Identity)) return false;
        group = new TransformGroup();
        group.Children.Add(new ScaleTransform(1, 1));
        group.Children.Add(new TranslateTransform());
        element.RenderTransform = group;
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        element.SetValue(GroupProperty, group);
        return true;
    }
}
