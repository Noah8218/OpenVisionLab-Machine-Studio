using System.Globalization;
using System.Windows.Input;
using OpenVisionLab;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal enum DockPaneChange { None, Activate, Show, Hide }

public sealed record WorkspaceDockPaneMenuItem(string Id, string Title, bool IsVisible, string GestureText, ICommand Command);

/// <summary>
/// Owns Shell selection and first-use presentation state without depending on
/// a project, Runtime Engine, or visual tree.
/// </summary>
public sealed class ShellNavigationViewModel : ViewModelBase, IDisposable
{
    private readonly Func<bool> _canStartBlankLayout;
    private readonly Func<bool> _canOpenBundledSample;
    private readonly Func<Task> _openBundledSampleAsync;
    private readonly Func<bool> _canOpenLargeLayoutSample;
    private readonly Func<Task> _openLargeLayoutSampleAsync;
    private readonly Action _onBlankLayoutStarted;
    private readonly Action<Exception> _onCommandException;
    private readonly Func<bool> _resolvePendingPlacementDraft;
    private readonly Func<bool> _canOpenRecipeConnections;
    private readonly Func<bool> _canOpenManualCommissioning;
    private readonly Action? _selectLatestSessionRun;
    private bool _isRecipeConnectionsOpen;
    // 시안 dockPref: 사용자가 하단 패널을 한 번 열거나 닫은 값. 모든 작업 단계가 같이 쓴다. null이면 단계별 기본값.
    private bool? _dockOpen;
    private bool _isCompactLayout;
    private bool _isNarrowLayout;
    private bool _isStartupChoiceVisible;
    private bool _isCommandPaletteOpen;
    private int _selectedDocumentTabIndex;
    private int _selectedWorkspaceIndex;
    private (int Workspace, int Document, int LeftTab, bool Inspector) _resultsReturn = (0, 0, 0, true);
    private bool _isResultSettingsOpen;
    private bool _isExperimentFaultConditionMode;
    private int _selectedExecutionTabIndex;
    private int _selectedInspectionSettingsTabIndex;
    private bool _isInspectionSettingsSectionExpanded = true;
    private int _selectedExperimentTabIndex;
    private int _selectedExperimentCaptureSectionIndex = 1;
    private bool _isInspectorOpen;
    private bool _isEquipmentPaletteOpen = true;
    private readonly StudioUiPreferenceStore _uiPreferences;
    private bool _isLeftPanelOpen = true;
    private bool _isSceneFullscreen;
    private (bool Left, bool Evidence) _beforeSceneFullscreen;
    private bool _isSimulationBottomFolded;
    private bool _isSimulationConditionHistoryOpen;
    // 조건 모듈이 없으면 조건 탭(0 · 2)이 없으므로 관찰 탭에서 시작한다.
    private int _selectedSimulationConditionsTabIndex = HasConditionTabs ? 0 : SimulationObservationTab;
    private static bool HasConditionTabs => ModuleGate.IsLoaded("conditions");
    private static bool HasDiagnostics => ModuleGate.IsLoaded("diagnostics");
    private bool _isResultsListExpanded = true;
    private bool _isEvidenceExpanded;
    // 시안 dockPref: 사용자가 도크를 직접 열고 닫은 적이 있으면 단계를 바꿔도 그 값을 따른다. 없으면 1~3단계 닫힘, 4단계 열림.
    private bool _isFaultPanelOpen;
    // 시뮬레이션 [단계 목록](아래) · 장치 칸(오른쪽)은 따로 열고 닫으며 기본은 닫힘이다(사용자 결정 2026-12-05).
    private bool _isSimulationStepListOpen;
    private bool _isSimulationDevicesOpen;
    private int _simulationStepListHeight;
    private bool _isInspectionSettingsExpanded;
    private bool _isInspectionSettingsVisible = true;
    private bool _isInspectionImageFocused = true;
    private int _selectedEvidenceTabIndex;
    private int _selectedEquipmentEvidenceTabIndex = TimingChartEquipmentEvidenceTabIndex;
    private int _selectedLeftToolTabIndex;
    private OpenVisionLanguageOption _selectedLanguageOption;
    private bool _disposed;
    private IReadOnlyList<WorkspaceDockPaneMenuItem> _dockPaneMenuItems = [];

