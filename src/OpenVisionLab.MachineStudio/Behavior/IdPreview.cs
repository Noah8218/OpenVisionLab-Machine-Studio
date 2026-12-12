using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using OpenVisionLab.MachineStudio.View.Common;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.Behavior;

/// <summary>
/// 시안 v19(#r56Peek): ID 글자에 마우스를 350ms 올리면 요약과 "쓰는 곳"을 담은 미리보기가 뜨고,
/// 미리보기 위로 옮겨도 유지되며 마우스가 둘 다 벗어나면 180ms 뒤 닫힌다.
/// <c>IdPreview.Key</c>에는 <see cref="IdUsageService"/> 키(step: · device: · axis: · tag:)를 준다. TextBlock · Run · 일반 요소에 모두 쓸 수 있다.
/// 읽기 전용이며 값은 <see cref="IdPreviewHost.Current"/>가 현재 프로젝트에서 호버 시점에 만든다.
/// </summary>
public static class IdPreview
{
    private const int ShowDelayMs = 350, HideDelayMs = 180;

    public static readonly DependencyProperty KeyProperty = DependencyProperty.RegisterAttached(
        "Key", typeof(string), typeof(IdPreview), new PropertyMetadata(null, OnKeyChanged));

    public static string? GetKey(DependencyObject d) => (string?)d.GetValue(KeyProperty);
    public static void SetKey(DependencyObject d, string? value) => d.SetValue(KeyProperty, value);

    // 본문 속 장치 꼬리표(SEN-01 등)만 호버 대상으로 바꾼다. 시안 .cause b: 현재 프로젝트에서 풀리는 꼬리표만 표시하고 나머지 글은 그대로 둔다.
    public static readonly DependencyProperty RichTextProperty = DependencyProperty.RegisterAttached(
        "RichText", typeof(string), typeof(IdPreview), new PropertyMetadata(null, OnRichTextChanged));

    public static string? GetRichText(DependencyObject d) => (string?)d.GetValue(RichTextProperty);
    public static void SetRichText(DependencyObject d, string? value) => d.SetValue(RichTextProperty, value);

    // 문장 속 꼬리표는 한국어 조사가 바로 붙는다("SEN-01이(가)"). .NET의 \b는 한글도 단어 문자로 봐서 경계가 생기지 않으므로 영문 · 숫자만 앞뒤에서 막는다.
    private static readonly System.Text.RegularExpressions.Regex TagPattern = new(@"(?<![A-Za-z0-9-])[A-Z]{2,4}-\d{2,3}(?![A-Za-z0-9])", System.Text.RegularExpressions.RegexOptions.Compiled);

