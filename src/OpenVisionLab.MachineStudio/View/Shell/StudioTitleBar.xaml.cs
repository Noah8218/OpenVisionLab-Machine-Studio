using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using OpenVisionLab.Localization;
using OpenVisionLab.MachineStudio.Theme;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Shell;

/// <summary>
/// 역할: 제목 줄(제품 이름 · 메뉴 · 레시피 이름 · 저장 칩 · 실행 단추 묶음 · 창 단추)을 담고, 폭이 좁으면 덜 중요한 항목부터 숨기며 창 단추가 밀리지 않게 왼쪽 띠를 제한한다.
/// 흐름: 제목 줄 크기 · 언어 변경 → (제목 줄 폭 ÷ 창 배율)을 고정 임계값과 비교해 의존 속성(IsGuideHiddenWidth 등)을 한 번에 정함, 오른쪽 띠 폭이 바뀌면 왼쪽 띠 MaxWidth를 다시 정함.
/// 상태: 숨김 플래그는 의존 속성으로만 보관하고 띠 내용은 재지 않으며, 언어 변경 구독은 Loaded에서 걸고 Unloaded에서 해제한다.
/// 연관 클래스:
/// - GlobalCommandBarView: 실행 단추 묶음이며 IsStateTextHidden 등 의존 속성으로 줄임 단계를 받는다.
/// - ShellScale: 두 띠의 창 크기별 배율(LayoutTransform)을 적용해 Measure 결과에 반영된다.
/// </summary>
public partial class StudioTitleBar : UserControl
{
    private FrameworkElement? _faultWorkspace;
    private FrameworkElement? _faultToolbar;

    public static readonly DependencyProperty IsNarrowWidthProperty = DependencyProperty.Register(nameof(IsNarrowWidth), typeof(bool), typeof(StudioTitleBar), new PropertyMetadata(false));

    /// <summary>제목 줄(창 폭으로 정해짐) 폭이 1400 이하이면 True. 실행 단추 묶음에서 속도 묶음을 실행 방식 팝업으로 옮기는 데 쓴다. 내용 폭을 재지 않으므로 되먹임이 없다.</summary>
    public bool IsNarrowWidth
    {
        get => (bool)GetValue(IsNarrowWidthProperty);
        private set => SetValue(IsNarrowWidthProperty, value);
    }

    public static readonly DependencyProperty IsVeryNarrowWidthProperty = DependencyProperty.Register(nameof(IsVeryNarrowWidth), typeof(bool), typeof(StudioTitleBar), new PropertyMetadata(false));

    /// <summary>제목 줄 폭이 1100 이하이면 True. 실행 상태 글을 숨기고 [안내] · [도움말 · 용어집]을 아이콘만 보인다(툴팁에 원래 글).</summary>
    public bool IsVeryNarrowWidth
    {
        get => (bool)GetValue(IsVeryNarrowWidthProperty);
        private set => SetValue(IsVeryNarrowWidthProperty, value);
    }

    public static readonly DependencyProperty IsNarrowEnglishWidthProperty = DependencyProperty.Register(nameof(IsNarrowEnglishWidth), typeof(bool), typeof(StudioTitleBar), new PropertyMetadata(false));

    // 시안은 한국어 화면만 있고 영어 문구가 길어 1280~1400 영어에서만 속도 묶음을 팝업으로, [결과 보기]를 아이콘만으로 줄인다.
    public bool IsNarrowEnglishWidth
    {
        get => (bool)GetValue(IsNarrowEnglishWidthProperty);
        private set => SetValue(IsNarrowEnglishWidthProperty, value);
    }

    public static readonly DependencyProperty IsSpeedInPopupWidthProperty = DependencyProperty.Register(nameof(IsSpeedInPopupWidth), typeof(bool), typeof(StudioTitleBar), new PropertyMetadata(false));

    /// <summary>속도 묶음을 실행 방식 팝업으로 옮길 폭이면 True(≤1100, 또는 ≤1400 영어).</summary>
    public bool IsSpeedInPopupWidth
    {
        get => (bool)GetValue(IsSpeedInPopupWidthProperty);
        private set => SetValue(IsSpeedInPopupWidthProperty, value);
    }

    public static readonly DependencyProperty IsCompactEquipmentActionWidthProperty = DependencyProperty.Register(
        nameof(IsCompactEquipmentActionWidth), typeof(bool), typeof(StudioTitleBar), new PropertyMetadata(false));