    public ShellNavigationViewModel(
        bool isStartupChoiceVisible,
        Func<bool> canStartBlankLayout,
        Func<bool> canOpenBundledSample,
        Func<Task> openBundledSampleAsync,
        Action onBlankLayoutStarted,
        Action<Exception> onCommandException,
        Func<bool>? canOpenLargeLayoutSample = null,
        Func<Task>? openLargeLayoutSampleAsync = null,
        Func<bool>? resolvePendingPlacementDraft = null,
        Func<bool>? canOpenRecipeConnections = null,
        Func<bool>? canOpenManualCommissioning = null,
        StudioUiPreferenceStore? preferences = null,
        Action? selectLatestSessionRun = null)
    {
        _uiPreferences = preferences ?? StudioUiPreferenceStore.CreateDefault();
        var preferencesAtStartup = _uiPreferences.Read();
        _simulationStepListHeight = preferencesAtStartup.SimulationStepListHeight is >= 90 and <= 360
            ? preferencesAtStartup.SimulationStepListHeight.Value : 180;
        _isSimulationStepListOpen = preferencesAtStartup.SimulationStepListOpen ?? false;
        _isSimulationDevicesOpen = preferencesAtStartup.SimulationDevicesOpen ?? false;
        _isEquipmentPaletteOpen = !preferencesAtStartup.LibraryCollapsed;
        _workspaceDocks = preferencesAtStartup.WorkspaceDocks ?? new();
        if (!_workspaceDocks.ContainsKey("sequence"))
            _workspaceDocks["sequence"] = new WorkspaceDockPreference(
                preferencesAtStartup.SequenceDockRight, preferencesAtStartup.SequenceDockExpanded,
                preferencesAtStartup.SequenceDockRightWidth, preferencesAtStartup.SequenceDockHeight, null, null);
        _dockOpen = preferencesAtStartup.DockOpen;
        _isEvidenceExpanded = DockOpenPreference ?? false;
        _isLeftPanelOpen = CurrentDock.LeftOpen ?? true;
        _isInspectorOpen = CurrentDock.InspectorOpen ?? false;
        _canStartBlankLayout = canStartBlankLayout ?? throw new ArgumentNullException(nameof(canStartBlankLayout));
        _canOpenBundledSample = canOpenBundledSample ?? throw new ArgumentNullException(nameof(canOpenBundledSample));
        _openBundledSampleAsync = openBundledSampleAsync ?? throw new ArgumentNullException(nameof(openBundledSampleAsync));
        _canOpenLargeLayoutSample = canOpenLargeLayoutSample ?? (() => false);
        _openLargeLayoutSampleAsync = openLargeLayoutSampleAsync ?? (() => Task.CompletedTask);
        _onBlankLayoutStarted = onBlankLayoutStarted ?? throw new ArgumentNullException(nameof(onBlankLayoutStarted));
        _onCommandException = onCommandException ?? throw new ArgumentNullException(nameof(onCommandException));
        _resolvePendingPlacementDraft = resolvePendingPlacementDraft ?? (() => true);
        _canOpenRecipeConnections = canOpenRecipeConnections ?? (() => true);
        _canOpenManualCommissioning = canOpenManualCommissioning ?? (() => true);
        _selectLatestSessionRun = selectLatestSessionRun;
        _isStartupChoiceVisible = isStartupChoiceVisible;
        OpenVisionLanguageService.Load();
        _selectedLanguageOption = LanguageOptions.First(option =>
            option.Language == OpenVisionLanguageService.CurrentLanguage);
        OpenVisionLanguageService.LanguageChanged += OnLanguageChanged;

        StartBlankLayoutCommand = new RelayCommand(
            _ => StartBlankLayout(),
            _ => CanStartBlankLayout,
            useCommandManagerRequery: false);
        OpenBundledSampleCommand = new AsyncRelayCommand(
            async _ => await _openBundledSampleAsync(),
            _ => CanOpenBundledSample,
            _onCommandException,
            useCommandManagerRequery: false);
        OpenLargeLayoutSampleCommand = new AsyncRelayCommand(
            async _ => await _openLargeLayoutSampleAsync(),
            _ => CanOpenLargeLayoutSample,
            _onCommandException,
            useCommandManagerRequery: false);
        ToggleInspectorCommand = new RelayCommand(
            _ =>
            {
                IsInspectorOpen = !IsInspectorOpen;
                if (CanMoveEvidenceDock && !IsSceneFullscreen)
                    UpdateWorkspaceDock(dock => dock with { InspectorOpen = IsInspectorOpen });
            },
            _ => !_disposed,
            useCommandManagerRequery: false);
        OpenCommandPaletteCommand = new RelayCommand(
            _ => SetProperty(ref _isCommandPaletteOpen, true, nameof(IsCommandPaletteOpen)),
            _ => !_disposed);
        CloseCommandPaletteCommand = new RelayCommand(
            _ => SetProperty(ref _isCommandPaletteOpen, false, nameof(IsCommandPaletteOpen)),
            _ => !_disposed);
        ToggleLeftPanelCommand = new RelayCommand(
            _ =>
            {
                if (IsResultsWorkspace) { IsResultsListExpanded = !IsResultsListExpanded; return; }
                IsLeftPanelOpen = !IsLeftPanelOpen;
                if (!IsSceneFullscreen) UpdateWorkspaceDock(dock => dock with { LeftOpen = IsLeftPanelOpen });
            },
            _ => !_disposed,
            useCommandManagerRequery: false);
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(IsDockRight) or nameof(IsEvidenceExpanded) or nameof(IsEquipmentWorkspace) or nameof(IsSequenceWorkspace))
            {
                OnPropertyChanged(nameof(IsDockOnRight));
                OnPropertyChanged(nameof(IsDockCollapsedRight));
            }
            if (e.PropertyName is nameof(IsLeftPanelOpen) or nameof(IsEquipmentWorkspace) or nameof(IsProcessWorkspace) or nameof(IsInspectionWorkspace))
            {
                OnPropertyChanged(nameof(IsDeviceListOpen));
                OnPropertyChanged(nameof(IsStepListOpen));
                OnPropertyChanged(nameof(HasActivityBar));
            }
            if (e.PropertyName is nameof(IsEquipmentWorkspace) or nameof(IsSequenceWorkspace) or nameof(IsProcessWorkspace)) NotifyEquipmentStepMode();
        };
        ToggleDeviceListCommand = new RelayCommand(_ => ToggleOutlineList(equipment: true), _ => !_disposed, useCommandManagerRequery: false);
        ToggleStepListCommand = new RelayCommand(_ => ToggleOutlineList(equipment: false), _ => !_disposed, useCommandManagerRequery: false);
        ToggleDockRightCommand = new RelayCommand(
            _ => IsDockRight = !IsDockRight,
            _ => !_disposed && CanMoveEvidenceDock && !IsSceneFullscreen && !IsModalOverlayOpen);
        PlaceEvidenceDockCommand = new RelayCommand(
            position => IsDockRight = Equals(position, "right"),
            _ => !_disposed && CanMoveEvidenceDock && !IsSceneFullscreen && !IsModalOverlayOpen);
        SwapWorkspaceSidePanesCommand = new RelayCommand(
            _ =>
            {
                UpdateWorkspaceDock(dock => dock with { SidePanesSwapped = !AreWorkspaceSidePanesSwapped });
                OnPropertyChanged(nameof(AreWorkspaceSidePanesSwapped));
            },
            _ => !_disposed && CanMoveEvidenceDock && !IsSceneFullscreen && !IsModalOverlayOpen);
        SwapWorkspaceToolPaneCommand = new RelayCommand(
            _ =>
            {
                UpdateWorkspaceDock(dock => dock with { SidePanesSwapped = !IsWorkspaceToolPaneAlternate });
                RaiseWorkspaceToolPaneChanged();
            },
            _ => !_disposed && CanCustomizeWorkspaceToolPane && !IsSceneFullscreen && !IsModalOverlayOpen);
        ToggleWorkspaceToolPaneCommand = new RelayCommand(
            _ =>
            {
                if (IsSimulationOverviewWorkspace) IsSimulationDiagnosticsExpanded = !IsSimulationDiagnosticsExpanded;
                else if (IsResultsWorkspace) IsResultsListExpanded = !IsResultsListExpanded;
                else
                {
                    IsLeftPanelOpen = !IsLeftPanelOpen;
                    UpdateWorkspaceDock(dock => dock with { LeftOpen = IsLeftPanelOpen });
                }
            },
            _ => !_disposed && CanCustomizeWorkspaceToolPane && !IsSceneFullscreen && !IsModalOverlayOpen);
        ResizeWorkspaceToolPaneCommand = new RelayCommand(
            direction =>
            {
                var increment = Equals(direction, "larger") ? 24 : -24;
                if (IsSimulationOverviewWorkspace && !IsWorkspaceToolPaneAlternate)
                    ApplySimulationStepListHeight(Math.Clamp(SimulationStepListHeight + increment, 90, 360));
                else WorkspaceLeftWidth = Math.Max(IsSimulationOverviewWorkspace ? 310 : 185,
                    WorkspaceToolPaneWidth + increment);
            },
            _ => !_disposed && CanCustomizeWorkspaceToolPane && !IsSceneFullscreen && !IsModalOverlayOpen);
        ResetWorkspaceDockCommand = new RelayCommand(
            _ => { if (ResetDockLayoutRequested is { } reset) reset(); else ResetWorkspaceDock(); },
            _ => !_disposed && !IsSceneFullscreen && !IsModalOverlayOpen);
        ToggleDockPaneCommand = new RelayCommand(
            id => { if (id is string paneId && (paneId != "evidence" || HasDiagnostics)) DockPaneRequested?.Invoke(paneId); },
            id => !_disposed && (id is not "evidence" || HasDiagnostics) && !IsModalOverlayOpen && !(IsSimulationOverviewWorkspace && IsSceneFullscreen));
        // 시안 r45DockMax: 접힌 도크에서 누르면 펼치면서 크게 보인다(접힌 머리 줄의 [크게 보이기]). 펼친 도크에서는 크게 보이기 ↔ 되돌리기.
        // 실제 높이·폭은 ShellWindow가 IsDockMaximized를 보고 도킹 칸 크기로 바꾼다.
        ToggleDockMaximizeCommand = new RelayCommand(
            _ =>
            {
                if (IsEvidenceExpanded) { IsDockMaximized = !IsDockMaximized; return; }
                IsDockMaximized = true;
                IsEvidenceExpanded = true;
                RememberDockExpansion();
            },
            _ => !_disposed,
            useCommandManagerRequery: false);
        ToggleEquipmentPaletteCommand = new RelayCommand(
            _ => IsEquipmentPaletteOpen = !IsEquipmentPaletteOpen,
            _ => !_disposed,
            useCommandManagerRequery: false);
        // spec5:695 다른 입구: 이미 펼쳐져 있어도 검색칸 포커스 요청은 항상 보낸다.
        RevealAddedDeviceCommand = new RelayCommand(_ => IsInspectorOpen = true, _ => !IsInspectorOpen);
        ExpandEquipmentPaletteCommand = new RelayCommand(
            _ => ExpandEquipmentPalette(),
            _ => !_disposed,
            useCommandManagerRequery: false);
        EquipmentPaletteMenuCommand = new RelayCommand(
            _ => { if (IsEquipmentPaletteOpen) IsEquipmentPaletteOpen = false; else ExpandEquipmentPalette(); },
            _ => !_disposed,
            useCommandManagerRequery: false);
        ToggleEvidenceDrawerCommand = new RelayCommand(
            _ =>
            {
                if (!HasDiagnostics) return;
                if (IsSimulationOverviewWorkspace && IsSimulationBottomFolded) IsSimulationBottomFolded = false;
                else IsEvidenceExpanded = !IsEvidenceExpanded;
                RememberDockExpansion();
            },
            _ => !_disposed && HasDiagnostics,
            useCommandManagerRequery: false);
        // spec5 1613(A3-3): 편집 뷰·시뮬레이션 뷰 모두 하단 도크의 라이브 I/O 탭을 연다. 시뮬레이션 뷰에서만 높이 200 px 도크로 붙는다.
        OpenLiveIoPanelCommand = new RelayCommand(
            _ =>
            {
                if (_disposed || !HasDiagnostics) return;
                _isLiveIoSimulationDock = IsSimulationOverviewWorkspace;
                if (IsSimulationOverviewWorkspace) IsSimulationBottomFolded = false;
                SelectedEquipmentEvidenceTabIndex = LiveIoEquipmentEvidenceTabIndex;
                IsEvidenceExpanded = true;
                OnPropertyChanged(nameof(IsLiveIoSimulationDockOpen));
            },
            _ => !_disposed && HasDiagnostics,
            useCommandManagerRequery: false);
        ToggleDiagnosticsPanelCommand = new RelayCommand(
            _ =>
            {
                if (_disposed || !HasDiagnostics) return;
                if (IsDiagnosticsPanelOpen) CloseDiagnosticsPanel(); else OpenDiagnosticsPanel();
            },
            _ => !_disposed && HasDiagnostics,
            useCommandManagerRequery: false);
        ToggleFaultPanelCommand = new RelayCommand(_ => IsFaultPanelOpen = !IsFaultPanelOpen, _ => !_disposed, useCommandManagerRequery: false);
        SelectLanguageCommand = new RelayCommand(parameter =>
        {
            if (parameter is OpenVisionLanguageOption option) SelectedLanguageOption = option;
        }, parameter => !_disposed && parameter is OpenVisionLanguageOption, useCommandManagerRequery: false);
        ToggleLanguageCommand = new RelayCommand(_ =>
        {
            var next = LanguageOptions.FirstOrDefault(option => option.Language != SelectedLanguageOption.Language);
            if (next is not null) SelectLanguageCommand.Execute(next);
        }, _ => !_disposed && LanguageOptions.Count > 1, useCommandManagerRequery: false);
        SelectEquipmentEvidenceTabCommand = new RelayCommand(parameter =>
        {
            if (_disposed || !HasDiagnostics || !int.TryParse(parameter?.ToString(), out var index) || index is < 0 or > MaxEquipmentEvidenceTabIndex || index == TimingChartEquipmentEvidenceTabIndex && !_hasTimingChart) return;
            // spec5 1613: 시뮬레이션 뷰에서 라이브 I/O로 연 도크는 다른 탭을 누르면 다시 숨는다.
            var collapse = IsEvidenceExpanded && !(IsSimulationOverviewWorkspace && IsSimulationBottomFolded)
                && (SelectedEquipmentEvidenceTabIndex == index || IsLiveIoSimulationDockOpen);
            if (IsSimulationOverviewWorkspace) IsSimulationBottomFolded = false;
            // 진단·요청 묶음에서 접으면 접힌 채 진단 탭 줄로 남지 않고 도크 탭 줄로 돌아간다.
            if (collapse && IsDiagnosticsTabGroupSelected)
            {
                CloseDiagnosticsPanel();
                OnPropertyChanged(nameof(IsLiveIoSimulationDockOpen));
                return;
            }

            _isLiveIoSimulationDock = false;
            SelectedEquipmentEvidenceTabIndex = index;
            IsEvidenceExpanded = !collapse;
            RememberDockExpansion();
            OnPropertyChanged(nameof(IsLiveIoSimulationDockOpen));
        }, _ => !_disposed && HasDiagnostics, useCommandManagerRequery: false);
        OpenRecipeConnectionsCommand = new RelayCommand(_ =>
        {
            if (CanOpenRecipeConnections && _resolvePendingPlacementDraft()) IsRecipeConnectionsOpen = true;
        }, _ => CanOpenRecipeConnections);
        CloseRecipeConnectionsCommand = new RelayCommand(_ => CloseRecipeConnections(), _ => !_disposed && IsRecipeConnectionsOpen);
        CloseModalOverlayCommand = new RelayCommand(_ =>
        {
            if (IsRecipeConnectionsOpen) CloseRecipeConnections();
        }, _ => !_disposed && IsModalOverlayOpen);
        OpenComponentLibraryCommand = new RelayCommand(
            _ => SelectedLeftToolTabIndex = 1,
            _ => !_disposed,
            useCommandManagerRequery: false);
        OpenEquipmentWorkspaceCommand = new RelayCommand(_ =>
        {
            if (!_disposed && !IsModalOverlayOpen) IsEquipmentWorkspace = true;
        }, _ => !_disposed && !IsModalOverlayOpen, useCommandManagerRequery: false);
        OpenEquipmentInspectorCommand = new RelayCommand(hasSelection =>
        {
            if (hasSelection is not true || !OpenEquipmentWorkspaceCommand.CanExecute(null)) return;
            OpenEquipmentWorkspaceCommand.Execute(null);
            if (IsEquipmentWorkspace) IsInspectorOpen = true;
        }, hasSelection => hasSelection is true, useCommandManagerRequery: false);
        OpenSimulationOverviewWorkspaceCommand = new RelayCommand(_ =>
        {
            if (!_disposed && !IsModalOverlayOpen) IsSimulationOverviewWorkspace = true;
        }, _ => !_disposed && !IsModalOverlayOpen, useCommandManagerRequery: false);
        OpenSimulationLiveIoPanelCommand = new RelayCommand(_ =>
        {
            if (!HasDiagnostics || !OpenSimulationOverviewWorkspaceCommand.CanExecute(null)) return;
            OpenSimulationOverviewWorkspaceCommand.Execute(null);
            if (IsSimulationOverviewWorkspace) OpenLiveIoPanelCommand.Execute(null);
        }, _ => HasDiagnostics && OpenSimulationOverviewWorkspaceCommand.CanExecute(null), useCommandManagerRequery: false);
        OpenProcessWorkspaceCommand = new RelayCommand(_ =>
        {
            if (!_disposed && !IsModalOverlayOpen) IsProcessWorkspace = true;
        }, _ => !_disposed && !IsModalOverlayOpen && HasSequenceEditing, useCommandManagerRequery: false);
        OpenInspectionWorkspaceCommand = new RelayCommand(_ =>
        {
            if (!_disposed && !IsModalOverlayOpen) IsInspectionWorkspace = true;
        }, _ => !_disposed && !IsModalOverlayOpen, useCommandManagerRequery: false);
        OpenExperimentWorkspaceCommand = new RelayCommand(_ => { if (HasConditionTabs) OpenSimulationConditions(); },
            _ => HasConditionTabs && !_disposed && !IsModalOverlayOpen, useCommandManagerRequery: false);
        ToggleSimulationOverviewWorkspaceCommand = new RelayCommand(_ =>
        {
            if (_disposed || IsStartupChoiceVisible || IsModalOverlayOpen) return;
            var destination = !IsSimulationOverviewWorkspace ? OpenSimulationOverviewWorkspaceCommand
                : HasConditionTabs ? OpenExperimentWorkspaceCommand : OpenEquipmentWorkspaceCommand;
            destination.Execute(null);
        }, _ => !_disposed && !IsStartupChoiceVisible && !IsModalOverlayOpen, useCommandManagerRequery: false);
        OpenFaultConditionTestCommand = new RelayCommand(_ => { if (HasConditionTabs) OpenSimulationConditions(); },
            _ => HasConditionTabs && !_disposed && !IsModalOverlayOpen, useCommandManagerRequery: false);
        ReturnToVerificationObservationCommand = OpenExperimentWorkspaceCommand;
        ToggleSimulationConditionsCommand = new RelayCommand(_ => IsSimulationDevicesOpen = !IsSimulationDevicesOpen,
            _ => !_disposed && IsSimulationOverviewWorkspace && !IsSceneFullscreen && !IsModalOverlayOpen);
        ToggleSimulationBottomCommand = new RelayCommand(_ =>
        {
            if (IsSimulationBottomFolded) IsSimulationBottomFolded = false;
            else if (IsEvidenceExpanded || IsSimulationStepListOpen || IsSimulationConditionHistoryOpen) IsSimulationBottomFolded = true;
            else IsEvidenceExpanded = true;
        }, _ => !_disposed && IsSimulationOverviewWorkspace && !IsSceneFullscreen && !IsModalOverlayOpen);
        ExitSceneFullscreenCommand = new RelayCommand(_ => IsSceneFullscreen = false, _ => IsSceneFullscreen);
        CloseSimulationStepListCommand = new RelayCommand(_ => IsSimulationStepListOpen = false,
            _ => IsSimulationOverviewWorkspace && IsSimulationStepListOpen);
        ToggleSceneFullscreenCommand = new RelayCommand(_ => IsSceneFullscreen = !IsSceneFullscreen,
            _ => !_disposed && IsSimulationOverviewWorkspace && !IsModalOverlayOpen);
        OpenResultsWorkspaceCommand = new RelayCommand(_ =>
        {
            if (_disposed || IsModalOverlayOpen) return;
            IsResultsWorkspace = true;
            if (IsResultsWorkspace) _selectLatestSessionRun?.Invoke();
        },
            _ => !_disposed && !IsModalOverlayOpen, useCommandManagerRequery: false);
        ReturnFromResultsCommand = new RelayCommand(_ =>
        {
            if (_disposed || !IsResultsWorkspace || IsModalOverlayOpen) return;
            var previous = _resultsReturn;
            SelectWorkspace(previous.Workspace, previous.Document);
            if (IsResultsWorkspace) return;
            SelectedLeftToolTabIndex = previous.LeftTab;
            IsInspectorOpen = previous.Inspector;
        }, _ => !_disposed && IsResultsWorkspace && !IsModalOverlayOpen, useCommandManagerRequery: false);
        ReturnToResultsCommand = new RelayCommand(_ =>
        {
            if (HasResultSettingsReturn && !IsModalOverlayOpen) IsResultsWorkspace = true;
        }, _ => HasResultSettingsReturn && !IsModalOverlayOpen, useCommandManagerRequery: false);
        ExpandInspectionSectionCommand = new RelayCommand(parameter =>
        {
            if (parameter is not int index) return;
            SelectedInspectionSettingsTabIndex = index;
            if (SelectedInspectionSettingsTabIndex == index) IsInspectionSettingsSectionExpanded = true;
        });
        OpenInspectionStatusCommand = new RelayCommand(_ =>
        {
            int settingsTab = _hasInspectionLink ? InspectionConnectionTabIndex : 0;
            SelectedInspectionSettingsTabIndex = settingsTab;
            if (SelectedInspectionSettingsTabIndex != settingsTab) return;
            IsInspectionSettingsSectionExpanded = true;
            IsInspectionSettingsPanelOpen = true;
        }, _ => !_disposed);
        // 시안 v24(8차) 카메라 문제 표시를 누르면: 설정 칸을 열고 [이미지·판정 조정] 탭(인덱스 0)으로 간다.
        OpenInspectionImageJudgeCommand = new RelayCommand(_ =>
        {
            SelectedInspectionSettingsTabIndex = 0;
            if (SelectedInspectionSettingsTabIndex != 0) return;
            IsInspectionSettingsSectionExpanded = true;
            IsInspectionSettingsPanelOpen = true;
        }, _ => !_disposed);
        // 메뉴 "검사 프로그램 연동 열기"(시안 95): 3단계 비전 설정으로 옮겨 "검사 프로그램 연동" 탭을 연다. 모달이 열려 있으면 아무것도 하지 않는다.
        OpenInspectionConnectionTabCommand = new RelayCommand(_ =>
        {
            if (_disposed || IsModalOverlayOpen) return;
            IsInspectionWorkspace = true;
            if (!IsInspectionWorkspace) return;
            OpenInspectionStatusCommand.Execute(null);
        }, _ => !_disposed && !IsModalOverlayOpen, useCommandManagerRequery: false);
        OpenManualCommissioningCommand = new RelayCommand(
            _ =>
            {
                if (_disposed || !_canOpenManualCommissioning()) return;
                SelectSimulationTab(0);
                if (IsSimulationWorkspace && !IsSequenceWorkspace) IsInspectorOpen = true;
            },
            _ => !_disposed && _canOpenManualCommissioning(),
            useCommandManagerRequery: false);
        OpenSequenceEditorCommand = new RelayCommand(
            _ => { if (HasSequenceEditing) SelectSimulationTab(1); },
            _ => !_disposed && HasSequenceEditing,
            useCommandManagerRequery: false);
    }

    public event EventHandler? LanguageChanged;

    // spec5:701 빈 장면 문구(장비 배치 뷰). 언어가 바뀌면 OnLanguageChanged에서 다시 읽게 알린다.
    public string EmptySceneLibraryHint => OpenVisionLanguageService.T("Scene.EmptyLibraryHint",
        "오른쪽 장치 라이브러리에서 장치를 누르면 여기에 놓입니다.",
        "Click a device in the device library on the right to place it here.");

    public IReadOnlyList<OpenVisionLanguageOption> LanguageOptions =>
        OpenVisionLanguageService.LanguageOptions;

    public ICommand StartBlankLayoutCommand { get; }

    public ICommand OpenBundledSampleCommand { get; }

    public ICommand OpenLargeLayoutSampleCommand { get; }

    public ICommand ToggleInspectorCommand { get; }

    public ICommand ToggleEquipmentPaletteCommand { get; }

    /// <summary>상단 [+ 장치 추가] · 왼쪽 장치 탭 [+ 추가] · 접힌 띠: 라이브러리를 펼치고 검색칸에 포커스를 요청한다(spec5:695).</summary>
    public ICommand ExpandEquipmentPaletteCommand { get; }
    internal ICommand RevealAddedDeviceCommand { get; }

    /// <summary>메뉴 장비·공정 › 장치 라이브러리 펼치기/접기: 펼쳐져 있으면 접고, 접혀 있으면 펼침 + 포커스(spec5:695).</summary>
    public ICommand EquipmentPaletteMenuCommand { get; }

    /// <summary>팔레트 뷰가 받아 검색칸에 포커스한다. 팔레트가 이미 펼쳐져 있어도 발생한다.</summary>
    public event EventHandler? EquipmentPaletteFocusRequested;

    /// <summary>메뉴 항목 문구. 펼쳐져 있으면 "접기", 접혀 있으면 "펼치기".</summary>
    public string EquipmentPaletteMenuText => IsEquipmentPaletteOpen
        ? OpenVisionLanguageService.T("Shell.MenuLibraryCollapse", "장치 라이브러리 접기", "Collapse device library")
        : OpenVisionLanguageService.T("Shell.MenuLibraryExpand", "장치 라이브러리 펼치기", "Expand device library");

    // 활동 막대에서 열 때는 검색 칸으로 포커스를 바꾸지 않는다.
    internal bool TryOpenDeviceLibrary()
    {
        if (!IsEquipmentWorkspace) IsEquipmentWorkspace = true;
        if (!IsEquipmentWorkspace) return false;
        IsEquipmentPaletteOpen = true;
        return true;
    }

    private void ExpandEquipmentPalette()
    {
        IsEquipmentPaletteOpen = true;
        EquipmentPaletteFocusRequested?.Invoke(this, EventArgs.Empty);
    }

    public ICommand ToggleLeftPanelCommand { get; }

    /// <summary>
    /// 시안 v24(7차, 사용자 결정 "B 구조로 가자") 맨 왼쪽 활동 막대의 [장치 목록] · [스텝 목록].
    /// 다른 단계에 있으면 그 단계(1. 장비 배치 · 2. 시퀀스 편집)로 옮기며 목록을 열고, 이미 열린 그 목록을 다시 누르면 닫는다.
    /// 단계 이동은 다른 단계 이동과 같은 확인(적용하지 않은 변경)을 거친다.
    /// </summary>
    public ICommand ToggleDeviceListCommand { get; }
    public ICommand ToggleStepListCommand { get; }
    public bool IsDeviceListOpen => IsEquipmentWorkspace && IsLeftPanelOpen;
    public bool IsStepListOpen => IsProcessWorkspace && IsLeftPanelOpen;
    /// <summary>활동 막대는 같은 구조를 쓰는 1 · 2 · 3단계에서 보인다(시안 6 · 7차).</summary>
    public bool HasActivityBar => IsEquipmentWorkspace || IsProcessWorkspace || IsInspectionWorkspace;

    private void ToggleOutlineList(bool equipment)
    {
        bool Here() => equipment ? IsEquipmentWorkspace : IsProcessWorkspace;
        if (Here() && IsLeftPanelOpen)
        {
            ToggleLeftPanelCommand.Execute(null);
            return;
        }
        if (!Here())
        {
            if (equipment) IsEquipmentWorkspace = true;
            else IsProcessWorkspace = true;
            // 확인 대화에서 [취소]를 고르면 단계가 바뀌지 않는다. 그때는 목록도 열지 않는다.
            if (!Here()) return;
        }
        if (!IsLeftPanelOpen) ToggleLeftPanelCommand.Execute(null);
    }

    /// <summary>명령 팔레트(Ctrl+K) 열림 상태. 검색과 실행은 CommandPaletteViewModel이 맡는다.</summary>
    public bool IsCommandPaletteOpen => _isCommandPaletteOpen;

    public ICommand OpenCommandPaletteCommand { get; }

    public ICommand CloseCommandPaletteCommand { get; }

    // 명시적인 패널 전환만 저장한다. 전체화면과 탐색 이력은 현재 표시 상태를 바꿀 수 있다.
    public bool IsLeftPanelOpen
    {
        get => _isLeftPanelOpen;
        set => SetProperty(ref _isLeftPanelOpen, value);
    }

    // 3D 장면 전체화면: 새 창 없이 왼쪽 패널 · 아래 근거 영역을 접고(장면 안의 카드 · 하단 띠는 XAML이 가린다), 끄면 들어가기 전 값으로 되돌린다. 저장하지 않는다.
    public bool IsSceneFullscreen
    {
        get => _isSceneFullscreen;
        set
        {
            if (_isSceneFullscreen == value) return;
            if (IsSimulationOverviewWorkspace)
            {
                SetProperty(ref _isSceneFullscreen, value);
                ((RelayCommand)ToggleSimulationConditionsCommand).RaiseCanExecuteChanged();
                ((RelayCommand)ToggleSimulationBottomCommand).RaiseCanExecuteChanged();
                ((RelayCommand)ToggleDockPaneCommand).RaiseCanExecuteChanged();
                return;
            }
            if (value)
            {
                _beforeSceneFullscreen = (IsLeftPanelOpen, IsEvidenceExpanded);
                SetProperty(ref _isSceneFullscreen, true);
                IsLeftPanelOpen = false;
                IsEvidenceExpanded = false;
            }
            else
            {
                IsLeftPanelOpen = _beforeSceneFullscreen.Left;
                IsEvidenceExpanded = _beforeSceneFullscreen.Evidence;
                SetProperty(ref _isSceneFullscreen, false);
            }
        }
    }

    public ICommand ToggleSimulationConditionsCommand { get; }
    public ICommand ToggleSimulationBottomCommand { get; }
    public ICommand ToggleSceneFullscreenCommand { get; }
    internal ICommand ExitSceneFullscreenCommand { get; }
    internal ICommand CloseSimulationStepListCommand { get; }
    internal const int SimulationObservationTab = 1;
    internal const int SimulationAdvancedConditionsTab = 2;
    internal const int SimulationVerificationCasesTab = 3;

    public bool IsSimulationBottomFolded
    {
        get => _isSimulationBottomFolded;
        set
        {
            if (SetProperty(ref _isSimulationBottomFolded, value)) OnPropertyChanged(nameof(IsSimulationBottomVisible));
        }
    }

    public bool IsSimulationBottomVisible => !IsSimulationBottomFolded && (IsEvidenceExpanded || IsSimulationStepListOpen || IsSimulationConditionHistoryOpen);

    public bool IsSimulationConditionHistoryOpen
    {
        get => _isSimulationConditionHistoryOpen;
        set
        {
            if (SetProperty(ref _isSimulationConditionHistoryOpen, value && ModuleGate.IsLoaded("history"))) OnPropertyChanged(nameof(IsSimulationBottomVisible));
        }
    }

    internal void ShowSimulationConditionHistory()
    {
        IsSimulationBottomFolded = false;
        if (IsSimulationConditionHistoryOpen) OnPropertyChanged(nameof(IsSimulationConditionHistoryOpen));
        else IsSimulationConditionHistoryOpen = true;
    }

    public int SelectedSimulationConditionsTabIndex
    {
        get => _selectedSimulationConditionsTabIndex;
        set { if (value >= 0) SetProperty(ref _selectedSimulationConditionsTabIndex, value); }
    }

    internal void OpenSimulationConditions(int tab = 0)
    {
        if (_disposed || IsModalOverlayOpen) return;
        SelectSimulationTab(0);
        if (!IsSimulationOverviewWorkspace) return;
        IsSceneFullscreen = false;
        SelectedSimulationConditionsTabIndex = HasConditionTabs || tab == SimulationVerificationCasesTab ? tab : SimulationObservationTab;
        IsSimulationDevicesOpen = true;
    }

    public ICommand ToggleEvidenceDrawerCommand { get; }
    public ICommand OpenLiveIoPanelCommand { get; }

    public ICommand ToggleFaultPanelCommand { get; }

    public ICommand SelectLanguageCommand { get; }
    public ICommand ToggleLanguageCommand { get; }

    public ICommand SelectEquipmentEvidenceTabCommand { get; }

    public ICommand OpenComponentLibraryCommand { get; }

    public ICommand OpenManualCommissioningCommand { get; }

    public ICommand OpenSequenceEditorCommand { get; }

    internal ICommand ExpandInspectionSectionCommand { get; }
    public ICommand OpenInspectionStatusCommand { get; }
    public ICommand OpenInspectionConnectionTabCommand { get; }
    public ICommand OpenInspectionImageJudgeCommand { get; }

    public ICommand OpenResultsWorkspaceCommand { get; }

    public ICommand ReturnFromResultsCommand { get; }

    public ICommand ReturnToResultsCommand { get; }


    public ICommand OpenEquipmentWorkspaceCommand { get; }
    public ICommand OpenEquipmentInspectorCommand { get; }
    public ICommand OpenSimulationOverviewWorkspaceCommand { get; }
    public ICommand ToggleSimulationOverviewWorkspaceCommand { get; }
    public ICommand OpenSimulationLiveIoPanelCommand { get; }
    public ICommand OpenProcessWorkspaceCommand { get; }
    public ICommand OpenInspectionWorkspaceCommand { get; }
    public ICommand OpenExperimentWorkspaceCommand { get; }
    public ICommand OpenFaultConditionTestCommand { get; }
    /// <summary>[4. 검증 조건] 탭 클릭: 실험·데이터(조건·이상 모드)이면 4단계 관찰로 돌아온다. 그 밖에는 아무것도 하지 않는다.</summary>
    public ICommand ReturnToVerificationObservationCommand { get; }

    public ICommand OpenRecipeConnectionsCommand { get; }

    public ICommand CloseRecipeConnectionsCommand { get; }

    public ICommand CloseModalOverlayCommand { get; }

    public bool HasResultSettingsReturn => !_disposed && _isResultSettingsOpen && IsInspectionWorkspace;

    // 셸 위 모달 겹 화면은 레시피 연결 하나다(시험 시나리오 창은 2026-12-03 사용자 결정으로 제거, 조건별 일괄 실행이 대신한다).
    public bool IsModalOverlayOpen => IsRecipeConnectionsOpen;

    public bool IsRecipeConnectionsOpen
    {
        get => _isRecipeConnectionsOpen;
        private set
        {
            if (!SetProperty(ref _isRecipeConnectionsOpen, value)) return;
            OnPropertyChanged(nameof(IsModalOverlayOpen));
            InvalidateCommands();
        }
    }

    internal bool CanOpenRecipeConnections => !_disposed && !IsStartupChoiceVisible && !IsModalOverlayOpen && _canOpenRecipeConnections();

    internal void CloseRecipeConnections()
    {
        if (!_disposed) IsRecipeConnectionsOpen = false;
    }

    public bool IsCompactLayout
    {
        get => _isCompactLayout;
        set => SetProperty(ref _isCompactLayout, value);
    }

    public bool IsNarrowLayout
    {
        get => _isNarrowLayout;
        set
        {
            if (SetProperty(ref _isNarrowLayout, value)) OnPropertyChanged(nameof(IsInspectionSettingsPanelOpen));
        }
    }

    public int SelectedDocumentTabIndex
    {
        get => _selectedDocumentTabIndex;
        set
        {
            if (value is < 0 or > 4 || value == InspectionConnectionTabIndex && !_hasInspectionLink) return;
            if (value == _selectedDocumentTabIndex && value switch
                {
                    0 => IsEquipmentWorkspace,
                    1 => IsInspectionWorkspace,
                    2 => IsSimulationWorkspace && SelectedExecutionTabIndex == 1,
                    3 => IsResultsWorkspace,
                    4 => IsExperimentWorkspace,
                    _ => true
                }) return;
            switch (value)
            {
                case 0:
                    SelectWorkspace(0, 0);
                    break;
                case 1:
                    SelectWorkspace(2, 1);
                    break;
                case 2:
                    SelectSimulationTab(1);
                    break;
                case 3:
                    SelectWorkspace(3, 3);
                    break;
                case 4:
                    OpenSimulationConditions();
                    break;
            }
        }
    }

    public int SelectedDocumentContentIndex => _selectedDocumentTabIndex switch
    {
        0 or 2 => 0,
        1 => 1,
        3 => 2,
        4 => 3,
        _ => 0
    };

    public int SelectedWorkspaceIndex
    {
        get => _selectedWorkspaceIndex;
        set
        {
            if (value == 4)
            {
                OpenSimulationConditions();
                return;
            }
            if (value is < 0 or > 4 || value == _selectedWorkspaceIndex) return;
            SelectWorkspace(value, value switch
            {
                0 => 0,
                1 => _selectedExecutionTabIndex == 1 ? 2 : 0,
                2 => 1,
                3 => 3,
                4 => 4,
                _ => 0
            });
        }
    }

    public bool IsEquipmentWorkspace
    {
        get => _selectedWorkspaceIndex == 0;
        set { if (value) SelectedWorkspaceIndex = 0; }
    }

    public bool IsSimulationWorkspace
    {
        get => _selectedWorkspaceIndex == 1;
        set { if (value) SelectedWorkspaceIndex = 1; }
    }

    public bool IsProcessWorkspace
    {
        get => IsSequenceWorkspace;
        set
        {
            // 공개판에는 시퀀스 작업 공간이 없다(시퀀스 편집 모듈). 켜려는 요청은 무시한다.
            if (!value || !HasSequenceEditing) return;
            OpenSequenceEditorCommand.Execute(null);
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsSimulationOverviewWorkspace));
        }
    }

    public bool IsSimulationOverviewWorkspace
    {
        get => IsSimulationWorkspace && !IsSequenceWorkspace;
        set
        {
            if (!value) return;
            SelectSimulationTab(0);
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsProcessWorkspace));
        }
    }

    private int _dockWorkspaceChangeDepth;

    /// <summary>
    /// 단계(<see cref="SelectedWorkspaceIndex"/>)와 실행 탭(<see cref="SelectedExecutionTabIndex"/>)을 차례로 바꾸는 중이다.
    /// 그동안 나오는 단계 · 탭 알림은 중간 작업 영역(예: 1. 장비 배치 → 2. 시퀀스 편집 사이의 시뮬레이션)을 가리키므로 셸은 도킹 배치를 바꾸지 않고,
    /// 이동이 끝난 뒤의 <see cref="DockWorkspace"/> 알림에서 한 번만 바꾼다.
    /// </summary>
    public bool IsDockWorkspaceChanging => _dockWorkspaceChangeDepth > 0;

    /// <summary>시뮬레이션 단계의 실행 탭(0 시뮬레이션, 1 2. 시퀀스 편집)으로 간다. 도킹 작업 영역이 바뀌면 끝에 한 번 알린다.</summary>
    /// <remarks>IsSimulationWorkspace와 SelectedExecutionTabIndex를 따로 바꾸면 셸이 중간 작업 영역으로 한 번 더 전환하므로, 둘을 함께 바꿀 때는 이것을 부른다.</remarks>
    internal void SelectSimulationTab(int executionTabIndex)
    {
        var before = DockWorkspace;
        _dockWorkspaceChangeDepth++;
        try
        {
            IsSimulationWorkspace = true;
            if (IsSimulationWorkspace) SelectedExecutionTabIndex = executionTabIndex;
        }
        finally { _dockWorkspaceChangeDepth--; }
        if (_dockWorkspaceChangeDepth == 0 && DockWorkspace != before) OnPropertyChanged(nameof(DockWorkspace));
    }

    // 시안 v26 E23–E26 · R09 · R10: 1. 장비 배치 목록의 [스텝] 모드. 단계는 1단계 그대로이고, 왼쪽은 스텝 목록 · 속성 열은 고른 스텝이 된다.
    // 장치 선택(Layout)과 스텝 선택(SequenceEditor)은 따로 남으므로 [장치 | 스텝]을 바꾸면 그 모드의 마지막 선택이 다시 보인다(E24).
    private bool _isEquipmentStepMode;

    public bool IsEquipmentStepMode
    {
        get => _isEquipmentStepMode;
        set { if (SetProperty(ref _isEquipmentStepMode, value && (HasSequenceEditing || !value))) NotifyEquipmentStepMode(); }
    }

    /// <summary>시퀀스 편집 모듈이 있으면 참. 없으면 2. 시퀀스 편집 단계와 1단계 [스텝] 목록이 없다.</summary>
    public bool HasSequenceEditing { get; } = ModuleGate.IsLoaded("sequenceediting");

    /// <summary>1. 장비 배치이면서 [스텝] 모드.</summary>
    public bool IsEquipmentStepList => IsEquipmentWorkspace && _isEquipmentStepMode;

    /// <summary>왼쪽 스텝 목록이 보이는가: 2. 시퀀스 편집이거나 1단계 [스텝] 모드.</summary>
    public bool IsStepListVisible => IsSequenceWorkspace || IsEquipmentStepList;

    /// <summary>목록 머리 [장치] 탭. 1단계에서는 모드만 바꾸고, 다른 단계에서는 1. 장비 배치 장치 모드로 간다.</summary>
    public bool IsOutlineDeviceTabChecked
    {
        get => IsEquipmentWorkspace && !_isEquipmentStepMode;
        set
        {
            if (!value) return;
            IsEquipmentStepMode = false;
            if (!IsEquipmentWorkspace) IsEquipmentWorkspace = true;
        }
    }

    /// <summary>목록 머리 [스텝] 탭. 1단계에서는 그 자리에서 [스텝] 모드가 되고, 다른 단계에서는 예전처럼 2. 시퀀스 편집으로 간다.</summary>
    public bool IsOutlineStepTabChecked
    {
        get => IsSequenceWorkspace || IsEquipmentStepList;
        set
        {
            if (!value) return;
            if (IsEquipmentWorkspace) IsEquipmentStepMode = true;
            else IsProcessWorkspace = true;
        }
    }

    private void NotifyEquipmentStepMode()
    {
        OnPropertyChanged(nameof(IsEquipmentStepList));
        OnPropertyChanged(nameof(IsStepListVisible));
        OnPropertyChanged(nameof(IsOutlineDeviceTabChecked));
        OnPropertyChanged(nameof(IsOutlineStepTabChecked));
    }

    public bool IsEquipmentOutlineVisible => IsEquipmentWorkspace && SelectedLeftToolTabIndex == 0
        || (IsSimulationWorkspace || IsExperimentWorkspace) && SelectedLeftToolTabIndex == 3;

    public int SelectedExecutionTabIndex
    {
        get => IsSimulationWorkspace ? _selectedExecutionTabIndex : 0;
        set
        {
            if (!IsSimulationWorkspace || value is < 0 or > 1) return;
            if (_selectedExecutionTabIndex == value) return;
            if (value == 1 && !HasSequenceEditing) { OnPropertyChanged(); return; }
            if (!_resolvePendingPlacementDraft()) { OnPropertyChanged(); return; }
            if (value == 1) IsSceneFullscreen = false;
            if (value == 1) _simulationEvidenceBeforeSequence = IsEvidenceExpanded;
            // Complete legacy defaults before the shell restores the target workspace's saved layout.
            _selectedExecutionTabIndex = value;
            _isLiveIoSimulationDock = false;
            RestoreWorkspaceDock(value == 0 ? _simulationEvidenceBeforeSequence : null);
            OnPropertyChanged(nameof(IsLiveIoSimulationDockOpen));
            OnPropertyChanged(nameof(IsSequenceWorkspace));
            OnPropertyChanged(nameof(IsProcessWorkspace));
            OnPropertyChanged(nameof(IsSimulationOverviewWorkspace));
            OnPropertyChanged(nameof(IsDockedInspectorOpen));
            if (value == 1) IsInspectorOpen = CurrentDock.InspectorOpen ?? false;
            var documentTabIndex = value == 1 ? 2 : 0;
            var documentChanged = _selectedDocumentTabIndex != documentTabIndex;
            _selectedDocumentTabIndex = documentTabIndex;
            OnPropertyChanged();
            if (documentChanged)
            {
                OnPropertyChanged(nameof(SelectedDocumentTabIndex));
                OnPropertyChanged(nameof(SelectedDocumentContentIndex));
            }
        }
    }

    public bool IsInspectionWorkspace
    {
        get => _selectedWorkspaceIndex == 2;
        set { if (value) SelectedWorkspaceIndex = 2; }
    }

    public int SelectedInspectionSettingsTabIndex
    {
        get => _selectedInspectionSettingsTabIndex;
        set
        {
            if (value is < 0 or > 4) return;
            if (_selectedInspectionSettingsTabIndex == 4 && value != 4 && !_resolvePendingPlacementDraft())
            {
                OnPropertyChanged();
                return;
            }
            var previous = _selectedInspectionSettingsTabIndex;
            if (!SetProperty(ref _selectedInspectionSettingsTabIndex, value)) return;
            IsInspectionSettingsSectionExpanded = true;
            // 시안 25: '장비 시야' 탭(1)은 장면과 이미지를 나란히 보이고, 다른 탭으로 나가면 이미지 중심으로 돌아간다.
            if (value == 1) IsInspectionImageFocused = false;
            else if (previous == 1) IsInspectionImageFocused = true;
        }
    }

    public bool IsInspectionSettingsSectionExpanded
    {
        get => _isInspectionSettingsSectionExpanded;
        set => SetProperty(ref _isInspectionSettingsSectionExpanded, value);
    }

    public bool IsInspectorOpen
    {
        get => _isInspectorOpen;
        set
        {
            if (!value && _isInspectorOpen && !_resolvePendingPlacementDraft())
            {
                OnPropertyChanged();
                return;
            }
            if (SetProperty(ref _isInspectorOpen, value))
            {
                OnPropertyChanged(nameof(IsEquipmentInspectorOpen));
                OnPropertyChanged(nameof(IsDockedInspectorOpen));
                OnPropertyChanged(nameof(IsEquipmentPaletteVisible));
            }
        }
    }

    // 장치 라이브러리 팔레트의 펼침 상태. 접으면 30폭 띠만 남는다(spec5:691). 인스펙터 열림과는 따로 기억하고 사용자 설정에 저장한다(spec5:703).
    public bool IsEquipmentPaletteOpen
    {
        get => _isEquipmentPaletteOpen;
        set
        {
            if (!SetProperty(ref _isEquipmentPaletteOpen, value)) return;
            OnPropertyChanged(nameof(EquipmentPaletteMenuText));
            _uiPreferences.Update(preferences => preferences with { LibraryCollapsed = !value });
        }
    }

    // 장비 배치에서 인스펙터가 닫혀 있으면 4번 열을 팔레트(또는 접힌 띠)가 쓴다.
    public bool IsEquipmentPaletteVisible => IsEquipmentWorkspace;

    public bool IsEquipmentInspectorOpen => IsEquipmentWorkspace && IsInspectorOpen;
    public bool IsSequenceWorkspace => IsSimulationWorkspace && SelectedExecutionTabIndex == 1;
    public bool IsDockedInspectorOpen => (IsEquipmentWorkspace || IsSequenceWorkspace) && IsInspectorOpen;

    public bool IsResultsListExpanded
    {
        get => _isResultsListExpanded;
        set
        {
            if (!SetProperty(ref _isResultsListExpanded, value)) return;
            if (IsResultsWorkspace) UpdateWorkspaceDock(dock => dock with { LeftOpen = value });
        }
    }

    public bool IsEvidenceExpanded
    {
        get => _isEvidenceExpanded;
        set
        {
            // 하단 패널은 진단 모듈 화면이다. 모듈이 없으면 열리지 않는다.
            if (!SetProperty(ref _isEvidenceExpanded, value && ModuleGate.IsLoaded("diagnostics"))) return;
            if (!value && !IsSceneFullscreen)
            {
                _isLiveIoSimulationDock = false;
                // 명시적으로 접으면 도크 탭으로 돌아간다. 전체화면의 임시 숨김은 현재 패널·탭을 보존한다.
                if (IsDiagnosticsTabGroupSelected) SelectedEquipmentEvidenceTabIndex = _lastDockEvidenceTabIndex;
            }
            RaiseEquipmentEvidenceSelectionChanged();
            OnPropertyChanged(nameof(IsSimulationBottomVisible));
        }
    }

    // 메뉴 "이상 조건 테스트"와 제목 줄 고장 시뮬레이션 칩이 같은 팝업 열림 상태를 공유한다.
    public bool IsFaultPanelOpen
    {
        get => _isFaultPanelOpen;
        set => SetProperty(ref _isFaultPanelOpen, value);
    }

    /// <summary>시뮬레이션 아래 [단계 목록] 칸(simulation.steps). 진행 카드의 [단계 목록]과 창 메뉴가 이 값만 바꾼다.</summary>
    public bool IsSimulationStepListOpen
    {
        get => _isSimulationStepListOpen;
        set
        {
            if (!SetProperty(ref _isSimulationStepListOpen, value)) return;
            _uiPreferences.Update(current => current with { SimulationStepListOpen = value });
            RaiseSimulationDiagnosticsChanged();
            OnPropertyChanged(nameof(IsSimulationBottomVisible));
        }
    }

    /// <summary>시뮬레이션 오른쪽 장치 칸(simulation.devices). 보기·창 메뉴의 작업 패널 목록이나 칸 닫기로 바뀐다.</summary>
    public bool IsSimulationDevicesOpen
    {
        get => _isSimulationDevicesOpen;
        set
        {
            if (!SetProperty(ref _isSimulationDevicesOpen, value)) return;
            _uiPreferences.Update(current => current with { SimulationDevicesOpen = value });
            RaiseSimulationDiagnosticsChanged();
        }
    }

    /// <summary>두 칸 중 하나라도 열렸으면 true. 값을 넣으면 두 칸을 함께 열거나 닫는다(작업 패널 열기 · 닫기 명령).</summary>
    public bool IsSimulationDiagnosticsExpanded
    {
        get => _isSimulationStepListOpen || _isSimulationDevicesOpen;
        set
        {
            IsSimulationStepListOpen = value;
            IsSimulationDevicesOpen = value;
        }
    }

    private void RaiseSimulationDiagnosticsChanged()
    {
        OnPropertyChanged(nameof(IsSimulationDiagnosticsExpanded));
        OnPropertyChanged(nameof(IsSimulationDiagnosticsDockedRight));
    }

    public int SimulationStepListHeight => _simulationStepListHeight;

    internal bool TryApplySimulationStepListHeight(string text) =>
        int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.CurrentCulture, out var height)
        && ApplySimulationStepListHeight(height);

    internal bool ApplySimulationStepListHeight(int value)
    {
        if (value is < 90 or > 360) return false;
        if (SetProperty(ref _simulationStepListHeight, value, nameof(SimulationStepListHeight)))
            _uiPreferences.Update(current => current with { SimulationStepListHeight = value });
        return true;
    }

    public bool IsInspectionSettingsVisible
    {
        get => _isInspectionSettingsVisible;
        set
        {
            if (SetProperty(ref _isInspectionSettingsVisible, value)) OnPropertyChanged(nameof(IsInspectionSettingsPanelOpen));
        }
    }

    public bool IsInspectionSettingsPanelOpen
    {
        get => IsInspectionSettingsVisible && (!IsNarrowLayout || IsInspectionSettingsExpanded);
        set
        {
            IsInspectionSettingsVisible = value;
            if (value && IsNarrowLayout) IsInspectionSettingsExpanded = true;
        }
    }

    public bool IsInspectionSettingsExpanded
    {
        get => _isInspectionSettingsExpanded;
        set
        {
            if (SetProperty(ref _isInspectionSettingsExpanded, value)) OnPropertyChanged(nameof(IsInspectionSettingsPanelOpen));
        }
    }

    public bool IsInspectionImageFocused
    {
        get => _isInspectionImageFocused;
        set
        {
            if (!SetProperty(ref _isInspectionImageFocused, value)) return;
            OnPropertyChanged(nameof(IsInspectionSceneVisible));
        }
    }

    public bool IsInspectionSceneVisible
    {
        get => !IsInspectionImageFocused;
        set => IsInspectionImageFocused = !value;
    }

    public int SelectedEvidenceTabIndex
    {
        get => _selectedEvidenceTabIndex;
        set
        {
            // 인라인 증거 탭은 로그(0) · 알람(1) 두 개뿐이다. 시퀀스 · 타이밍 · 스텝 표 · 라이브 I/O는 하단 도크로 옮겼다.
            if (value is < 0 or > 1) return;
            SetProperty(ref _selectedEvidenceTabIndex, value);
        }
    }

    public int SelectedEquipmentEvidenceTabIndex
    {
        get => _selectedEquipmentEvidenceTabIndex;
        set
        {
            if (value is < 0 or > MaxEquipmentEvidenceTabIndex || value == TimingChartEquipmentEvidenceTabIndex && !_hasTimingChart
                || value == RequestsEquipmentEvidenceTabIndex && !_hasInspectionLink) return;
            var wasDiagnostics = IsDiagnosticsTabGroupSelected;
            if (!SetProperty(ref _selectedEquipmentEvidenceTabIndex, value)) return;
            if (value is >= LiveIoEquipmentEvidenceTabIndex and <= DeviceStepsEquipmentEvidenceTabIndex)
                _lastDockEvidenceTabIndex = value;
            else
            {
                _lastDiagnosticsEvidenceTabIndex = value;
                // 도크에서 진단 묶음으로 넘어가는 순간의 펼침 상태를 기억해 닫을 때 되돌린다.
                if (!wasDiagnostics) _dockExpandedBeforeDiagnostics = _isEvidenceExpanded;
            }
            RaiseEquipmentEvidenceSelectionChanged();
        }
    }

    private int _lastDockEvidenceTabIndex = TimingChartEquipmentEvidenceTabIndex;
    private int _lastDiagnosticsEvidenceTabIndex;
    private bool _dockExpandedBeforeDiagnostics;

    public ICommand ToggleDiagnosticsPanelCommand { get; }

    private void OpenDiagnosticsPanel()
    {
        _isLiveIoSimulationDock = false;
        SelectedEquipmentEvidenceTabIndex = _lastDiagnosticsEvidenceTabIndex; // 도크 → 진단 전환 시 펼침 상태도 여기서 기억된다.
        IsEvidenceExpanded = true;
    }

    private void CloseDiagnosticsPanel()
    {
        // 인덱스를 먼저 도크로 돌려야 IsEvidenceExpanded=false가 다시 이 복귀를 부르지 않는다.
        SelectedEquipmentEvidenceTabIndex = _lastDockEvidenceTabIndex;
        IsEvidenceExpanded = _dockExpandedBeforeDiagnostics;
    }

    /// <summary>셸 하단 도크(EquipmentBottomPanel)의 "라이브 I/O" 탭 인덱스. 이벤트·요청·생성·알람(0~3) 뒤의 다섯 번째 탭이다.</summary>
    public const int LiveIoEquipmentEvidenceTabIndex = 4;

    /// <summary>시안 첫 3탭(시퀀스 · 타이밍 차트 · 장치별 스텝 표)의 도크 인덱스. 기존 0~4 의미를 바꾸지 않으려고 뒤에 붙였다. 화면 순서는 EventJournalView 머리가 정한다.</summary>
    public const int SequenceEquipmentEvidenceTabIndex = 5;
    public const int TimingChartEquipmentEvidenceTabIndex = 6;

    private bool _hasTimingChart = true;

    /// <summary>도크 기본 탭: 타이밍 차트, 타이밍 모듈이 없으면 시퀀스.</summary>
    public int DefaultDockEvidenceTabIndex => _hasTimingChart ? TimingChartEquipmentEvidenceTabIndex : SequenceEquipmentEvidenceTabIndex;

    /// <summary>
    /// 타이밍 차트 모듈이 없는 셸(1-b). 기본 · 마지막 도크 탭을 시퀀스로 바꾸고, 이후 타이밍 탭(6) 선택은 받지 않는다.
    /// MainViewModel이 만든 직후 한 번 부른다.
    /// </summary>
    private const int InspectionConnectionTabIndex = 3;
    private const int RequestsEquipmentEvidenceTabIndex = 1;
    private bool _hasInspectionLink = true;

    /// <summary>검사 연동 모듈이 없으면 비전 설정의 연동 묶음과 아래 도크의 요청 탭을 고르지 못하게 한다.</summary>
    internal void UseWithoutInspectionLink() => _hasInspectionLink = false;

    internal void UseWithoutTimingChart()
    {
        _hasTimingChart = false;
        if (_lastDockEvidenceTabIndex == TimingChartEquipmentEvidenceTabIndex) _lastDockEvidenceTabIndex = SequenceEquipmentEvidenceTabIndex;
        if (_selectedEquipmentEvidenceTabIndex == TimingChartEquipmentEvidenceTabIndex) SelectedEquipmentEvidenceTabIndex = SequenceEquipmentEvidenceTabIndex;
    }
    public const int DeviceStepsEquipmentEvidenceTabIndex = 7;
    /// <summary>시안 별도 '진단·요청' 패널의 첫 탭 "실행 진단". 이벤트·검사 요청·AI 생성·알람(0~3)과 한 묶음(IsDiagnosticsTabGroupSelected)이다.</summary>
    public const int DiagnosticsEquipmentEvidenceTabIndex = 8;
    public const int MaxEquipmentEvidenceTabIndex = 8;

    private bool _isLiveIoSimulationDock;
    private bool? _simulationEvidenceBeforeSequence;

    /// <summary>시뮬레이션 뷰에서 라이브 I/O 패널로 도크가 열려 있는 동안 true. ShellWindow가 하단 행 높이를 200 px로 줄인다(spec5 1613).</summary>
    public bool IsLiveIoSimulationDockOpen =>
        _isLiveIoSimulationDock && IsSimulationOverviewWorkspace && IsEvidenceExpanded && SelectedEquipmentEvidenceTabIndex == LiveIoEquipmentEvidenceTabIndex;

    public const int MinDockRightWidth = 250;
    public const int MaxDockRightWidth = 520;

    private static readonly WorkspaceDockPreference DefaultDock = new(null, null, null, null, null, null);
    private readonly Dictionary<string, WorkspaceDockPreference> _workspaceDocks;
    private readonly bool[] _dockMaximizedByWorkspace = new bool[6];

    public ICommand ToggleDockRightCommand { get; }
    public ICommand PlaceEvidenceDockCommand { get; }
    public ICommand ResetWorkspaceDockCommand { get; }
    public ICommand SwapWorkspaceSidePanesCommand { get; }
    public ICommand SwapWorkspaceToolPaneCommand { get; }
    public ICommand ToggleWorkspaceToolPaneCommand { get; }
    public ICommand ResizeWorkspaceToolPaneCommand { get; }
    public ICommand ToggleDockMaximizeCommand { get; }

    public string DockWorkspace => _selectedWorkspaceIndex switch
    {
        0 => "equipment",
        1 => IsSequenceWorkspace ? "sequence" : "simulation",
        2 => "inspection",
        3 => "results",
        _ => "experiment",
    };

    public Action<string>? DockPaneRequested { get; set; }
    public Action? ResetDockLayoutRequested { get; set; }
    public ICommand ToggleDockPaneCommand { get; }
    public IReadOnlyList<WorkspaceDockPaneMenuItem> DockPaneMenuItems => _dockPaneMenuItems;

    public void SetDockPaneMenuItems(IEnumerable<(string Id, string Title, bool IsVisible, string GestureText)> panes)
    {
        _dockPaneMenuItems = panes.Select(pane => new WorkspaceDockPaneMenuItem(pane.Id, pane.Title, pane.IsVisible, pane.GestureText, ToggleDockPaneCommand)).ToArray();
        OnPropertyChanged(nameof(DockPaneMenuItems));
    }

    internal const string EquipmentPropsGroup = "equipment.props";

    // 이전 배치에 새로 생긴 칸이 없으면 그 단계만 기본 배치로 연다.
    internal string? RestoreDockLayout(string workspace, bool layoutPerMode, out bool discardedSequenceLayout)
    {
        discardedSequenceLayout = false;
        if (!layoutPerMode) return null;
        var layout = ReadDockLayout(workspace);
        if (layout is null) return null;
        if (HasRequiredDockPane(workspace, layout)) return layout;
        RememberDockLayout(workspace, null);
        if (workspace == "sequence")
        {
            RememberPanelOpen(workspace, false, false);
            discardedSequenceLayout = true;
        }
        return null;
    }

    internal DockPaneChange RequestDockPaneChange(string workspace, string paneId, bool isVisible)
    {
        if (workspace == "simulation")
        {
            if (IsSceneFullscreen) return DockPaneChange.None;
            if (IsSimulationBottomFolded && paneId is "simulation.evidence" or "simulation.steps" or "simulation.condition-history")
            {
                IsSimulationBottomFolded = false;
                return DockPaneChange.Activate;
            }
        }
        if (paneId.EndsWith(".inspector", StringComparison.Ordinal))
        {
            IsInspectorOpen = !isVisible;
            // 배치 초안의 변경을 취소하면 속성 칸을 그대로 둔다.
            if (IsInspectorOpen == isVisible) return DockPaneChange.None;
        }
        return isVisible ? DockPaneChange.Hide : DockPaneChange.Show;
    }

    internal void SynchronizeDockPanes(string workspace, Func<string, bool> isVisible, bool hasExplorer,
        bool stepAddHiddenWithColumn, bool inspectionInline)
    {
        if (workspace != "simulation" && hasExplorer) IsLeftPanelOpen = isVisible(workspace + ".explorer");
        if (workspace == "results") IsResultsListExpanded = IsLeftPanelOpen;
        if (workspace is "equipment" or "sequence") IsInspectorOpen = isVisible(workspace + ".inspector");
        // 속성 열을 접어 함께 숨긴 탭은 사용자가 닫은 것으로 기록하지 않는다.
        if (workspace == "equipment" && !stepAddHiddenWithColumn) IsEquipmentPaletteOpen = isVisible("equipment.library");
        if (workspace == "simulation")
        {
            if (!IsSimulationBottomFolded) IsSimulationStepListOpen = isVisible("simulation.steps");
            if (!IsSimulationBottomFolded) IsSimulationConditionHistoryOpen = isVisible("simulation.condition-history");
            IsSimulationDevicesOpen = isVisible("simulation.devices");
        }
        if (workspace == "inspection") IsInspectionSettingsVisible = inspectionInline || isVisible("inspection.properties");
        if (workspace == "experiment") IsLeftPanelOpen = isVisible("experiment.explorer");
        if (workspace != "simulation" || !IsSimulationBottomFolded) IsEvidenceExpanded = isVisible(workspace + ".evidence");
    }

    internal void RememberPaneVisibility(string? workspace, string id, bool isVisible)
    {
        if (id.EndsWith(".evidence", StringComparison.Ordinal)) RememberDockExpansion();
        if (workspace is "equipment" or "sequence" or "inspection")
        {
            if (id == workspace + ".explorer") RememberPanelOpen(workspace, isVisible, null);
            if (id == workspace + ".inspector") RememberPanelOpen(workspace, null, isVisible);
        }
    }

    internal static bool HasRequiredDockPane(string workspace, string layout)
    {
        var requiredPane = workspace switch
        {
            "sequence" => "sequence.tracks",
            "equipment" => "@" + EquipmentPropsGroup,
            "inspection" => "inspection.camera",
            _ => null
        };
        return requiredPane is null || layout.Contains(requiredPane, StringComparison.Ordinal);
    }

    public string? ReadDockLayout(string workspace)
    {
        var saved = _uiPreferences.Read().DockLayouts?.GetValueOrDefault(workspace);
        return saved is { Version: 1 } ? saved.Layout : null;
    }

    public void RememberDockLayout(string workspace, string? layout)
    {
        _uiPreferences.Update(current =>
        {
            var layouts = current.DockLayouts is { } saved ? new Dictionary<string, WorkspaceLayoutPreference>(saved) : new();
            if (layout is null) layouts.Remove(workspace);
            else layouts[workspace] = new WorkspaceLayoutPreference(1, layout);
            return current with { DockLayouts = layouts };
        });
    }

    private WorkspaceDockPreference CurrentDock => _workspaceDocks.GetValueOrDefault(DockWorkspace) ?? DefaultDock;

    /// <summary>
    /// 시안 v24 B 구조(사용자 결정 2026-12-04 "B 구조로 가자"): 단계별 기본 배치와 단계별 기억.
    /// 장비 배치 = 목록 + 속성, 2. 시퀀스 편집 = 목록 · 속성 닫힘(흐름도가 목록 역할, 고른 자리에서 편집),
    /// 3. 비전 설정 = 목록 닫힘(이미지 중심). 사용자가 바꾼 열림은 그 단계에만 남는다.
    /// </summary>
    public bool IsLeftPanelOpenFor(string workspace) =>
        _workspaceDocks.GetValueOrDefault(workspace)?.LeftOpen ?? workspace is not ("sequence" or "inspection");

    public bool IsInspectorOpenFor(string workspace) =>
        _workspaceDocks.GetValueOrDefault(workspace)?.InspectorOpen ?? workspace != "sequence";

    /// <summary>시안 v24(13차) 2. 시퀀스 편집의 3D 미니맵: 켜짐 · 크게 보기를 그 단계에만 기억한다. 기본은 꺼짐(3D는 칸에 있다).</summary>
    public bool IsSceneMinimapFor(string workspace) => _workspaceDocks.GetValueOrDefault(workspace)?.SceneMinimap ?? false;
    public bool IsSceneMinimapLargeFor(string workspace) => _workspaceDocks.GetValueOrDefault(workspace)?.SceneMinimapLarge ?? false;

    public void RememberSceneMinimap(string workspace, bool? on, bool? large)
    {
        var current = _workspaceDocks.GetValueOrDefault(workspace) ?? DefaultDock;
        Remember(workspace, current, current with { SceneMinimap = on ?? current.SceneMinimap, SceneMinimapLarge = large ?? current.SceneMinimapLarge });
    }

    /// <summary>도킹 칸에서 사용자가 목록 · 속성을 열고 닫으면 그 단계에만 기억한다.</summary>
    public void RememberPanelOpen(string workspace, bool? leftOpen, bool? inspectorOpen)
    {
        var current = _workspaceDocks.GetValueOrDefault(workspace) ?? DefaultDock;
        Remember(workspace, current, current with { LeftOpen = leftOpen ?? current.LeftOpen, InspectorOpen = inspectorOpen ?? current.InspectorOpen });
    }

    private void Remember(string workspace, WorkspaceDockPreference current, WorkspaceDockPreference next)
    {
        if (next == current) return;
        _workspaceDocks[workspace] = next;
        _uiPreferences.Update(preferences =>
        {
            var docks = preferences.WorkspaceDocks ?? new Dictionary<string, WorkspaceDockPreference>();
            docks[workspace] = next;
            return preferences with { WorkspaceDocks = docks };
        });
    }

    public bool CanMoveEvidenceDock => IsEquipmentWorkspace || IsSequenceWorkspace;
    public bool CanCustomizeWorkspaceToolPane => !CanMoveEvidenceDock;
    public bool IsWorkspaceToolPaneAlternate => CanCustomizeWorkspaceToolPane && CurrentDock.SidePanesSwapped == true;
    public double WorkspaceToolPaneWidth => WorkspaceLeftWidth ?? (IsSimulationOverviewWorkspace ? 390 : IsExperimentWorkspace ? IsCompactLayout ? 238 : 280
        : IsResultsWorkspace ? IsCompactLayout ? 220 : 248 : IsCompactLayout ? 240 : 280);
    public bool IsSimulationDiagnosticsDockedRight => IsSimulationOverviewWorkspace && IsWorkspaceToolPaneAlternate && IsSimulationDiagnosticsExpanded;

    private void RaiseWorkspaceToolPaneChanged()
    {
        OnPropertyChanged(nameof(IsWorkspaceToolPaneAlternate));
        OnPropertyChanged(nameof(IsSimulationDiagnosticsDockedRight));
        OnPropertyChanged(nameof(WorkspaceToolPaneWidth));
    }

    public bool AreWorkspaceSidePanesSwapped => CanMoveEvidenceDock && CurrentDock.SidePanesSwapped == true;

    public double? WorkspaceInspectorWidth
    {
        get => DockSize(CurrentDock.InspectorWidth, 300, 520);
        set
        {
            var width = DockSize(value, 300, 520);
            if (WorkspaceInspectorWidth == width) return;
            UpdateWorkspaceDock(dock => dock with { InspectorWidth = width });
            OnPropertyChanged();
        }
    }

    public bool IsDockRight
    {
        get => CanMoveEvidenceDock && CurrentDock.Right == true;
        set
        {
            if (!CanMoveEvidenceDock || IsDockRight == value) return;
            UpdateWorkspaceDock(dock => dock with { Right = value });
            OnPropertyChanged();
        }
    }

    public bool IsDockOnRight => IsDockRight && IsEvidenceExpanded;
    public bool IsDockCollapsedRight => IsDockRight && !IsEvidenceExpanded;

    public double DockRightWidth
    {
        get => DockSize(CurrentDock.RightWidth, MinDockRightWidth, MaxDockRightWidth) ?? 340;
        set
        {
            var width = DockSize(value, MinDockRightWidth, MaxDockRightWidth);
            if (width is null || DockRightWidth == width) return;
            UpdateWorkspaceDock(dock => dock with { RightWidth = width });
            OnPropertyChanged();
        }
    }

    public double? DockBottomHeight
    {
        get => DockSize(CurrentDock.BottomHeight, 180, 440);
        set
        {
            var height = DockSize(value, 180, 440);
            if (DockBottomHeight == height) return;
            UpdateWorkspaceDock(dock => dock with { BottomHeight = height });
            OnPropertyChanged();
        }
    }

    public double? WorkspaceLeftWidth
    {
        get => DockSize(CurrentDock.LeftWidth, 185, 420);
        set
        {
            var width = DockSize(value, 185, 420);
            if (WorkspaceLeftWidth == width) return;
            UpdateWorkspaceDock(dock => dock with { LeftWidth = width });
            OnPropertyChanged();
            OnPropertyChanged(nameof(WorkspaceToolPaneWidth));
        }
    }

    private static double? DockSize(double? value, double min, double max) =>
        value is double number && double.IsFinite(number) ? Math.Clamp(number, min, max) : null;

    private void UpdateWorkspaceDock(Func<WorkspaceDockPreference, WorkspaceDockPreference> change)
    {
        var workspace = DockWorkspace;
        var updated = change(CurrentDock);
        _workspaceDocks[workspace] = updated;
        _uiPreferences.Update(current =>
        {
            var layouts = current.WorkspaceDocks ?? new Dictionary<string, WorkspaceDockPreference>();
            layouts[workspace] = updated;
            return current with { WorkspaceDocks = layouts };
        });
    }

    // 하단 패널 열림 선호. 한 번 조작한 값(_dockOpen)이 있으면 장비 배치 · 공정 · 시뮬레이션 · 실험 단계가 같이 쓰고, 없으면 작업 영역별 이전 값을 쓴다.
    // 시안 3단계(비전 설정)에는 하단 패널이 없어 공통 값을 따르지 않는다. 검사 · 결과는 작업 영역별 값을 그대로 쓴다.
    private bool UsesSharedDockOpen => DockWorkspace is not ("inspection" or "results");
    private bool? DockOpenPreference => UsesSharedDockOpen ? _dockOpen ?? CurrentDock.Open : CurrentDock.Open;

    internal void RememberDockExpansion()
    {
        if (IsSceneFullscreen) return;
        var open = IsEvidenceExpanded;
        if (!UsesSharedDockOpen)
        {
            UpdateWorkspaceDock(dock => dock with { Open = open });
            return;
        }
        _dockOpen = open;
        _uiPreferences.Update(current => current with { DockOpen = open });
    }

    private void RestoreWorkspaceDock(bool? open = null)
    {
        IsLeftPanelOpen = IsResultsWorkspace || (CurrentDock.LeftOpen ?? true);
        if (IsResultsWorkspace) SetProperty(ref _isResultsListExpanded, CurrentDock.LeftOpen ?? true, nameof(IsResultsListExpanded));
        // 시뮬레이션 두 칸의 열림은 단계별 LeftOpen이 아니라 IsSimulationStepListOpen · IsSimulationDevicesOpen이 따로 기억한다.
        RaiseWorkspaceToolPaneChanged();
        IsEvidenceExpanded = open ?? DockOpenPreference ?? false;
        OnPropertyChanged(nameof(IsDockRight));
        OnPropertyChanged(nameof(DockRightWidth));
        OnPropertyChanged(nameof(DockBottomHeight));
        OnPropertyChanged(nameof(WorkspaceLeftWidth));
        OnPropertyChanged(nameof(WorkspaceInspectorWidth));
        OnPropertyChanged(nameof(AreWorkspaceSidePanesSwapped));
        OnPropertyChanged(nameof(IsDockMaximized));
    }

    private void ResetWorkspaceDock()
    {
        if (CanCustomizeWorkspaceToolPane)
        {
            UpdateWorkspaceDock(dock => dock with { LeftOpen = null, LeftWidth = null, SidePanesSwapped = null });
            if (IsSimulationOverviewWorkspace)
            {
                ApplySimulationStepListHeight(180);
                IsSimulationDiagnosticsExpanded = false;
            }
            else if (IsResultsWorkspace)
            {
                SetProperty(ref _isResultsListExpanded, true, nameof(IsResultsListExpanded));
            }
            IsLeftPanelOpen = true;
            OnPropertyChanged(nameof(WorkspaceLeftWidth));
            RaiseWorkspaceToolPaneChanged();
            return;
        }
        UpdateWorkspaceDock(_ => DefaultDock);
        // 배치 초기화는 모든 단계가 같이 쓰는 하단 패널 열림 값도 지워 단계 기본값으로 돌린다.
        _dockOpen = null;
        _uiPreferences.Update(current => current with { DockOpen = null });
        IsDockMaximized = false;
        RestoreWorkspaceDock();
        IsInspectorOpen = false;
    }

    /// <summary>"크게 보이기" 상태(높이 = 중앙 영역의 80%). 작업영역별로 세션 동안만 기억하고, 작업영역이 바뀌면 그 작업영역의 마지막 값으로 돌아간다.</summary>
    public bool IsDockMaximized
    {
        get => _dockMaximizedByWorkspace[IsSequenceWorkspace ? 5 : _selectedWorkspaceIndex];
        set
        {
            if (_dockMaximizedByWorkspace[IsSequenceWorkspace ? 5 : _selectedWorkspaceIndex] == value) return;
            _dockMaximizedByWorkspace[IsSequenceWorkspace ? 5 : _selectedWorkspaceIndex] = value;
            OnPropertyChanged();
        }
    }

    public bool IsEquipmentEventsSelected => IsEvidenceExpanded && SelectedEquipmentEvidenceTabIndex == 0;
    public bool IsEquipmentRequestsSelected => IsEvidenceExpanded && SelectedEquipmentEvidenceTabIndex == RequestsEquipmentEvidenceTabIndex;
    public bool IsEquipmentGenerationSelected => IsEvidenceExpanded && SelectedEquipmentEvidenceTabIndex == 2;
    public bool IsEquipmentAlarmsSelected => IsEvidenceExpanded && SelectedEquipmentEvidenceTabIndex == 3;
    public bool IsEquipmentLiveIoSelected => IsEvidenceExpanded && SelectedEquipmentEvidenceTabIndex == LiveIoEquipmentEvidenceTabIndex;
    public bool IsEquipmentSequenceSelected => IsEvidenceExpanded && SelectedEquipmentEvidenceTabIndex == SequenceEquipmentEvidenceTabIndex;
    // 시안 03: 도크가 접힌 머리줄에서도 시퀀스 탭 전용 단추(2줄 보기 · + 스텝 · 자동 켜짐)가 보인다.
    public bool IsEquipmentSequenceTabActive => SelectedEquipmentEvidenceTabIndex == SequenceEquipmentEvidenceTabIndex;
    // 시안 13: 서랍이 접혀 있어도 마지막으로 고른 도크 탭에는 선택 밑줄이 보인다(내용 표시는 위의 Is...Selected가 따로 정한다).
    // 시안 14 · 16 · 17: 탭 줄의 시퀀스 단추 묶음은 시퀀스 · 장치별 스텝 표 · 라이브 I/O 탭에서 보인다(타이밍 차트 15는 '1사이클 타이밍 기록').
    public bool IsDockSequenceButtonsVisible => IsEquipmentSequenceTabActive || IsEquipmentDeviceStepsTabActive || IsEquipmentLiveIoTabActive;
    public bool IsEquipmentTimingChartTabActive => SelectedEquipmentEvidenceTabIndex == TimingChartEquipmentEvidenceTabIndex;
    public bool IsEquipmentDeviceStepsTabActive => SelectedEquipmentEvidenceTabIndex == DeviceStepsEquipmentEvidenceTabIndex;
    public bool IsEquipmentLiveIoTabActive => SelectedEquipmentEvidenceTabIndex == LiveIoEquipmentEvidenceTabIndex;
    public bool IsEquipmentTimingChartSelected => IsEvidenceExpanded && SelectedEquipmentEvidenceTabIndex == TimingChartEquipmentEvidenceTabIndex;
    public bool IsEquipmentDeviceStepsSelected => IsEvidenceExpanded && SelectedEquipmentEvidenceTabIndex == DeviceStepsEquipmentEvidenceTabIndex;
    public bool IsEquipmentDiagnosticsSelected => IsEvidenceExpanded && SelectedEquipmentEvidenceTabIndex == DiagnosticsEquipmentEvidenceTabIndex;
    /// <summary>탭 줄 전환용: 이벤트·검사 요청·AI 생성·알람·실행 진단이면 진단 탭 줄, 아니면 도크 탭 줄.</summary>
    public bool IsDiagnosticsTabGroupSelected => SelectedEquipmentEvidenceTabIndex is 0 or 1 or 2 or 3 or DiagnosticsEquipmentEvidenceTabIndex;
    public bool IsDockTabGroupSelected => !IsDiagnosticsTabGroupSelected;
    /// <summary>보기 메뉴 '하단 패널 열기/접기'가 읽는 진단·요청 패널 열림 상태.</summary>
    public bool IsDiagnosticsPanelOpen => IsEvidenceExpanded && IsDiagnosticsTabGroupSelected;

    public bool IsExperimentWorkspace
    {
        get => _selectedWorkspaceIndex == 4;
        set { if (value) SelectedWorkspaceIndex = 4; }
    }

    /// <summary>4단계에서 실험 탭 줄을 보이는 조건·이상 상태. false가 관찰(기본)이다.</summary>
    public bool IsExperimentFaultConditionMode
    {
        get => _isExperimentFaultConditionMode;
        set
        {
            if (!SetProperty(ref _isExperimentFaultConditionMode, value)) return;
            // 실험·데이터는 장면을 보이지 않으므로 장면 전체화면을 끝낸다(전체화면이면 탐색기 · 탭이 숨는다).
            if (value) IsSceneFullscreen = false;
            // 실험·데이터(시안 ws==='exp')에는 아래 도크가 없다. 4단계 안에서 들어오면 접고, 관찰로 돌아오면 ExpandExperimentObservationDock이 다시 연다.
            if (value && IsExperimentWorkspace) IsEvidenceExpanded = false;
            if (!value && IsExperimentWorkspace) ExpandExperimentObservationDock();
        }
    }

    private void ExpandExperimentObservationDock()
    {
        SelectedEquipmentEvidenceTabIndex = DefaultDockEvidenceTabIndex;
        IsEvidenceExpanded = true;
    }

    /// <summary>바깥 탭 0=촬영 조건, 1=설비 이상, 2=비전 통신 이상, 3=이미지 세트, 4=임시 조건. 범위 밖 값은 무시한다.</summary>
    public int SelectedExperimentTabIndex
    {
        get => _selectedExperimentTabIndex;
        set { if (value is >= 0 and <= 4) SetProperty(ref _selectedExperimentTabIndex, value); }
    }

    /// <summary>촬영 조건 탭 안쪽 구역 0=촬영 설정, 1=편차, 2=입력 생성, 3=조건 목록. 범위 밖 값은 무시한다.</summary>
    public int SelectedExperimentCaptureSectionIndex
    {
        get => _selectedExperimentCaptureSectionIndex;
        set { if (value is >= 0 and <= 3) SetProperty(ref _selectedExperimentCaptureSectionIndex, value); }
    }

    public bool IsResultsWorkspace
    {
        get => _selectedWorkspaceIndex == 3;
        set { if (value) SelectedWorkspaceIndex = 3; }
    }

    public int SelectedLeftToolTabIndex
    {
        get => _selectedLeftToolTabIndex;
        set
        {
            if (!SetProperty(ref _selectedLeftToolTabIndex, value)) return;
            OnPropertyChanged(nameof(IsEquipmentOutlineVisible));
        }
    }

    public bool IsStartupChoiceVisible => _isStartupChoiceVisible;

    /// <summary>시작 화면에서 레시피를 연 적이 있는지. 시안은 그 뒤 다시 그린 시작 화면의 첫 사용 띠에서 둘째 문장을 지운다(r55SanitizeDOM).</summary>
    public bool HasLeftStartScreen { get; internal set; }

    public OpenVisionLanguageOption SelectedLanguageOption
    {
        get => _selectedLanguageOption;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (ReferenceEquals(_selectedLanguageOption, value))
            {
                return;
            }

            _selectedLanguageOption = value;
            OnPropertyChanged();
            OpenVisionLanguageService.SetLanguage(value.Language);
        }
    }

    internal bool CanStartBlankLayout => !_disposed
        && IsStartupChoiceVisible
        && _canStartBlankLayout();

    internal bool CanOpenBundledSample => !_disposed
        && IsStartupChoiceVisible
        && _canOpenBundledSample();

    internal bool CanOpenLargeLayoutSample => !_disposed
        && IsStartupChoiceVisible
        && _canOpenLargeLayoutSample();

    /// <summary>열려 있는 레시피를 닫지 않고 시작 화면만 다시 보인다. 저장 안 한 변경 확인은 호출자(MainViewModel)가 먼저 거친다.</summary>
    public void ShowStartupChoice()
    {
        if (_disposed || !SetProperty(ref _isStartupChoiceVisible, true, nameof(IsStartupChoiceVisible)))
        {
            return;
        }

        InvalidateCommands();
    }

    public void HideStartupChoice()
    {
        if (_disposed || !SetProperty(ref _isStartupChoiceVisible, false, nameof(IsStartupChoiceVisible)))
        {
            return;
        }

        HasLeftStartScreen = true;

        InvalidateCommands();
    }

    public void InvalidateCommands()
    {
        ((RelayCommand)StartBlankLayoutCommand).RaiseCanExecuteChanged();
        ((AsyncRelayCommand)OpenBundledSampleCommand).RaiseCanExecuteChanged();
        ((AsyncRelayCommand)OpenLargeLayoutSampleCommand).RaiseCanExecuteChanged();
        ((RelayCommand)ToggleInspectorCommand).RaiseCanExecuteChanged();
        ((RelayCommand)ToggleLeftPanelCommand).RaiseCanExecuteChanged();
        ((RelayCommand)ToggleEquipmentPaletteCommand).RaiseCanExecuteChanged();
        ((RelayCommand)ExpandEquipmentPaletteCommand).RaiseCanExecuteChanged();
        ((RelayCommand)EquipmentPaletteMenuCommand).RaiseCanExecuteChanged();
        ((RelayCommand)ToggleEvidenceDrawerCommand).RaiseCanExecuteChanged();
        ((RelayCommand)OpenLiveIoPanelCommand).RaiseCanExecuteChanged();
        ((RelayCommand)ToggleFaultPanelCommand).RaiseCanExecuteChanged();
        ((RelayCommand)SelectLanguageCommand).RaiseCanExecuteChanged();
        ((RelayCommand)OpenResultsWorkspaceCommand).RaiseCanExecuteChanged();
        ((RelayCommand)ReturnFromResultsCommand).RaiseCanExecuteChanged();
        ((RelayCommand)ReturnToResultsCommand).RaiseCanExecuteChanged();
        ((RelayCommand)OpenEquipmentWorkspaceCommand).RaiseCanExecuteChanged();
        ((RelayCommand)OpenSimulationOverviewWorkspaceCommand).RaiseCanExecuteChanged();
        ((RelayCommand)ToggleSimulationOverviewWorkspaceCommand).RaiseCanExecuteChanged();
        ((RelayCommand)OpenSimulationLiveIoPanelCommand).RaiseCanExecuteChanged();
        ((RelayCommand)OpenProcessWorkspaceCommand).RaiseCanExecuteChanged();
        ((RelayCommand)OpenInspectionWorkspaceCommand).RaiseCanExecuteChanged();
        ((RelayCommand)OpenInspectionConnectionTabCommand).RaiseCanExecuteChanged();
        ((RelayCommand)OpenExperimentWorkspaceCommand).RaiseCanExecuteChanged();
        ((RelayCommand)OpenFaultConditionTestCommand).RaiseCanExecuteChanged();
        ((RelayCommand)SelectEquipmentEvidenceTabCommand).RaiseCanExecuteChanged();
        ((RelayCommand)OpenComponentLibraryCommand).RaiseCanExecuteChanged();
        ((RelayCommand)OpenManualCommissioningCommand).RaiseCanExecuteChanged();
        ((RelayCommand)OpenSequenceEditorCommand).RaiseCanExecuteChanged();
        ((RelayCommand)OpenRecipeConnectionsCommand).RaiseCanExecuteChanged();
        ((RelayCommand)CloseRecipeConnectionsCommand).RaiseCanExecuteChanged();
        ((RelayCommand)CloseModalOverlayCommand).RaiseCanExecuteChanged();
    }

    internal void ClearResultSettingsReturn()
    {
        if (!_isResultSettingsOpen) return;
        _isResultSettingsOpen = false;
        OnPropertyChanged(nameof(HasResultSettingsReturn));
        InvalidateCommands();
    }

    internal bool OpenResultCameraSettings()
    {
        if (_disposed || !IsResultsWorkspace || IsModalOverlayOpen) return false;
        IsInspectionWorkspace = true;
        if (!IsInspectionWorkspace) return false;
        _isResultSettingsOpen = true;
        SelectedInspectionSettingsTabIndex = 0;
        IsInspectionSettingsExpanded = true;
        IsInspectorOpen = true;
        OnPropertyChanged(nameof(HasResultSettingsReturn));
        InvalidateCommands();
        return true;
    }

    internal void EnterEquipmentAuthoring()
    {
        if (_disposed) return;
        HideStartupChoice();
        IsEquipmentWorkspace = true;
        SelectedLeftToolTabIndex = 0;
        IsInspectorOpen = false;
        IsEvidenceExpanded = false;
    }

    private void StartBlankLayout()
    {
        if (!CanStartBlankLayout)
        {
            return;
        }

        EnterEquipmentAuthoring();
        _onBlankLayoutStarted();
        InvalidateCommands();
    }

    private void SelectWorkspace(int workspaceIndex, int documentIndex)
    {
        var previousExecutionTabIndex = SelectedExecutionTabIndex;
        var wasExperimentWorkspace = IsExperimentWorkspace;
        var workspaceChanged = _selectedWorkspaceIndex != workspaceIndex;
        var documentChanged = _selectedDocumentTabIndex != documentIndex;
        if ((workspaceChanged || documentChanged) && !_resolvePendingPlacementDraft())
        {
            OnPropertyChanged(string.Empty);
            return;
        }
        if (workspaceChanged && workspaceIndex == 3 && !_isResultSettingsOpen)
            _resultsReturn = (_selectedWorkspaceIndex, _selectedDocumentTabIndex, _selectedLeftToolTabIndex, IsInspectorOpen);
        if (workspaceChanged && workspaceIndex != 2 && _isResultSettingsOpen)
        {
            _isResultSettingsOpen = false;
            OnPropertyChanged(nameof(HasResultSettingsReturn));
        }
        if (workspaceChanged) IsSceneFullscreen = false;
        if (workspaceChanged) _isLiveIoSimulationDock = false;
        // 실험·데이터는 아래 도크를 접어 둔다(G0742). 4단계를 떠나기 전에 관찰 기본으로 되돌려야 셸이 저장하는 4단계 배치에 접힌 도크가 남지 않는다.
        if (workspaceChanged && wasExperimentWorkspace && _isExperimentFaultConditionMode && DockOpenPreference != false) IsEvidenceExpanded = true;
        _selectedWorkspaceIndex = workspaceIndex;
        // 시안 spec5:1584·1585: 4단계 기본은 관찰이고 실험 탭 줄은 조건·이상에서만 보인다.
        if (workspaceChanged && wasExperimentWorkspace)
        {
            _isExperimentFaultConditionMode = false;
            OnPropertyChanged(nameof(IsExperimentFaultConditionMode));
        }
        if (workspaceChanged && IsExperimentWorkspace && !_isExperimentFaultConditionMode)
        {
            if (DockOpenPreference != false) ExpandExperimentObservationDock();
            else IsEvidenceExpanded = false;
            IsLeftPanelOpen = CurrentDock.LeftOpen ?? true;
            RaiseWorkspaceToolPaneChanged();
        }
        else if (workspaceChanged) RestoreWorkspaceDock();
        _selectedDocumentTabIndex = documentIndex;
        if (workspaceChanged && workspaceIndex is 1 or 4)
        {
            SelectedLeftToolTabIndex = 3;
        }
        else if (workspaceChanged && _selectedLeftToolTabIndex == 3)
        {
            SelectedLeftToolTabIndex = 0;
        }
        if (workspaceIndex == 0 && _selectedLeftToolTabIndex == 2)
        {
            SelectedLeftToolTabIndex = 0;
        }
        if (workspaceChanged)
        {
            // 시안에는 오른쪽 속성 인스펙터가 없다: 장비 배치는 닫힌 채 시작하고 인라인 폼의 [속성 열기]가 연다.
            IsInspectorOpen = CanMoveEvidenceDock && CurrentDock.InspectorOpen == true;
        }
        if (!workspaceChanged)
        {
            if (documentChanged)
            {
                OnPropertyChanged(nameof(SelectedDocumentTabIndex));
                OnPropertyChanged(nameof(SelectedDocumentContentIndex));
            }
            return;
        }
        OnPropertyChanged(nameof(IsEquipmentWorkspace));
        OnPropertyChanged(nameof(IsEquipmentInspectorOpen));
        OnPropertyChanged(nameof(IsEquipmentPaletteVisible));
        OnPropertyChanged(nameof(IsSequenceWorkspace));
        OnPropertyChanged(nameof(IsDockRight));
        OnPropertyChanged(nameof(DockRightWidth));
        OnPropertyChanged(nameof(IsProcessWorkspace));
        OnPropertyChanged(nameof(IsSimulationOverviewWorkspace));
        OnPropertyChanged(nameof(IsDockedInspectorOpen));
        OnPropertyChanged(nameof(IsSimulationWorkspace));
        OnPropertyChanged(nameof(IsLiveIoSimulationDockOpen));
        OnPropertyChanged(nameof(IsInspectionWorkspace));
        OnPropertyChanged(nameof(IsResultsWorkspace));
        OnPropertyChanged(nameof(IsDockMaximized));
        if (wasExperimentWorkspace != IsExperimentWorkspace) OnPropertyChanged(nameof(IsExperimentWorkspace));
        OnPropertyChanged(nameof(IsEquipmentOutlineVisible));
        if (previousExecutionTabIndex != SelectedExecutionTabIndex)
            OnPropertyChanged(nameof(SelectedExecutionTabIndex));
        // These notifications let the shell restore XML; no default visibility/side notifications may follow.
        OnPropertyChanged(nameof(SelectedWorkspaceIndex));
        if (documentChanged)
        {
            OnPropertyChanged(nameof(SelectedDocumentTabIndex));
            OnPropertyChanged(nameof(SelectedDocumentContentIndex));
        }
        InvalidateCommands();
    }

    private void RaiseEquipmentEvidenceSelectionChanged()
    {
        OnPropertyChanged(nameof(IsEquipmentEventsSelected));
        OnPropertyChanged(nameof(IsEquipmentRequestsSelected));
        OnPropertyChanged(nameof(IsEquipmentGenerationSelected));
        OnPropertyChanged(nameof(IsEquipmentAlarmsSelected));
        OnPropertyChanged(nameof(IsEquipmentLiveIoSelected));
        OnPropertyChanged(nameof(IsEquipmentSequenceSelected));
        OnPropertyChanged(nameof(IsEquipmentSequenceTabActive));
        OnPropertyChanged(nameof(IsEquipmentTimingChartSelected));
        OnPropertyChanged(nameof(IsEquipmentTimingChartTabActive));
        OnPropertyChanged(nameof(IsEquipmentDeviceStepsTabActive));
        OnPropertyChanged(nameof(IsEquipmentLiveIoTabActive));
        OnPropertyChanged(nameof(IsDockSequenceButtonsVisible));
        OnPropertyChanged(nameof(IsEquipmentDeviceStepsSelected));
        OnPropertyChanged(nameof(IsEquipmentDiagnosticsSelected));
        OnPropertyChanged(nameof(IsDiagnosticsTabGroupSelected));
        OnPropertyChanged(nameof(IsDockTabGroupSelected));
        OnPropertyChanged(nameof(IsDiagnosticsPanelOpen));
        OnPropertyChanged(nameof(IsLiveIoSimulationDockOpen));
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        var option = LanguageOptions.FirstOrDefault(item =>
            item.Language == OpenVisionLanguageService.CurrentLanguage);
        if (option is not null && !ReferenceEquals(_selectedLanguageOption, option))
        {
            _selectedLanguageOption = option;
            OnPropertyChanged(nameof(SelectedLanguageOption));
        }

        OnPropertyChanged(nameof(EmptySceneLibraryHint));
        OnPropertyChanged(nameof(EquipmentPaletteMenuText));
        LanguageChanged?.Invoke(this, e);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        IsRecipeConnectionsOpen = false;
        _disposed = true;
        DockPaneRequested = null;
        ResetDockLayoutRequested = null;
        OpenVisionLanguageService.LanguageChanged -= OnLanguageChanged;
        LanguageChanged = null;
        EquipmentPaletteFocusRequested = null;
        InvalidateCommands();
    }
}
