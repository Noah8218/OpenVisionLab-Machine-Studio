using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using OpenVisionLab.MachineStudio.Extensibility;
using OpenVisionLab.MachineStudio.Theme;
using OpenVisionLab.MachineStudio.View.Scene;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Mmi;

public partial class MmiOperatorLayoutView : UserControl
{
    internal event EventHandler? ResponsiveSettingsFloatRequested;
    internal event EventHandler? InspectionSettingsWidthChanged;
    private void OnResponsiveSettingsFloat(object sender, RoutedEventArgs e) => ResponsiveSettingsFloatRequested?.Invoke(this, EventArgs.Empty);
    internal void SetResponsiveSettingsContent(object? content)
    {
        MmiResponsiveSettingsContent.Content = content;
        SetValue(IsResponsiveSettingsInlinePropertyKey, content is not null);
        UpdateInlineInspectionSettingsHeight();
    }
    private static readonly DependencyPropertyKey IsResponsiveSettingsInlinePropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(IsResponsiveSettingsInline), typeof(bool), typeof(MmiOperatorLayoutView), new PropertyMetadata(false));
    public static readonly DependencyProperty IsResponsiveSettingsInlineProperty = IsResponsiveSettingsInlinePropertyKey.DependencyProperty;
    public bool IsResponsiveSettingsInline => (bool)GetValue(IsResponsiveSettingsInlineProperty);

    internal void UpdateInlineInspectionSettingsHeight()
    {
        bool expanded = DataContext is not MainViewModel { Navigation.IsInspectionSettingsSectionExpanded: false };
        MmiResponsiveSettingsRow.MinHeight = IsResponsiveSettingsInline && expanded ? 220 : 0;
        MmiResponsiveSettingsRow.Height = !IsResponsiveSettingsInline ? new GridLength(0)
            : expanded ? new GridLength(1.4, GridUnitType.Star) : GridLength.Auto;
    }

    internal double MeasureCollapsedInspectionSettings()
    {
        double width = MmiInspectionSetupPanel.ActualWidth;
        if (width <= 0) return 0;
        MmiInspectionSetupPanel.Measure(new Size(width, double.PositiveInfinity));
        return MmiInspectionSetupPanel.DesiredSize.Height;
    }
    private InspectionWorkspaceViewModel? _workspace;

    private void ShowMissingCameraSource(object sender, RoutedEventArgs e) =>
        _workspace?.ShowMissingCameraSourceCommand.Execute(null);

    private void ShowCameraSource() => (Window.GetWindow(this) as Shell.ShellWindow)?.ShowInspectionCameraSource();

    private IStudioInspectionLink? _connectionOwner;

    private IStudioImageSets? _imageSetsOwner;

    public MmiOperatorLayoutView()
    {
        PickInspectionSceneCameraCommand = new RelayCommand(PickInspectionSceneCamera, useCommandManagerRequery: false);
        InitializeComponent();
        MmiInspectionSetupPanel.SizeChanged += (_, e) =>
        {
            if (e.WidthChanged) InspectionSettingsWidthChanged?.Invoke(this, EventArgs.Empty);
        };
        PreviewKeyDown += OnImageSetsPreviewKeyDown;
        // 도킹이 설정 칸과 영상 칸을 이 화면 밖으로 옮기므로 두 자리에도 직접 건다.
        MmiGenerationInputHost.PreviewKeyDown += OnImageSetsPreviewKeyDown;
        MmiFrameComparison.PreviewKeyDown += OnImageSetsPreviewKeyDown;
        // 로드 전에 구독하면 Unloaded가 오기 전까지 해제 경로가 없으므로, 로드된 동안 DataContext가 바뀔 때만 다시 구독한다.
        DataContextChanged += (_, _) => { if (IsLoaded) AttachMain(); };
        Loaded += (_, _) => AttachMain();
        Unloaded += (_, _) => DetachMain();
    }

    public ICommand PickInspectionSceneCameraCommand { get; }

    private void PickInspectionSceneCamera(object? parameter)
    {
        if (parameter is MachineScene3DViewport.Scene3DPick pick) _workspace?.PickCameraCommand.Execute(pick.Item);
    }

    // Unloaded 뒤 다시 Loaded(탭 전환)될 수 있으므로 Loaded에서도 다시 구독한다.
    private void AttachMain()
    {
        DetachMain();
        if (DataContext is not MainViewModel main) return;
        _workspace = new InspectionWorkspaceViewModel(main, () =>
        {
            if (Window.GetWindow(this) is Shell.ShellWindow shell) main._authoringTools?.ShowLatencyDemo(shell.SceneDocumentView.LatencyDemoHost);
        });
        _workspace.GenerationInputRequested += ShowGenerationInput;
        _workspace.CameraSourceRequested += ShowCameraSource;
        if (!ReferenceEquals(_connectionOwner, main.InspectionLink))
        {
            _connectionOwner = main.InspectionLink;
            MmiLinkGroupBody.Content = _connectionOwner?.CreateConnectionView();
        }
        FillImageSetViews(main.Camera.ImageSets);
    }

    private void DetachMain()
    {
        if (_workspace is null) return;
        _workspace.GenerationInputRequested -= ShowGenerationInput;
        _workspace.CameraSourceRequested -= ShowCameraSource;
        _workspace.Dispose();
        _workspace = null;
    }

    private void ShowGenerationInput() =>
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => MmiGenerationInputHost.BringIntoView()));

    /// <summary>
    /// 시안 v26 V10 영상 머리 [⋯]: 드문 동작을 메뉴 하나로 연다. 항목은 숨겨 둔 원래 단추의 상태 · 명령을 그대로 쓴다
    /// (촬영 정보 = MmiCaptureInfoToggle, 장면 겹쳐 보기 = OpenGhostPreviewCommand, 이미지 세트 가져오기 = OpenImportDialogCommand, 촬영 작업 = MmiCaptureWorkBandToggle).
    /// </summary>
    private void OnVisionMoreClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button) return;
        menu.DataContext = DataContext;
        MmiMoreCaptureInfoItem.IsEnabled = MmiCaptureInfoToggle.IsEnabled;
        MmiMoreCaptureInfoItem.IsChecked = MmiCaptureInfoToggle.IsChecked == true;
        MmiMoreWorkBandItem.IsChecked = MmiCaptureWorkBandToggle.IsChecked == true;
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void OnMoreCaptureInfoClick(object sender, RoutedEventArgs e) => MmiCaptureInfoToggle.IsChecked = MmiMoreCaptureInfoItem.IsChecked;

    private void OnMoreWorkBandClick(object sender, RoutedEventArgs e) => MmiCaptureWorkBandToggle.IsChecked = MmiMoreWorkBandItem.IsChecked;

    private void OnGenerationMenuButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button) return;
        menu.PlacementTarget = button;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void OnGenerationMenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu || DataContext is not MainViewModel { Camera.ImageSets: { } imageSets }) return;
        var model = new DisplayedFrameMenuViewModel(imageSets, MmiHeightDeviationHost.IsVisible);
        menu.DataContext = model;
        menu.Tag = model.Frame;
    }

    // 화면 조각은 이미지 세트 기능마다 한 번 만든다. 탭을 오가며 다시 Loaded되어도 그대로 쓴다.
    private void FillImageSetViews(IStudioImageSets? owner)
    {
        if (ReferenceEquals(owner, _imageSetsOwner)) return;
        if (MmiGenerationInputHost.Content is IStudioGenerationInputView previous) previous.ChangeRequested -= OnGenerationChangeRequested;
        _imageSetsOwner = owner;
        MmiFrameComparison.Content = owner?.CreateView(StudioImageSetView.Comparison);
        MmiGenerationInputHost.Content = owner?.CreateView(StudioImageSetView.GenerationInput);
        if (MmiGenerationInputHost.Content is IStudioGenerationInputView input) input.ChangeRequested += OnGenerationChangeRequested;
    }

    private void OnGenerationChangeRequested(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => (MmiFrameComparison.Content as IStudioComparisonView)?.FocusFirstFrame()));

    private void OnImageSetsPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.Escape || _workspace is not { } workspace) return;
        workspace.CancelInputCommand.Execute(new Action<bool>(RestoreFocus));

        void RestoreFocus(bool choosing)
        {
            if (!(choosing && (MmiGenerationInputHost.Content as IStudioGenerationInputView)?.FocusChange() == true) && MmiGenerationDisplayedMore.IsVisible)
                MmiGenerationDisplayedMore.Focus();
            e.Handled = true;
        }
    }

    private void OnShowIntegrationGroupClick(object sender, RoutedEventArgs e) => ShowIntegrationGroup();

    /// <summary>
    /// 시안 v26 V12 · R08: 상태 줄 연동 표시나 영상 위 오류 카드에서 3. 비전 설정 속성 열의 "검사 프로그램 연동" 묶음을 열고 그 자리로 옮긴다.
    /// 3단계가 아니면 먼저 3단계로 옮긴다(미적용 변경 확인은 단계 전환이 맡는다).
    /// </summary>
    internal void ShowIntegrationGroup()
    {
        if (DataContext is not MainViewModel main) return;
        var command = main.Navigation.OpenInspectionConnectionTabCommand;
        if (!command.CanExecute(null)) return;
        command.Execute(null);
        if (MmiInspectionConnectionTab.IsSelected) FocusSection(MmiLinkGroupHeader);
    }

    private void OnImageJudgeGroupChecked(object sender, RoutedEventArgs e)
    {
        ((ToggleButton)sender).SetCurrentValue(ToggleButton.IsCheckedProperty, false);
        OpenInspectionSection(MmiImageJudgeTab, MmiImageJudgeGroupHeader);
    }

    private void OpenInspectionSection(TabItem tab, ToggleButton header)
    {
        if (DataContext is not MainViewModel main) return;
        int index = MmiInspectionSettingsTabs.Items.IndexOf(tab);
        main.Navigation.ExpandInspectionSectionCommand.Execute(index);
        if (tab.IsSelected) FocusSection(header);
    }

    private void FocusSection(ToggleButton header)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (!header.IsVisible) return;
            header.BringIntoView();
            header.Focus();
        }));
    }

    // 시각 QA I-01(2026-12-05): [이미지 · 판정 조정] 칸 아래에 스크롤할 내용이 남아 있는 동안만 사라지는 띠를 보인다.
    // 끝까지 내렸거나 내용이 칸에 다 들어가면 숨긴다. 이 칸의 세로 스크롤 막대는 오른쪽 안쪽 여백(Padding.Right) 위에 그려지므로
    // 띠는 내용 오른쪽 끝까지만 덮고 그 여백은 비워 막대를 가리지 않는다(막대 폭으로 비우면 내용 끝 2 px이 덮이지 않고 남았다).
    // ScrollChanged는 스크롤뿐 아니라 내용 높이 · 칸 높이가 바뀔 때도 오므로 카메라를 바꾸거나 칸 경계를 끌어도 다시 계산된다.
    private void OnCaptureSetupScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (sender is not ScrollViewer scroll) return;
        bool hasMoreBelow = scroll.ScrollableHeight - scroll.VerticalOffset > 0.5;
        MmiCaptureSetupMoreFade.Visibility = hasMoreBelow ? Visibility.Visible : Visibility.Collapsed;
        MmiCaptureSetupMoreFade.Margin = new Thickness(0, 0, scroll.Padding.Right, 0);
    }

    private void OnLinkGroupChecked(object sender, RoutedEventArgs e)
    {
        ((ToggleButton)sender).SetCurrentValue(ToggleButton.IsCheckedProperty, false);
        OpenInspectionSection(MmiInspectionConnectionTab, MmiLinkGroupHeader);
    }



}
