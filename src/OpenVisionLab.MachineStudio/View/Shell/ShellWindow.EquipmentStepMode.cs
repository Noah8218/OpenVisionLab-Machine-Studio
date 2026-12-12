using System.ComponentModel;
using System.Windows.Threading;
using AvalonDock.Layout;
using OpenVisionLab.MachineStudio.Theme;
using OpenVisionLab.MachineStudio.View.Sequence;
using OpenVisionLab.MachineStudio.ViewModel;
using OpenVisionLab.Wpf.Docking;

namespace OpenVisionLab.MachineStudio.View.Shell;

/// <summary>
/// 시안 v26 E23–E26 · R10: 1. 장비 배치 목록 [스텝] 모드의 셸 쪽 처리.
/// 속성 열의 둘째 탭은 장치 모드에서 [장치 추가](라이브러리), 스텝 모드에서 [스텝 추가]이다.
/// [스텝 추가]는 라이브러리를 보이지 않고 스텝 종류 전체 보기 창을 연 뒤 [속성] 탭으로 돌아간다(목록 [+ 추가]와 같은 곳).
/// 스텝 모드에서 고른 스텝이 바뀌면 속성 열이 그 행 방향에서 짧게 들어온다(장치 모드 L05와 같은 움직임, 동작 줄이기면 바로).
/// 스텝 모드에서 속성 열을 닫으면 [스텝 추가] 탭도 함께 숨어 열 전체가 닫히고, 다시 열면 둘 다 돌아온다(사용자 결정 2026-12-06).
/// </summary>
public partial class ShellWindow
{
    private LayoutAnchorable? _stepModeLibraryTab;
    private ShellNavigationViewModel? _stepModeNavigation;
    private SequenceEditorViewModel? _stepModeEditor;
    private int _lastLinkedStepOrder = -1;

    /// <summary>
    /// 스텝 모드에서 속성 열을 닫을 때 셸이 함께 숨긴 [스텝 추가] 탭. 이 숨김은 장치 라이브러리 펼침 설정(IsEquipmentPaletteOpen)을 바꾸지 않는다.
    /// 펼침 설정은 사용자가 탭을 직접 닫거나 연 값이고, 장치 모드로 돌아가면 그 값대로 [장치 추가] 탭이 보여야 하기 때문이다.
    /// </summary>
    private bool _stepAddHiddenWithColumn;
    /// <summary>숨길 때 [스텝 추가] 탭이 [속성] 뒤에 있었는지. 다시 보일 때 이 순서로 놓는다.</summary>
    private bool _stepAddAfterInspector = true;
    /// <summary>[스텝 추가] 탭이 숨김에서 보이게 되었다(창 메뉴 등). 속성 열이 닫힌 스텝 모드이면 그 탭만 두지 않고 열 전체를 연다.</summary>
    private bool _stepAddShown;
    private bool _stepAddSyncQueued;
    private bool _syncingStepAddTab;

    private void InitializeEquipmentStepMode()
    {
        WorkspaceDockHost.PaneVisibilityChanged += OnStepColumnPaneVisibilityChanged;
        DataContextChanged += (_, args) =>
        {
            if (_stepModeNavigation is not null) _stepModeNavigation.PropertyChanged -= OnStepModeNavigationChanged;
            if (_stepModeEditor is not null) _stepModeEditor.PropertyChanged -= OnStepModeEditorChanged;
            var main = args.NewValue as MainViewModel;
            _stepModeNavigation = main?.Navigation;
            _stepModeEditor = main?.SequenceEditor;
            if (_stepModeNavigation is not null) _stepModeNavigation.PropertyChanged += OnStepModeNavigationChanged;
            if (_stepModeEditor is not null) _stepModeEditor.PropertyChanged += OnStepModeEditorChanged;
            _lastLinkedStepOrder = -1;
            UpdateEquipmentStepTab();
        };
    }