    public bool IsCompactEquipmentActionWidth
    {
        get => (bool)GetValue(IsCompactEquipmentActionWidthProperty);
        private set => SetValue(IsCompactEquipmentActionWidthProperty, value);
    }

    public static readonly DependencyProperty IsGuideHiddenWidthProperty = DependencyProperty.Register(nameof(IsGuideHiddenWidth), typeof(bool), typeof(StudioTitleBar), new PropertyMetadata(false));

    /// <summary>기준 폭이 GuideHiddenBelow보다 작으면 True. [안내]를 숨긴다.</summary>
    public bool IsGuideHiddenWidth
    {
        get => (bool)GetValue(IsGuideHiddenWidthProperty);
        private set => SetValue(IsGuideHiddenWidthProperty, value);
    }

    public static readonly DependencyProperty IsHelpHiddenWidthProperty = DependencyProperty.Register(nameof(IsHelpHiddenWidth), typeof(bool), typeof(StudioTitleBar), new PropertyMetadata(false));

    /// <summary>기준 폭이 HelpHiddenBelow보다 작으면 True. [도움말 · 용어집]을 숨긴다(메뉴에 같은 기능이 있다).</summary>
    public bool IsHelpHiddenWidth
    {
        get => (bool)GetValue(IsHelpHiddenWidthProperty);
        private set => SetValue(IsHelpHiddenWidthProperty, value);
    }

    public static readonly DependencyProperty IsStateTextHiddenWidthProperty = DependencyProperty.Register(nameof(IsStateTextHiddenWidth), typeof(bool), typeof(StudioTitleBar), new PropertyMetadata(false));

    /// <summary>폭 1100 이하이거나 기준 폭이 StateTextHiddenBelow보다 작으면 True. 실행 상태 글을 숨긴다.</summary>
    public bool IsStateTextHiddenWidth
    {
        get => (bool)GetValue(IsStateTextHiddenWidthProperty);
        private set => SetValue(IsStateTextHiddenWidthProperty, value);
    }

    // 창 단추(최소화 · 최대화 · 닫기 각 44).
    private const double WindowButtonsWidth = 132;

    // 숨김 임계값. 기준 폭 = 제목 줄 ActualWidth ÷ 배율, 기준 폭이 값보다 작으면 해당 항목을 줄인다.
    // 값 = 창 단추 132 + 여유 16 + (그 항목 직전까지 줄인 상태의 두 띠 자연 폭 합). 시뮬레이션 공간 · 저장 칩 보임 · 상태 글 "실행 중" 기준, 한국어 · 영어 중 큰 값. 폭 ≤1400(판정 칩이 점) 기준이다.
    // spec5 R5V3: 레시피 이름은 최소 96px(RecipeMinWidth)까지만 줄므로, 예전 값(이름 48 상태에서 잰 ②~⑥)에 +48(=96-48)을 더했다. 계산만 했고 실측은 하지 않았다.
    private const double RecipeMinWidth = 96;        // 이름 최소 폭 = 좁은 폭 이름 최대 폭(XAML 스타일 96과 같은 값)
    // ② 예전 Rev 글 숨김(1449)은 없앴다: 제목 줄에서 Rev 글을 뺐다(사용자 지시 2026-12-05). ③~⑥ 값은 Rev 글이 숨은 상태에서 잰 값이라 그대로 맞다.
    private const double GuideHiddenBelow = 1359;    // ③ [안내] 숨김. Rev 글 없는 두 띠 자연 폭 기준 1358.7 (시뮬레이션 공간에는 [안내]가 없어 ④와 같은 값)
    private const double HelpHiddenBelow = 1359;     // ④ [도움말 · 용어집] 숨김. ③ 적용 1359 - [안내] 0
    private const double SpeedInPopupBelow = 1260;   // ⑤ 배속 단추를 실행 방식 펼침 안으로. ④ 적용 1359 - [도움말] 99.5 = 1259.2
    private const double StateTextHiddenBelow = 1200; // ⑥ 실행 상태 글 숨김. 영어(배속은 이미 안)는 ④ 적용 시 예전 1151.4 + 48 = 1199.4(한국어는 1117.2 + 48)
    // 폭 1400 초과 1600 미만에서는 판정 칩 글(+150)만큼 더 넓다(이름은 위 기준처럼 96으로 줄여 놓고 비교하므로 더하지 않는다). 1600 이상은 시안 배율로 따로 맞추므로 숨기지 않는다(안전장치만).
    private const double WideNarrowExtra = 150;

