using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.MachineStudio.Theme;
using OpenVisionLab.MachineStudio.View.Diagnostics;
using OpenVisionLab.MachineStudio.View.Shell;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Simulation;

/// <summary>
/// 역할: 시뮬레이션 장면 위에 겹치는 카드 틀과 실행 요약 카드를 그리고, 선택 장치 카드의 [위치 찾기] · [따라보기] 요청을 장면 쪽에 알린다.
/// 흐름: 호스트가 장면 전체를 채우고 카드는 안쪽 가장자리(실행 요약 왼쪽 위, 진행 왼쪽 아래)에 앵커를 잡으며, 값은 MainViewModel 투영 속성에 바인딩한다. [위치 찾기]는 LocateRequested를 올리고 [따라보기]는 IsSelectionFollowing에 쓴다.
/// 상태: 카드 접기는 앱 UI 설정에 기억한다. IsSelectionFollowing은 SceneDocumentView가 두 장면 뷰포트와 양방향으로 묶는다.
/// 연관 클래스: SceneDocumentView(호스트, 이벤트 수신 · 속성 연결), MachineSceneViewport · MachineScene3DViewport(시점 이동), MainViewModel(데이터 원천), ShellScale(창 배율 추종).
/// </summary>
public partial class SimulationOverlayCardsView : UserControl
{
    public static readonly DependencyProperty IsSelectionFollowingProperty = DependencyProperty.Register(nameof(IsSelectionFollowing), typeof(bool), typeof(SimulationOverlayCardsView),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    /// <summary>
    /// 장면 오른쪽 위에 떠 있는 도구 열(SceneDocumentView.SimulationViewerTools)의 높이. 두 요소는 같은 위 여백(12)에서 시작하므로
    /// 목록 카드는 이 높이 + <see cref="ToolColumnGap"/> 아래에서만 그린다. 0이면 위쪽 여백을 두지 않는다.
    /// </summary>
    public static readonly DependencyProperty TopRightReserveProperty = DependencyProperty.Register(nameof(TopRightReserve), typeof(double), typeof(SimulationOverlayCardsView),
        new FrameworkPropertyMetadata(0d, (owner, _) => ((SimulationOverlayCardsView)owner).FitDeviceListCard()));

    public SimulationOverlayCardsView()
    {
        InitializeComponent();
        RecentCapture.PrepareResultView = PrepareRecentCaptureResultView;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataContextChanged += (_, _) => { if (IsLoaded) AttachCards(DataContext as MainViewModel); };
        IsVisibleChanged += (_, _) => { if (!IsVisible) ResetScenePointerOpacity(); };
    }

    public SimulationRecentCaptureViewModel RecentCapture { get; } = new();
    public SimulationReceivingQueueViewModel ReceiveQueue { get; } = new();
    public SimulationOverlayCardFoldsViewModel CardFolds { get; } = new();

    public static readonly DependencyProperty ConditionsPaneVisibleProperty = DependencyProperty.Register(
        nameof(ConditionsPaneVisible), typeof(bool), typeof(SimulationOverlayCardsView));
    public static readonly DependencyProperty StepPaneVisibleProperty = DependencyProperty.Register(
        nameof(StepPaneVisible), typeof(bool), typeof(SimulationOverlayCardsView));

    public bool ConditionsPaneVisible => (bool)GetValue(ConditionsPaneVisibleProperty);
    public bool StepPaneVisible => (bool)GetValue(StepPaneVisibleProperty);

    private Window? _ownerWindow;
    private MainViewModel? _main;
    private IReadOnlyList<MainViewModel.SimulationProgressChip> _progressChips = [];
    private string? _progressUnit;
    private MachineProjectDocument? _progressProject;
    private long? _progressGeneration;
    private int _progressAnchor = -1;
    private bool _hasActiveRun;
    private bool _manualProgressScroll;
    private bool _scenePointerHeld;
    private DispatcherOperation? _pendingProgressScroll;

    // 진행 카드 폭. 대기 · 실행 · 일시정지에서 같은 폭이다(시각 QA S-11, 2026-12-05: 대기 줄 글 폭에 맞춰 300 ↔ 최대 556으로 바뀌어
    // 상태마다 카드 폭과 [단계 목록] 자리가 움직였다). 시각 QA N-06(2026-12-05): 440으로 고정하자 창을 연 상태 · 실행 중에 카드가 컨베이어 왼쪽 끝과
    // LargeInspection120 앞줄 유닛을 덮었다. 대기 상태의 예전 폭(316)에 머리 한 줄([단계 목록] 포함)이 들어가는 여유를 더한 352로 줄였다.
    // 제목과 대기 줄은 남는 폭에서 줄임표로 자르고 전체 글은 도움말로 보인다.
    private const double ProgressCardWidth = 352;
    // 목록 카드 최대 높이(XAML MaxHeight와 같은 값)와 장면 도구 열 아래 간격.
    private const double DeviceListCardMaxHeight = 334;
    private const double ToolColumnGap = 8;
    // 목록 줄 높이(OverlayCard.RowItem MinHeight 26 + 아래 여백 1). 줄이 아직 그려지지 않았을 때만 쓴다.
    private const double DeviceRowPitch = 27;
    // 장면 범례(보기 → 범례)와 아래 두 카드(진행 · 목록) 사이 가로 간격. 카드가 장면 가장자리에서 떨어진 거리(12)와 같다.
    private const double LegendGap = 12;
    // 두 카드 사이 빈칸이 이보다 좁으면(장면 폭 약 900 px 미만) 범례를 장면 폭 가운데에 둔다. 이때는 범례가 카드와 겹칠 수 있다.
    private const double LegendMinWidth = 200;
    private FrameworkElement? _sceneLegend;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _ownerWindow = Window.GetWindow(this);
        if (_ownerWindow is not null) _ownerWindow.SizeChanged += OnOwnerSizeChanged;
        AttachSceneLegend();
        if (_ownerWindow is { ActualWidth: > 0 } window) CardFolds.Initialize(IsCompactWindow(window));
        UpdateRecentCaptureWidth();
        AttachCards(DataContext as MainViewModel);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ResetScenePointerOpacity();
        if (_ownerWindow is not null) _ownerWindow.SizeChanged -= OnOwnerSizeChanged;
        _ownerWindow = null;
        AttachSceneLegend(detach: true);
        AttachCards(null);
    }

