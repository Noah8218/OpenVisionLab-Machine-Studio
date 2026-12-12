using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>
/// 역할: 템플릿 안에서 TemplateBinding으로 받은 브러시(글자색 · 바탕 · 테두리)가 Setter로 바뀔 때 시안 `transition: color/background-color/border-color var(--dur-1) var(--ease-std)`처럼 색을 부드럽게 전환한다. OvlFadePresenter는 글자색(TextElement 전경), OvlFadeBorder는 Background · BorderBrush를 맡는다.
/// 흐름: Target/FadeBackground/FadeBorderBrush가 바뀌면 OvlFade.Change가 판정한다. 처음 값 · Loaded 전 · 동작 줄이기 · 단색이 아닌 브러시는 즉시 대입하고, 그 외에는 요소가 가진 SolidColorBrush(옛 색으로 시작)를 걸어 Color만 OvlMotion.CreateColorAnimation으로 전환한 뒤 끝나면 Target 브러시를 그대로 되돌려 공유한다.
/// 상태: 속성(전경 · 바탕 · 테두리)마다 진행 중인 전환(Run)을 비공개 첨부 속성에 보관한다. 전환 중 값이 다시 바뀌면 현재 색에서 새 색으로 이어서 전환하고, 즉시 대입이 오면 전환을 떼어 낸다. UI 스레드 전용.
/// 연관 클래스: OvlMotion(동작 줄이기 판정 · 색 애니메이션), OpenVisionLab.Controls.Buttons.xaml · Inputs.xaml(템플릿이 TemplateBinding으로 연결).
/// </summary>
internal static class OvlFade
{
    internal static readonly DependencyProperty ForegroundRun = DependencyProperty.RegisterAttached("ForegroundRun", typeof(object), typeof(OvlFade));
    internal static readonly DependencyProperty BackgroundRun = DependencyProperty.RegisterAttached("BackgroundRun", typeof(object), typeof(OvlFade));
    internal static readonly DependencyProperty BorderRun = DependencyProperty.RegisterAttached("BorderRun", typeof(object), typeof(OvlFade));

    private sealed class Run
    {
        public required SolidColorBrush Brush { get; init; }
        public ColorAnimationUsingKeyFrames? Latest { get; set; }
    }

    /// <summary>값이 바뀐 e를 slot별 규칙으로 처리한다. assign은 대상 속성에 브러시를 대입한다(null 허용).</summary>
    internal static void Change(FrameworkElement element, DependencyProperty slot, DependencyPropertyChangedEventArgs e, Action<Brush?> assign)
    {
        var run = element.GetValue(slot) as Run;
        var to = e.NewValue as Brush;
        if (e.OldValue is not SolidColorBrush old || to is not SolidColorBrush target || !element.IsLoaded || OvlMotion.IsReduced)
        {
            if (run != null)
            {
                run.Latest = null;
                run.Brush.BeginAnimation(SolidColorBrush.ColorProperty, null);
                element.ClearValue(slot);
            }
            assign(to);
            return;
        }
        if (run == null)
        {
            run = new Run { Brush = new SolidColorBrush(old.Color) };
            element.SetValue(slot, run);
            assign(run.Brush);
        }
        var animation = OvlMotion.CreateColorAnimation(element, target.Color);
        run.Latest = animation;
        var current = run;
        animation.Completed += (_, _) =>
        {
            if (!ReferenceEquals(element.GetValue(slot), current) || !ReferenceEquals(current.Latest, animation)) return;
            element.ClearValue(slot);
            assign(to);
        };
        run.Brush.BeginAnimation(SolidColorBrush.ColorProperty, animation);
    }
}

/// <summary>ContentPresenter에 글자색 전환을 더한다. Target(TemplateBinding Foreground)이 바뀌면 OvlFade 규칙으로 TextElement 전경을 바꾼다.</summary>
public sealed class OvlFadePresenter : ContentPresenter
{
    public static readonly DependencyProperty TargetProperty = DependencyProperty.Register(
        nameof(Target), typeof(Brush), typeof(OvlFadePresenter), new PropertyMetadata(null, OnTargetChanged));