    public StudioTitleBar()
    {
        InitializeComponent();
        Loaded += OnTitleBarLoaded;
        SizeChanged += OnTitleBarSizeChanged;
        TitleRightBand.SizeChanged += OnTitleRightBandSizeChanged;
        TitleLeftBand.SizeChanged += OnTitleRightBandSizeChanged;
        DataContextChanged += (_, _) => { if (IsLoaded) AttachRunMotion(); };
        RunProgressBar.SizeChanged += (_, _) => ApplyRunShim();
    }

    // ===== 실행 모션(시안 r81Pulse · r81Flash · r72shim) =====
    // MainViewModel.IsRunning 변화를 한 곳에서 받아 [실행] 단추 링(GlobalCommandBarView) · 막대 · 제목 줄 번쩍임을 재생한다. 실행 기록은 실행이 끝난 뒤에 생기므로 번쩍임은 새 기록이 들어오는 때 결과(Completed/Faulted)로 정한다.
    private MainViewModel? _runMain;
    private bool _runActive;
    private bool _awaitRunOutcome;
    private string? _runStartRecordId;

    private void AttachRunMotion()
    {
        DetachRunMotion();
        if (DataContext is not MainViewModel main) return;
        _runMain = main;
        main.PropertyChanged += OnRunMainPropertyChanged;
        main.RunHistory.PropertyChanged += OnRunHistoryPropertyChanged;
        _runActive = main.IsRunning; // 이미 실행 중에 붙으면 모션 없이 막대만 맞춘다.
        SetRunBarVisible(_runActive);
    }

    private void DetachRunMotion()
    {
        _runActive = false;
        if (_runMain is null) return;
        _runMain.PropertyChanged -= OnRunMainPropertyChanged;
        _runMain.RunHistory.PropertyChanged -= OnRunHistoryPropertyChanged;
        _runMain = null;
        _awaitRunOutcome = false;
    }