    private static void OnRichTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock block) return;
        block.Inlines.Clear();
        var text = e.NewValue as string ?? "";
        var position = 0;
        foreach (System.Text.RegularExpressions.Match match in TagPattern.Matches(text))
        {
            var key = IdUsageService.TagKey(match.Value);
            if (IdPreviewHost.Current?.Resolve(key) is null) continue;
            if (match.Index > position) block.Inlines.Add(new System.Windows.Documents.Run(text[position..match.Index]));
            var run = new System.Windows.Documents.Run(match.Value) { Cursor = Cursors.Help };
            var underline = new TextDecoration { Location = TextDecorationLocation.Underline, PenOffset = 1.5 };
            underline.Pen = new Pen(Application.Current?.TryFindResource("Ovl.muted") as Brush ?? Brushes.Gray, 1) { DashStyle = DashStyles.Dot };
            run.TextDecorations = new TextDecorationCollection { underline };
            SetKey(run, key);
            block.Inlines.Add(run);
            position = match.Index + match.Length;
        }
        if (position < text.Length) block.Inlines.Add(new System.Windows.Documents.Run(text[position..]));
    }

    // 창 하나에 미리보기 하나만 둔다. 다른 ID로 옮기면 같은 Popup을 재사용한다.
    private static Popup? _popup;
    private static DependencyObject? _owner;
    private static readonly DispatcherTimer ShowTimer = new() { Interval = TimeSpan.FromMilliseconds(ShowDelayMs) };
    private static readonly DispatcherTimer HideTimer = new() { Interval = TimeSpan.FromMilliseconds(HideDelayMs) };
    private static bool _timersWired;

    private static void OnKeyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is UIElement element)
        {
            element.MouseEnter -= OnEnter;
            element.MouseLeave -= OnLeave;
            if (e.NewValue is string { Length: > 0 }) { element.MouseEnter += OnEnter; element.MouseLeave += OnLeave; }
        }
        else if (d is ContentElement content)
        {
            content.MouseEnter -= OnEnter;
            content.MouseLeave -= OnLeave;
            if (e.NewValue is string { Length: > 0 }) { content.MouseEnter += OnEnter; content.MouseLeave += OnLeave; }
        }
    }

    private static void EnsureTimers()
    {
        if (_timersWired) return;
        _timersWired = true;
        ShowTimer.Tick += (_, _) => { ShowTimer.Stop(); if (_owner is not null) Show(_owner); };
        HideTimer.Tick += (_, _) => { HideTimer.Stop(); Hide(); };
    }

    private static void OnEnter(object sender, MouseEventArgs e)
    {
        EnsureTimers();
        HideTimer.Stop();
        ShowTimer.Stop();
        if (_popup is { IsOpen: true } && ReferenceEquals(_owner, sender)) return;
        _owner = (DependencyObject)sender;
        ShowTimer.Start();
    }

    private static void OnLeave(object sender, MouseEventArgs e)
    {
        EnsureTimers();
        ShowTimer.Stop();
        HideTimer.Stop();
        HideTimer.Start();
    }

    private static void Hide()
    {
        ShowTimer.Stop();
        if (_popup is not null) _popup.IsOpen = false;
    }

    // Run 같은 ContentElement는 Popup의 배치 대상이 될 수 없어 가장 가까운 시각 요소(TextBlock)를 쓴다.
    private static UIElement? PlacementTargetOf(DependencyObject owner)
    {
        DependencyObject? current = owner;
        while (current is not null)
        {
            if (current is UIElement element) return element;
            current = current is ContentElement content ? (ContentOperations.GetParent(content) ?? LogicalTreeHelper.GetParent(content)) : VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private static void Show(DependencyObject owner)
    {
        var key = GetKey(owner);
        if (string.IsNullOrEmpty(key) || IdPreviewHost.Current?.Resolve(key) is not { } model) return;
        if (PlacementTargetOf(owner) is not { } target) return;

        if (_popup is null)
        {
            _popup = new Popup { AllowsTransparency = true, StaysOpen = true, Placement = PlacementMode.Absolute, PopupAnimation = PopupAnimation.None };
            var view = new IdPreviewPopupView();
            // 항목을 누르면 명령이 실행되고 미리보기는 닫힌다.
            view.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, new RoutedEventHandler((_, _) => Hide()));
            view.MouseEnter += (_, _) => HideTimer.Stop();
            view.MouseLeave += (_, _) => { HideTimer.Stop(); HideTimer.Start(); };
            _popup.Child = view;
        }
        _popup.IsOpen = false;
        var content = (FrameworkElement)_popup.Child;
        content.DataContext = model;
        content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        PlaceNextTo(target, content.DesiredSize);
        _popup.IsOpen = true;
        // 목록 항목은 Popup이 열려 레이아웃을 한 번 돈 뒤에야 만들어지므로, 실제 크기가 나온 다음 위치를 다시 맞춘다.
        content.UpdateLayout();
        PlaceNextTo(target, content.DesiredSize);
    }

    // 시안과 같은 배치: 대상 왼쪽에 붙이고 왼쪽 공간이 모자라면 오른쪽, 세로는 작업 영역 안으로 맞춘다.
    // 시안은 뷰포트 안으로 맞추므로 앱 창 영역 안에 둔다. WPF Popup의 자동 배치 대신 DIP 화면 좌표로 직접 계산한다.
    private static void PlaceNextTo(UIElement target, Size size)
    {
        var source = PresentationSource.FromVisual(target);
        var toDip = source?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var topLeft = toDip.Transform(target.PointToScreen(new Point(0, 0)));
        var width = (target as FrameworkElement)?.ActualWidth ?? 0;
        var window = Window.GetWindow(target);
        var area = window is null ? SystemParameters.WorkArea
            : new Rect(toDip.Transform(window.PointToScreen(new Point(0, 0))), new Size(window.ActualWidth, window.ActualHeight));
        var x = topLeft.X - size.Width + 2;
        if (x < area.Left + 8) x = Math.Min(area.Right - size.Width - 8, topLeft.X + width - 2);
        var y = Math.Min(area.Bottom - size.Height - 8, Math.Max(area.Top + 8, topLeft.Y - 10));
        _popup!.HorizontalOffset = x;
        _popup.VerticalOffset = y;
    }
}