    public Brush? Target { get => (Brush?)GetValue(TargetProperty); set => SetValue(TargetProperty, value); }

    public static readonly DependencyProperty UnderlineProperty = DependencyProperty.Register(
        nameof(Underline), typeof(bool), typeof(OvlFadePresenter), new PropertyMetadata(false, OnUnderlineChanged));

    public bool Underline { get => (bool)GetValue(UnderlineProperty); set => SetValue(UnderlineProperty, value); }

    private static Style? _textStyle;
    private static Style? _underlinedTextStyle;

    // 전역 TextBlock 스타일(FontSize 12)이 단추 글자 크기를 덮어쓰지 않게 한다.
    public OvlFadePresenter() => Resources[typeof(TextBlock)] = _textStyle ?? CreateTextStyle();

    private static Style CreateTextStyle()
    {
        var app = Application.Current;
        var style = new Style(typeof(TextBlock), app?.TryFindResource(typeof(TextBlock)) as Style);
        style.Setters.Add(new Setter(TextBlock.FontSizeProperty, new Binding
        {
            Path = new PropertyPath("(TextElement.FontSize)"),
            RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(OvlFadePresenter), 1),
        }));
        if (app is not null) _textStyle = style;
        return style;
    }

    private static void OnUnderlineChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var presenter = (OvlFadePresenter)sender;
        var textStyle = _textStyle ?? CreateTextStyle();
        if (args.NewValue is false)
        {
            presenter.Resources[typeof(TextBlock)] = textStyle;
            return;
        }

        var style = _underlinedTextStyle;
        if (style is null)
        {
            style = new Style(typeof(TextBlock), textStyle);
            style.Setters.Add(new Setter(TextBlock.TextDecorationsProperty, TextDecorations.Underline));
            if (Application.Current is not null) _underlinedTextStyle = style;
        }
        presenter.Resources[typeof(TextBlock)] = style;
    }

    private static void OnTargetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var presenter = (OvlFadePresenter)d;
        // null을 대입하면 상속이 끊기므로 값을 지워 부모 전경을 따라가게 한다.
        OvlFade.Change(presenter, OvlFade.ForegroundRun, e, brush =>
        {
            if (brush is null) presenter.ClearValue(TextElement.ForegroundProperty);
            else TextElement.SetForeground(presenter, brush);
        });
    }
}

/// <summary>Border에 바탕 · 테두리색 전환을 더한다. FadeBackground / FadeBorderBrush(TemplateBinding)가 바뀌면 OvlFade 규칙으로 Background / BorderBrush를 각각 따로 바꾼다.</summary>
public sealed class OvlFadeBorder : Border
{
    public static readonly DependencyProperty FadeBackgroundProperty = DependencyProperty.Register(
        nameof(FadeBackground), typeof(Brush), typeof(OvlFadeBorder), new PropertyMetadata(null, (d, e) => { var border = (OvlFadeBorder)d; OvlFade.Change(border, OvlFade.BackgroundRun, e, brush => border.Background = brush); }));

    public static readonly DependencyProperty FadeBorderBrushProperty = DependencyProperty.Register(
        nameof(FadeBorderBrush), typeof(Brush), typeof(OvlFadeBorder), new PropertyMetadata(null, (d, e) => { var border = (OvlFadeBorder)d; OvlFade.Change(border, OvlFade.BorderRun, e, brush => border.BorderBrush = brush); }));

    public Brush? FadeBackground { get => (Brush?)GetValue(FadeBackgroundProperty); set => SetValue(FadeBackgroundProperty, value); }

    public Brush? FadeBorderBrush { get => (Brush?)GetValue(FadeBorderBrushProperty); set => SetValue(FadeBorderBrushProperty, value); }
}