    private void OnRunMainPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.IsRunning) || _runMain is not { } main || main.IsRunning == _runActive) return;
        _runActive = main.IsRunning;
        SetRunBarVisible(_runActive);
        if (_runActive)
        {
            _awaitRunOutcome = false;
            _runStartRecordId = main.RunHistory.LatestSessionRunId;
            CommonCommandBar.PlayRunStartPulse();
        }
        else
        {
            _awaitRunOutcome = true;
            TryPlayRunFlash();
        }
    }

    private void OnRunHistoryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RunHistoryViewModel.SessionRunOutcomeText)) TryPlayRunFlash();
    }

    // 실행이 끝난 뒤 이번 실행의 새 기록이 있으면 한 번만 번쩍인다. 사용자 정지(Stopped)는 번쩍이지 않는다.
    private void TryPlayRunFlash()
    {
        if (!_awaitRunOutcome || _runMain?.RunHistory is not { } history || history.LatestSessionRunId is not { } id || id == _runStartRecordId) return;
        _awaitRunOutcome = false;
        var outcome = history.SessionRun?.Record.Outcome;
        if (outcome is "Completed" or "Faulted") PlayRunFlash(outcome == "Faulted");
    }

    // 시안 r81Flash: 제목 줄 바탕의 완료·알람 색이 0.9초의 30%에서 가장 강하고 양 끝에서 투명하다.
    private AnimationClock? PlayRunFlash(bool faulted)
    {
        RunOutcomeFlash.BeginAnimation(OpacityProperty, null);
        if (OvlMotion.IsReduced) return null;
        RunOutcomeFlash.SetResourceReference(Border.BackgroundProperty, faulted ? "Ovl.bad-tint" : "Ovl.ok-tint");
        var (duration, spline) = OvlMotion.Timing(RunOutcomeFlash, "Ovl.Motion.r81Flash.Duration", "Ovl.Ease.ease-out", 900, new KeySpline(0, 0, 0.58, 1));
        var animation = new DoubleAnimationUsingKeyFrames { Duration = duration, FillBehavior = FillBehavior.Stop };
        animation.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(0)));
        animation.KeyFrames.Add(new SplineDoubleKeyFrame(1, KeyTime.FromPercent(0.3), spline));
        animation.KeyFrames.Add(new SplineDoubleKeyFrame(0, KeyTime.FromPercent(1), spline));
        var clock = (AnimationClock)animation.CreateClock(true);
        RunOutcomeFlash.ApplyAnimationClock(OpacityProperty, clock);
        return clock;
    }

    // 시안 #39: 막대는 Opacity .25s(dur-2) 전환으로 보이고 숨는다. 동작 줄이기는 전환 없이 보이면 .6, 숨으면 0.
    private void SetRunBarVisible(bool visible)
    {
        if (visible) ApplyRunShim();
        var to = visible ? (OvlMotion.IsReduced ? 0.6 : 1) : 0;
        if (OvlMotion.IsReduced)
        {
            RunProgressBar.BeginAnimation(OpacityProperty, null);
            RunProgressBar.Opacity = to;
            return;
        }
        var fade = OvlMotion.CreateStateAnimation(RunProgressBar, to);
        // 숨김 전환이 끝나면 무한 반복 빛줄기를 멈춘다(보이지 않는 동안 렌더링 비용을 없앤다). 그 사이 다시 시작됐으면 건드리지 않는다.
        fade.Completed += (_, _) => { if (!_runActive) ApplyRunShim(); };
        RunProgressBar.BeginAnimation(OpacityProperty, fade);
    }

    // 시안 r72shim: 빛줄기(막대 폭의 30%)가 1.2s ease-in-out 무한으로 막대 폭의 -30% → 100% 구간을 지나간다. 동작 줄이기는 정지 · 폭 100%.
    private void ApplyRunShim()
    {
        RunProgressShimShift.BeginAnimation(TranslateTransform.XProperty, null);
        var width = RunProgressBar.ActualWidth;
        var reduced = OvlMotion.IsReduced;
        var from = TryFindResource("Ovl.Motion.r72shim.FromFraction") is double f ? f : -0.3;
        var to = TryFindResource("Ovl.Motion.r72shim.ToFraction") is double t ? t : 1;
        RunProgressShim.Width = reduced ? width : width * Math.Abs(from);
        RunProgressShimShift.X = 0;
        if (reduced || !_runActive || width <= 0) return;
        var duration = TryFindResource("Ovl.Motion.r72shim.Duration") is Duration found ? found : new Duration(TimeSpan.FromMilliseconds(1200));
        var spline = TryFindResource("Ovl.Ease.ease-in-out") as KeySpline ?? new KeySpline(0.42, 0, 0.58, 1);
        var slide = new DoubleAnimationUsingKeyFrames { Duration = duration, RepeatBehavior = RepeatBehavior.Forever };
        slide.KeyFrames.Add(new LinearDoubleKeyFrame(from * width, KeyTime.FromPercent(0)));
        slide.KeyFrames.Add(new SplineDoubleKeyFrame(to * width, KeyTime.FromPercent(1), spline));
        RunProgressShimShift.BeginAnimation(TranslateTransform.XProperty, slide);
    }

    private void OnTitleBarLoaded(object sender, RoutedEventArgs e)
    {
        OpenVisionLanguageService.LanguageChanged -= OnTitleBarLanguageChanged;
        OpenVisionLanguageService.LanguageChanged += OnTitleBarLanguageChanged;
        OvlMotion.PreferenceChanged -= OnMotionPreferenceChanged; // 실행 중 동작 줄이기가 바뀌면 빛줄기를 다시 맞춘다(켜면 정지, 끄면 재시작).
        OvlMotion.PreferenceChanged += OnMotionPreferenceChanged;
        AttachRunMotion();
        UpdateWidthFlags();
    }

    // 이벤트는 설정 변경을 받은 스레드에서 올 수 있으므로 자기 스레드가 아니면 Dispatcher로 넘긴다.
    private void OnMotionPreferenceChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.CheckAccess()) ApplyMotionPreference();
        else _ = Dispatcher.InvokeAsync(ApplyMotionPreference);
    }

    private void ApplyMotionPreference()
    {
        if (!IsLoaded) return;
        if (_runActive) { SetRunBarVisible(true); return; }
        if (OvlMotion.IsReduced)
        {
            RunProgressBar.BeginAnimation(OpacityProperty, null);
            RunProgressBar.Opacity = 0;
        }
        ApplyRunShim();
    }

    private void OnTitleBarSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateWidthFlags();
        UpdateLeftBandMaxWidth();
    }

    private void OnTitleRightBandSizeChanged(object sender, SizeChangedEventArgs e) => UpdateLeftBandMaxWidth();

    // 언어 변경은 정적 이벤트라 다른 UI 스레드에서 만든 제목 줄에도 온다. 자기 스레드가 아니면 건너뛴다(앱은 UI 스레드 하나라 동작 같음).
    private void OnTitleBarLanguageChanged(object? sender, EventArgs e) { if (Dispatcher.CheckAccess()) UpdateWidthFlags(); }

    // 제목 줄 폭과 창 배율만으로 숨김 플래그를 한 번에 정한다. 띠 내용을 다시 재지 않으므로 되먹임이 없다.
    private void UpdateWidthFlags()
    {
        var width = ActualWidth;
        IsNarrowWidth = width <= 1400;
        var reference = width >= 1600 ? double.MaxValue : width / GetWindowScale() - (IsNarrowWidth ? 0 : WideNarrowExtra);
        IsVeryNarrowWidth = width <= 1100;
        IsNarrowEnglishWidth = IsNarrowWidth && OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.English;
        IsSpeedInPopupWidth = IsVeryNarrowWidth || IsNarrowEnglishWidth || reference < SpeedInPopupBelow;
        IsStateTextHiddenWidth = IsVeryNarrowWidth || reference < StateTextHiddenBelow;
        IsGuideHiddenWidth = reference < GuideHiddenBelow;
        IsHelpHiddenWidth = reference < HelpHiddenBelow;
        IsCompactEquipmentActionWidth = width >= 1280 && IsNarrowWidth && IsHelpHiddenWidth;
        // 폭 1600 이상에서는 레시피 이름 최대 폭 200. 그보다 좁으면 스타일 값(125/100/96)을 따르고, ①이면 최소 96으로 줄인다(매우 좁은 폭도 96).
        // 창 배율 때문에 1600 창의 제목 줄 폭이 1509처럼 1600보다 작게 나와도 이름이 96으로 잘리지 않게, 매우 좁은 폭(≤1100)만 스타일 값(96)에 두고 나머지는 200까지 허용한다.
        // 오른쪽 띠와 겹치지 않는 것은 UpdateLeftBandMaxWidth가 정하는 RecipeTitleClip.MaxWidth(남는 폭, 최소 96)가 보장한다. RecipeCompactBelow는 더 쓰지 않는다.
        if (IsVeryNarrowWidth) RecipeTitleText.ClearValue(MaxWidthProperty);
        else RecipeTitleText.MaxWidth = 200;
    }

    private double GetWindowScale() => PresentationSource.FromVisual(this)?.RootVisual is FrameworkElement root ? ShellScale.GetScale(root.ActualWidth, root.ActualHeight) : 1;

    // 안전장치: 오른쪽 띠는 줄이지 않고, 왼쪽 띠가 (제목 줄 폭 - 창 단추 - 오른쪽 띠) 안에서 잘리게 한다. 오른쪽 → 왼쪽 한 방향이라 되먹임이 없다.
    private void UpdateLeftBandMaxWidth()
    {
        // 배율은 안쪽 띠(TitleLeftBand)에만 걸리므로, 배율이 없는 바깥 Border(TitleLeftClip)의 MaxWidth로 제한하고 거기서 자른다.
        var room = ActualWidth - WindowButtonsWidth - TitleRightBand.DesiredSize.Width - TitleLeftClip.Margin.Left - TitleLeftClip.Margin.Right;
        TitleLeftClip.MaxWidth = Math.Max(0, room);

        // 줄어드는 것은 레시피 이름뿐이다: 띠 안 좌표(배율 전)에서 "이름을 뺀 나머지 폭"은 이름 폭과 무관하므로 되먹임이 없다.
        // 자식 DesiredSize 합을 쓰는 이유: 띠 자신의 DesiredSize는 MaxWidth 제약으로 잘려 있을 수 있다.
        var scale = TitleLeftBand.LayoutTransform is ScaleTransform transform && transform.ScaleX > 0 ? transform.ScaleX : 1;
        var rest = TitleLeftBand.Children.OfType<UIElement>().Sum(child => child.DesiredSize.Width) - RecipeTitleClip.DesiredSize.Width;
        var nameMax = Math.Max(RecipeMinWidth, room / scale - rest);
        if (Math.Abs(RecipeTitleClip.MaxWidth - nameMax) >= 0.5 || double.IsInfinity(RecipeTitleClip.MaxWidth)) RecipeTitleClip.MaxWidth = nameMax;
    }

    // 서랍의 폭 · 높이는 모듈 화면이 정하므로 자리(ModuleSlot)가 아니라 안쪽 화면을 쓴다.
    private FrameworkElement? FaultPanel => (FaultSimulationPopup.Child as ModuleSlot)?.Content as FrameworkElement;

    private void OnFaultPopupOpened(object? sender, EventArgs e)
    {
        var window = Window.GetWindow(this);
        if (FaultPanel is { } panel && window is not null)
        {
            panel.SetBinding(ShellWindow.IsCompactLayoutProperty, new Binding { Path = new PropertyPath(ShellWindow.IsCompactLayoutProperty), Source = window, Mode = BindingMode.OneWay });
            _faultWorkspace = window.FindName("WorkspaceRowsGrid") as FrameworkElement;
            _faultToolbar = window.FindName("CommonWorkspaceToolbar") as FrameworkElement;
            if (_faultWorkspace is not null) _faultWorkspace.SizeChanged += OnFaultViewportSizeChanged;
            if (_faultToolbar is not null) _faultToolbar.SizeChanged += OnFaultViewportSizeChanged;
            UpdateFaultDrawerPlacement();
            panel.Focus();
        }
    }

    private void OnFaultViewportSizeChanged(object sender, SizeChangedEventArgs e) => UpdateFaultDrawerPlacement();

    private void UpdateFaultDrawerPlacement()
    {
        if (FaultPanel is not { } panel) return;
        if (_faultWorkspace is { IsVisible: true, ActualHeight: > 0 } && _faultToolbar is not null)
        {
            FaultSimulationPopup.SetCurrentValue(Popup.PlacementTargetProperty, _faultWorkspace);
            FaultSimulationPopup.Placement = PlacementMode.Right;
            // 오프셋은 PlacementTarget(작업영역)의 변환(ShellRoot 배율)이 이미 곱해져 적용되므로 배율 적용 전 단위 그대로 둔다(곱하면 X가 배율² 만큼 왼쪽으로 간다).
            FaultSimulationPopup.HorizontalOffset = -panel.Width;
            FaultSimulationPopup.VerticalOffset = _faultToolbar.ActualHeight;
            panel.Height = Math.Max(0, _faultWorkspace.ActualHeight - _faultToolbar.ActualHeight);
        }
        else
        {
            FaultSimulationPopup.SetCurrentValue(Popup.PlacementTargetProperty, TopSaveButton);
            FaultSimulationPopup.Placement = PlacementMode.Bottom;
            FaultSimulationPopup.HorizontalOffset = 0;
            FaultSimulationPopup.VerticalOffset = 10;
            panel.ClearValue(HeightProperty);
        }
    }

    private void OnFaultPopupClosed(object? sender, EventArgs e)
    {
        ReleaseFaultDrawerPlacement();
        // 칩은 이상 조건이 켜져 있을 때만 보이므로, 보일 때만 포커스를 돌려준다.
        if (FaultSimulationButton.IsVisible) FaultSimulationButton.Focus();
    }

    private void OnTitleBarUnloaded(object sender, RoutedEventArgs e)
    {
        OpenVisionLanguageService.LanguageChanged -= OnTitleBarLanguageChanged;
        OvlMotion.PreferenceChanged -= OnMotionPreferenceChanged;
        DetachRunMotion();
        RunOutcomeFlash.BeginAnimation(OpacityProperty, null);
        RunProgressShimShift.BeginAnimation(TranslateTransform.XProperty, null);
        FaultSimulationPopup.SetCurrentValue(Popup.IsOpenProperty, false);
        ReleaseFaultDrawerPlacement();
    }

    private void ReleaseFaultDrawerPlacement()
    {
        if (_faultWorkspace is not null) _faultWorkspace.SizeChanged -= OnFaultViewportSizeChanged;
        if (_faultToolbar is not null) _faultToolbar.SizeChanged -= OnFaultViewportSizeChanged;
        _faultWorkspace = null;
        _faultToolbar = null;
        if (FaultPanel is { } panel)
        {
            BindingOperations.ClearBinding(panel, ShellWindow.IsCompactLayoutProperty);
            panel.ClearValue(HeightProperty);
        }
    }
}