    // 시뮬레이션 범례(보기 → 범례, SceneDocumentView.SceneSimulationLegend)는 장면 아래 가장자리, 왼쪽 진행 카드와 오른쪽 목록 카드 사이 빈칸의 가운데에 뜬다.
    // 2026-12-05 이전에는 범례가 오른쪽 아래(목록 카드 자리)에 있어 범례를 켜고 끌 때마다 오른쪽 카드 열이 범례를 피해 약 225 px 위아래로 튀었다.
    // 지금은 카드가 움직이지 않는다. 범례의 좌우 여백을 두 카드 안쪽 끝 + LegendGap으로 맞춰, 범례는 빈칸 안에서만 그려지고 빈칸이 좁으면 줄을 바꿔 위로 자란다.
    // 카드가 숨으면(장치나 스텝이 없을 때) 그쪽 끝은 장면 가장자리다. 축척 막대는 진행 카드 위에 놓이므로(SceneGuideMetrics.ScaleBarPosition) 이 빈칸과 겹치지 않는다.
    // 범례는 장면 문서의 이름(SceneSimulationLegend)으로 찾는다. 이 이름이 없으면(다른 호스트) 아무것도 하지 않는다.
    private void AttachSceneLegend(bool detach = false)
    {
        if (_sceneLegend is not null)
        {
            _sceneLegend.IsVisibleChanged -= OnSceneLegendInputChanged;
            SimulationProgressCard.SizeChanged -= OnSceneLegendCardSizeChanged;
            SimulationProgressCard.IsVisibleChanged -= OnSceneLegendInputChanged;
            SimulationDeviceListCard.IsVisibleChanged -= OnSceneLegendInputChanged;
            _sceneLegend = null;
        }
        if (!detach && (Parent as FrameworkElement)?.FindName("SceneSimulationLegend") is FrameworkElement legend)
        {
            _sceneLegend = legend;
            legend.IsVisibleChanged += OnSceneLegendInputChanged;
            // 목록 카드 크기와 이 뷰 크기 변화는 OnProgressAreaSizeChanged가 받는다.
            SimulationProgressCard.SizeChanged += OnSceneLegendCardSizeChanged;
            SimulationProgressCard.IsVisibleChanged += OnSceneLegendInputChanged;
            SimulationDeviceListCard.IsVisibleChanged += OnSceneLegendInputChanged;
        }
        FitSceneLegend();
    }