    private void OnStepModeNavigationChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ShellNavigationViewModel.IsEquipmentStepList)) UpdateEquipmentStepTab();
    }

    /// <summary>속성 열 둘째 탭의 제목과 누름 처리를 지금 모드에 맞춘다. 칸이 새로 만들어지면(단계 전환 · 기본 배치) 다시 건다.</summary>
    private void UpdateEquipmentStepTab()
    {
        var tab = WorkspaceDockHost.Manager.Layout?.Descendents().OfType<LayoutAnchorable>().FirstOrDefault(item => item.ContentId == "equipment.library");
        if (!ReferenceEquals(tab, _stepModeLibraryTab))
        {
            if (_stepModeLibraryTab is not null) _stepModeLibraryTab.IsSelectedChanged -= OnLibraryTabSelectedChanged;
            _stepModeLibraryTab = tab;
            if (tab is not null) tab.IsSelectedChanged += OnLibraryTabSelectedChanged;
        }
        if (tab is null) return;
        bool stepMode = _stepModeNavigation?.IsEquipmentStepList == true;
        var title = stepMode ? OpenVisionLab.OpenVisionLanguageService.T("V26Step.AddStep") : EquipmentLibraryTitle();
        if (tab.Title != title) tab.Title = title;
        // 모드를 바꾼 순간 라이브러리 탭이 앞이면 [속성]으로 돌려 둔다(창은 사용자가 탭을 누를 때만 연다).
        // 속성 열을 닫아 둔 채 스텝 모드로 오면 [속성]을 다시 열지 않는다. 남은 [스텝 추가] 탭은 아래 맞춤이 함께 숨긴다.
        if (stepMode && tab.IsSelected && WorkspaceDockHost.IsPaneVisible("equipment.inspector")) WorkspaceDockHost.ActivatePane("equipment.inspector");
        QueueStepAddTabSync();
    }

    private void OnLibraryTabSelectedChanged(object? sender, EventArgs e)
    {
        // 셸이 숨긴 [스텝 추가] 탭을 되돌리는 동안에는 그 탭이 잠깐 골라진다. 사용자가 고른 것이 아니므로 창을 열지 않는다.
        if (_syncingStepAddTab) return;
        // P2-07(2026-12-05): [속성] 탭을 숨기면(속성 열 닫기 명령 · 머리의 숨기기) AvalonDock이 남은 [스텝 추가] 탭을 스스로 고른다.
        // 그 선택에 창을 열면 닫은 속성 열이 다시 열리고 창이 뜬다. 사용자는 두 탭이 같은 묶음에 함께 보일 때만 탭을 고를 수 있으므로 그때만 연다.
        if (!IsStepAddTabPickable()) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            // 셸이 [속성] 탭을 다시 보일 때 잠깐 옆 탭이 골라졌다가 [속성]으로 돌아가는 경우는 여기 올 때 이미 선택이 풀려 있다.
            if (!IsStepAddTabPickable()) return;
            WorkspaceDockHost.ActivatePane("equipment.inspector");
            OpenVisionLab.Machine.Extensibility.MachineModules.Current.Get<ISequenceEditingShellModule>()?.ShowStepTemplateDialog(LeftToolRegionView.SequenceStepListHost);
        }));
    }

    private bool IsStepAddTabPickable() =>
        _stepModeNavigation?.IsEquipmentStepList == true && _stepModeLibraryTab is { IsSelected: true } library
        && WorkspaceDockHost.Manager.Layout?.Descendents().OfType<LayoutAnchorable>().FirstOrDefault(item => item.ContentId == "equipment.inspector") is { IsHidden: false } inspector
        && library.Parent is not null && ReferenceEquals(inspector.Parent, library.Parent);

    // ---- 스텝 모드의 속성 열 닫기(사용자 결정 2026-12-06): [속성]과 [스텝 추가]를 한 열로 함께 닫고 연다 ----
    // 닫는 길(ToggleInspectorCommand · Ctrl+Alt+B · 활동 막대 · 창 메뉴 · 탭 머리의 숨기기)은 모두 [속성] 칸의 표시 변경으로 모이므로 그 알림 하나에서 맞춘다.

    private void OnStepColumnPaneVisibilityChanged(object? sender, DockPaneVisibilityChangedEventArgs e)
    {
        if (_syncingStepAddTab || e.Id is not ("equipment.inspector" or "equipment.library")) return;
        if (e.Id == "equipment.library" && e.IsVisible) _stepAddShown = true;
        QueueStepAddTabSync();
    }

    private void QueueStepAddTabSync()
    {
        if (_stepAddSyncQueued) return;
        _stepAddSyncQueued = true;
        // 칸 표시 알림은 AvalonDock이 칸을 숨기거나 보이는 도중에 온다. 그 안에서 옆 칸을 바꾸지 않도록 지금 처리가 끝난 뒤, 그리기 전에 맞춘다.
        Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(SyncStepAddTabWithColumn));
    }

    private void SyncStepAddTabWithColumn()
    {
        _stepAddSyncQueued = false;
        var shown = _stepAddShown;
        _stepAddShown = false;
        if (_activeDockWorkspace != "equipment" || _changingDockWorkspace || _dockViewModel is not { } main
            || FindDockAnchorable("equipment.inspector") is not { } inspector || FindDockAnchorable("equipment.library") is not { } library) return;
        _syncingStepAddTab = true;
        try
        {
            if (main.Navigation.IsEquipmentStepList && inspector.IsHidden)
            {
                // [속성 | 스텝 추가] 열에 있는 탭만 함께 다룬다. 떼어 띄우거나 다른 묶음으로 옮긴 [스텝 추가]는 그대로 둔다.
                if (library.IsHidden || !IsInEquipmentPropsColumn(library)) return;
                if (shown)
                {
                    // 열이 닫힌 채 창 메뉴 등으로 [스텝 추가]만 다시 연 경우: 그 탭만 두면 라이브러리 내용이 [스텝 추가] 제목 아래 보이므로 열 전체를 연다.
                    _stepAddHiddenWithColumn = false;
                    WorkspaceDockHost.ActivatePane("equipment.inspector");
                    return;
                }
                _stepAddAfterInspector = library.Parent is not ILayoutGroup column || column.IndexOfChild(library) >= inspector.PreviousContainerIndex;
                _stepAddHiddenWithColumn = true;
                WorkspaceDockHost.SetPaneVisible("equipment.library", false);
                return;
            }
            // 속성 열을 다시 열었거나 장치 모드로 나갔다. 함께 숨긴 탭을 펼침 설정대로 되돌린다.
            if (!_stepAddHiddenWithColumn) return;
            _stepAddHiddenWithColumn = false;
            if (library.IsHidden && main.Navigation.IsEquipmentPaletteOpen) ShowStepAddTabBesideInspector(inspector, library);
        }
        finally { _syncingStepAddTab = false; }
    }

    /// <summary>
    /// 1. 장비 배치에 들어올 때 셸은 [속성]을 늘 다시 둔다(E02). 열과 함께 숨긴 [스텝 추가] 탭도 이때 되돌린다.
    /// 앱을 닫았다 열어 숨긴 표시를 잃었어도, 저장한 배치에서 숨은 탭이 펼침 설정은 열림이면 열과 함께 숨긴 탭이다
    /// (사용자가 탭을 직접 닫으면 SynchronizeNavigationWithDockPanes가 펼침 설정도 닫힘으로 남긴다).
    /// </summary>
    private void RestoreStepAddTabOnEquipmentEntry()
    {
        _stepAddHiddenWithColumn = false;
        if (_dockViewModel?.Navigation.IsEquipmentPaletteOpen != true
            || FindDockAnchorable("equipment.inspector") is not { IsHidden: false } inspector
            || FindDockAnchorable("equipment.library") is not { IsHidden: true } library) return;
        _syncingStepAddTab = true;
        try { ShowStepAddTabBesideInspector(inspector, library); }
        finally { _syncingStepAddTab = false; }
    }

    /// <summary>칸이 목록과 장면 사이의 [속성 | 장치 추가] 열 묶음(DockWorkspaceHost가 "host:Left@equipment.props:equipment.props"로 이름 붙인 묶음)에 붙어 있는지.</summary>
    private static bool IsInEquipmentPropsColumn(LayoutAnchorable item) =>
        item.Parent is LayoutAnchorablePane { Name: { } name } && name.EndsWith("@" + EquipmentPropsGroup + ":" + EquipmentPropsGroup, StringComparison.Ordinal);

    private void ShowStepAddTabBesideInspector(LayoutAnchorable inspector, LayoutAnchorable library)
    {
        // [속성]이 먼저 빠진 열에서 숨겼으므로 [스텝 추가]가 기억한 자리 번호는 [속성]이 없던 때의 번호다. 그대로 보이면 [속성] 앞에 서므로 [속성] 옆 번호로 고친다.
        if (!inspector.IsHidden && IsInEquipmentPropsColumn(inspector) && inspector.Parent is ILayoutGroup column)
            library.PreviousContainerIndex = column.IndexOfChild(inspector) + (_stepAddAfterInspector ? 1 : 0);
        _stepAddAfterInspector = true;
        WorkspaceDockHost.SetPaneVisible("equipment.library", true);
        // 보이게 한 탭이 앞에 온다. 스텝 모드의 [스텝 추가] 탭은 누르면 창을 열고 [속성]으로 돌아가므로 닫기 전에 앞에 있던 탭은 늘 [속성]이다.
        if (!inspector.IsHidden) WorkspaceDockHost.ActivatePane("equipment.inspector");
    }

    private void OnStepModeEditorChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SequenceEditorViewModel.SelectedStep) || sender is not SequenceEditorViewModel editor) return;
        var order = editor.SelectedStep?.Order ?? -1;
        var previous = _lastLinkedStepOrder;
        _lastLinkedStepOrder = order;
        if (_stepModeNavigation?.IsEquipmentStepList != true || order < 0 || previous < 0 || order == previous) return;
        if (!RightToolRegionView.IsVisible || OvlMotion.IsReduced) return;
        PlayInspectorEnter(order > previous ? 10 : -10);
    }
}