    private void OnSceneLegendCardSizeChanged(object sender, SizeChangedEventArgs e) => FitSceneLegend();

    // 보임이 바뀐 직후에는 아직 배치 전이라 위치를 잴 수 없다. 배치가 끝난 뒤(Loaded 우선순위) 다시 잰다.
    private void OnSceneLegendInputChanged(object sender, DependencyPropertyChangedEventArgs e) =>
        Dispatcher.InvokeAsync(FitSceneLegend, DispatcherPriority.Loaded);

    private void FitSceneLegend()
    {
        if (_sceneLegend is not { Parent: FrameworkElement host } legend || !IsVisible || ActualWidth <= 0 || host.ActualWidth <= 0) return;
        double left = 0, right = ActualWidth;
        if (SimulationProgressCard is { IsVisible: true, ActualWidth: > 0 } progress)
            left = progress.TranslatePoint(new Point(progress.ActualWidth, 0), this).X + LegendGap;
        if (SimulationDeviceListCard is { IsVisible: true, ActualWidth: > 0 } list)
            right = list.TranslatePoint(new Point(0, 0), this).X - LegendGap;
        if (right - left < LegendMinWidth) (left, right) = (0, ActualWidth);
        double origin = TranslatePoint(new Point(0, 0), host).X;
        var margin = new Thickness(Math.Max(0, Math.Ceiling(origin + left)), 0, Math.Max(0, Math.Ceiling(host.ActualWidth - origin - right)), legend.Margin.Bottom);
        if (!legend.Margin.Equals(margin)) legend.Margin = margin;
    }

    // R94: while the scene pointer is down, the overlay cards fade to 55% opacity.
    internal void SetScenePointerHeld(bool held)
    {
        if (_scenePointerHeld == held) return;
        _scenePointerHeld = held;
        var target = held ? 0.55 : 1;
        var current = Opacity;
        BeginAnimation(OpacityProperty, null);
        Opacity = target;
        if (OvlMotion.IsReduced) return;

        var fade = OvlMotion.CreateStateAnimation(this, target);
        fade.FillBehavior = FillBehavior.Stop;
        fade.KeyFrames.Insert(0, new LinearDoubleKeyFrame(current, KeyTime.FromPercent(0)));
        BeginAnimation(OpacityProperty, fade);
    }

    private void ResetScenePointerOpacity()
    {
        _scenePointerHeld = false;
        BeginAnimation(OpacityProperty, null);
        SetCurrentValue(OpacityProperty, 1d);
    }

    private void AttachCards(MainViewModel? main)
    {
        RecentCapture.Attach(main);
        ReceiveQueue.Attach(main);
        if (_main is not null) _main.PropertyChanged -= OnMainPropertyChanged;
        _main = main;
        _progressProject = null;
        _pendingProgressScroll?.Abort();
        SimulationProgressCard.Width = ProgressCardWidth;
        if (main is null) return;

        main.PropertyChanged += OnMainPropertyChanged;
        UpdateProgress(main);
        UpdateSelectedSignals(main);
    }

    private void OnMainPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not MainViewModel main) return;

        if (e.PropertyName == nameof(MainViewModel.SimulationProgressChips))
            UpdateProgress(main);
        else if (e.PropertyName == nameof(MainViewModel.SelectedDeviceSignalLabel))
            UpdateSelectedSignals(main);
    }

    // 사용자 결정 2026-12-05(D1 b)의 대기 줄은 한 줄이다. 카드 폭은 고정(ProgressCardWidth)이라 줄이 넘치면 XAML의 TextTrimming이 줄임표로 자르고
    // 전체 글은 도움말로 보인다(시각 QA S-11 이전에는 대기 줄 글 폭에 맞춰 카드 폭을 바꿨다).

    // 진행 카드 머리 한 줄: 상태 글(대기 · 26스텝, 6 / 26 …)은 다 보이고, 제목은 남는 폭까지만 쓰고 줄임표로 자른다.
    // 가로 StackPanel은 자식에게 무한 폭을 주므로 제목 최대 폭을 여기서 정한다. 기준은 머리 Grid의 첫 칸(*) 폭이다(StackPanel 자신의 폭은 넘친 내용 폭일 수 있다).
    // 머리 칸 폭이나 상태 글 폭이 바뀔 때마다 다시 잰다.
    private void OnProgressHeadingSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var title = SimulationProgressTitleText;
        var status = SimulationProgressStatusText;
        if (title is null || status is null || SimulationProgressHead is null) return;
        double cell = SimulationProgressHead.ColumnDefinitions[0].ActualWidth;
        double width = cell - status.ActualWidth - status.Margin.Left - status.Margin.Right - title.Margin.Left - title.Margin.Right;
        double maxWidth = Math.Max(0, Math.Floor(width));
        if (!title.MaxWidth.Equals(maxWidth)) title.MaxWidth = maxWidth;
    }

    private void UpdateSelectedSignals(MainViewModel main)
    {
        var signals = SimulationSelectedDeviceSignals.Read(main);
        if (ReferenceEquals(SimulationSelectedSignalRow.Tag, signals.FirstOrDefault())
            && SimulationSelectedOtherSignals.Items.Cast<DigitalIoSignalItemViewModel>().SequenceEqual(signals.Skip(1))) return;

        SimulationSelectedSignalRow.Tag = signals.FirstOrDefault();
        SimulationSelectedOtherSignals.ItemsSource = signals.Skip(1).ToArray();
    }

    private void UpdateProgress(MainViewModel main)
    {
        var (chips, anchor) = main.GetSimulationProgressTrack();
        var unit = main.Layout.ActiveUnitId;
        long? generation = main.SceneSnapshotSource.Latest?.RuntimeGeneration;
        bool hasActiveRun = main.HasActiveSimulationRun;
        bool reset = !ReferenceEquals(_progressProject, main.CurrentProject)
            || _progressUnit != unit || (!_hasActiveRun && hasActiveRun)
            || (_progressGeneration is { } previous && generation is { } current && previous != current);
        _progressProject = main.CurrentProject;
        _progressUnit = unit;
        _progressGeneration = generation;
        _hasActiveRun = hasActiveRun;

        if (reset)
        {
            _manualProgressScroll = false;
            SimulationProgressScroll.ScrollToVerticalOffset(0);
        }

        if (!ReferenceEquals(_progressChips, chips))
        {
            _progressChips = chips;
            SimulationProgressChips.ItemsSource = chips;
        }

        if (reset || _progressAnchor != anchor)
        {
            _progressAnchor = anchor;
            QueueProgressFollow();
        }
    }

    private void QueueProgressFollow()
    {
        if (_manualProgressScroll || _progressAnchor < 0 || !SimulationProgressScroll.IsVisible) return;

        _pendingProgressScroll?.Abort();
        _pendingProgressScroll = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (_manualProgressScroll || !SimulationProgressScroll.IsVisible) return;
            int firstVisible = Math.Max(0, _progressAnchor - 2);
            if (SimulationProgressChips.ItemContainerGenerator.ContainerFromIndex(firstVisible) is FrameworkElement chip)
                SimulationProgressScroll.ScrollToVerticalOffset(chip.TranslatePoint(new Point(), SimulationProgressChips).Y);
        });
    }

    private void OnProgressMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var scroll = SimulationProgressScroll;
        if (scroll.ScrollableHeight > 0)
        {
            _manualProgressScroll = true;
            double distance = 20.0 * e.Delta / Mouse.MouseWheelDeltaForOneLine; // 시안 v26 R14: 세로 목록, 휠 한 칸 = 한 줄(20 px)
            scroll.ScrollToVerticalOffset(Math.Clamp(scroll.VerticalOffset - distance, 0, scroll.ScrollableHeight));
        }

        e.Handled = true;
    }

    private void OnProgressKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)
            _manualProgressScroll = true;
    }

    private void OnProgressScrollBarDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { TemplatedParent: ScrollBar or Thumb or RepeatButton })
            _manualProgressScroll = true;
    }

    // 목록 끝 "…" 줄: 넘치지 않으면 접고, 아래에 더 있으면 보이고, 끝까지 내렸으면 자리만 남긴다(휠로 내리는 동안 카드 높이 유지).
    private void OnProgressScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        var scroll = SimulationProgressScroll;
        var visibility = scroll.ScrollableHeight <= 1 ? Visibility.Collapsed
            : scroll.ScrollableHeight - scroll.VerticalOffset > 1 ? Visibility.Visible : Visibility.Hidden;
        if (SimulationProgressMoreText.Visibility != visibility) SimulationProgressMoreText.Visibility = visibility;
    }

    private void OnProgressVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => QueueProgressFollow();

    private void OnProgressAreaSizeChanged(object sender, SizeChangedEventArgs e) => FitProgressCard();

    private void OnDeviceListVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => FitProgressCard();

    private void FitProgressCard()
    {
        if (SimulationDeviceListCard is null || SimulationProgressCard is null) return;
        double available = Math.Max(0, ActualWidth - (SimulationDeviceListCard.IsVisible ? SimulationDeviceListCard.ActualWidth + 8 : 0));
        // 폭 자체(ProgressCardWidth)는 Width가 정하고, 여기서는 오른쪽 목록 카드와 겹치지 않는 상한만 둔다.
        SimulationProgressCard.MaxWidth = available;
        QueueProgressFollow();
        FitSceneLegend();
    }

    private void OnRightCardsSizeChanged(object sender, SizeChangedEventArgs e) => FitDeviceListCard();

    // 시각 QA S-01 · S-07(2026-12-05).
    // S-01: 아래 단계 창을 열어 장면이 낮아지면 목록 카드(최대 334)가 위로 자라 장면 오른쪽 위 도구 열(따라가기 칸 포함)과 겹쳤다.
    //       카드 위쪽 여백을 도구 열 높이 + 8로 두어 카드는 도구 열 아래에서만 자라고, 남는 높이가 모자라면 목록이 스크롤된다.
    // S-07: 카드 높이가 줄 높이의 배수가 아니어서 맨 아래에 다음 줄 윗테두리 몇 px만 잘려 보였다.
    //       장치 목록의 최대 높이를 남는 높이에 들어가는 온전한 줄 수 × 줄 간격으로 맞춘다(넘친 줄은 스크롤로 본다).
    private void FitDeviceListCard()
    {
        if (SimulationDeviceListCard is null || SimulationRightCards is null || SimulationListHeader is null || SimulationDeviceList is null) return;
        double row0 = SimulationRightCards.RowDefinitions[0].ActualHeight;
        double top = TopRightReserve > 0 ? Math.Max(0, Math.Ceiling(TopRightReserve + ToolColumnGap - row0)) : 0;
        if (!SimulationDeviceListCard.Margin.Top.Equals(top)) SimulationDeviceListCard.Margin = new Thickness(0, top, 0, 0);

        double slot = Math.Min(DeviceListCardMaxHeight, SimulationRightCards.RowDefinitions[1].ActualHeight - top);
        if (slot <= 0) return;
        Thickness border = SimulationDeviceListCard.BorderThickness, padding = SimulationDeviceListCard.Padding, header = SimulationListHeader.Margin;
        double space = slot - border.Top - border.Bottom - padding.Top - padding.Bottom - SimulationListHeader.ActualHeight - header.Top - header.Bottom;
        double pitch = DeviceRowPitch, gap = DeviceRowPitch - 26;
        if (SimulationDeviceList.ItemContainerGenerator.ContainerFromIndex(0) is FrameworkElement { ActualHeight: > 0 } row)
        {
            gap = row.Margin.Top + row.Margin.Bottom;
            pitch = row.ActualHeight + gap;
        }
        // 마지막 줄의 아래 테두리에서 끝낸다(줄 사이 간격만큼 빼서, 창 배율에서 반올림된 다음 줄 윗테두리 1 px도 걸리지 않게 한다).
        double fit = space + gap >= pitch ? Math.Floor((space + gap + 0.5) / pitch) * pitch - gap : double.PositiveInfinity;
        if (!SimulationDeviceList.MaxHeight.Equals(fit)) SimulationDeviceList.MaxHeight = fit;
    }

    public double TopRightReserve
    {
        get => (double)GetValue(TopRightReserveProperty);
        set => SetValue(TopRightReserveProperty, value);
    }

    // 시안의 좁은 화면 기준(innerWidth < 1500)은 화면 픽셀이므로 DPI 배율을 곱한 물리 폭으로 비교한다.
    private static bool IsCompactWindow(Window window) => window.ActualWidth * VisualTreeHelper.GetDpi(window).DpiScaleX < 1500;

    private void OnOwnerSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateRecentCaptureWidth();
        if (sender is Window window) CardFolds.UpdateWindowWidth(IsCompactWindow(window));
    }

    // R5V2: 카드 폭 = 창 폭 15%, 176~288 px. 셸 루트가 ShellScale 배율을 LayoutTransform으로 걸므로 창 폭을 배율로 나눈 시안 px 기준으로 계산한다.
    private void UpdateRecentCaptureWidth()
    {
        double width = 288;
        if (_ownerWindow is { ActualWidth: > 0 } window)
            width = Math.Clamp(window.ActualWidth / ShellScale.GetScale(window.ActualWidth, window.ActualHeight) * 0.15, 176, 288);
        SimulationRecentCaptureCard.Width = width;
    }

    private void OnRecentCaptureSlotSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var margin = SimulationRecentCaptureCard.Margin;
        double available = e.NewSize.Height - margin.Top - margin.Bottom;
        // The title and verdict need their full height even with the evidence drawer open.
        SimulationRecentCaptureCard.MaxHeight = available >= 68 ? Math.Min(340, available) : 0;
        SimulationRecentCaptureBody.MaxHeight = available >= 164 ? double.PositiveInfinity : 0;
    }

    private Action? PrepareRecentCaptureResultView()
    {
        if (_ownerWindow?.FindName("SceneDocumentView") is not FrameworkElement scene
            || scene.FindName("ResultsWorkspaceTabs") is not TabControl results
            || results.Items.OfType<TabItem>().FirstOrDefault(tab => tab.Content is IRunResultsView) is not { Content: FrameworkElement history } runTab)
            return null;
        ((IRunResultsView)history).EnsureContent();
        if (history.FindName("RunEvidenceTabs") is not TabControl evidence
            || history.FindName("RunCaptureThumbnails") is not ListBox thumbnails) return null;

        DependencyObject? parent = thumbnails;
        while (parent is not null && parent is not TabItem) parent = LogicalTreeHelper.GetParent(parent);
        if (parent is not TabItem capturesTab || !evidence.Items.Contains(capturesTab)) return null;
        return () =>
        {
            results.SetCurrentValue(TabControl.SelectedItemProperty, runTab);
            evidence.SetCurrentValue(TabControl.SelectedItemProperty, capturesTab);
        };
    }

    /// <summary>선택 장치 [위치 찾기]를 눌렀을 때.</summary>
    public event EventHandler? LocateRequested;

    public bool IsSelectionFollowing
    {
        get => (bool)GetValue(IsSelectionFollowingProperty);
        set => SetValue(IsSelectionFollowingProperty, value);
    }

    private void OnLocateClick(object sender, RoutedEventArgs e) => LocateRequested?.Invoke(this, EventArgs.Empty);
}
