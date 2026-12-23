using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace OpenVisionLab.MachineStudio.View.Scene;

public partial class SceneDocumentView : UserControl
{
    private IInputElement? _stationUnitReturnFocus;
    private UIElement? _lineMapReturnFocus;
    private ViewModel.MainViewModel? _main;
    private (int Scope, ViewModel.SimulationSceneView View)? _lineReturnView;

    // 시퀀스 편집 3D의 장치 누름은 고르기만 한다(사용자 결정 2026-12-05, 세 장면 통합). 예전 v24(9 · 11차)의 "장치 누름 → 스텝 추가 창" 경로는
    // SelectionRequested가 보조 키 선택에만 나와 실행되지 않았고, 통합 때 지웠다. 스텝 넣기 창은 장비 배치 장면 · 장비 목록 메뉴의 [스텝 넣기]가 연다(OpenStepInsert).

    public SceneDocumentView()
    {
        InitializeComponent();
        var results = ShellViews.Create("results.history") ?? new Results.SessionResultsView();
        results.SetBinding(DataContextProperty, new Binding(nameof(ViewModel.MainViewModel.RunHistory)));
        RunHistoryTab.Content = results;
        SimulationOverlayCards.SetBinding(Simulation.SimulationOverlayCardsView.ConditionsPaneVisibleProperty,
            new Binding(nameof(IsVisible)) { Source = SimulationConditionsEditor });
        SimulationOverlayCards.SetBinding(Simulation.SimulationOverlayCardsView.StepPaneVisibleProperty,
            new Binding(nameof(IsVisible)) { Source = SimulationStepStrip });
        _ = new SceneDrawableOverlay(EquipmentSceneCanvasHost, EquipmentSceneBackdrop, Scene3DPreviewViewport);
        SimulationStageDock.KeyDown += OnSimulationStageDockKeyDown;
        SizeChanged += (_, _) => UpdateSimulationDockLimit();
        // 장면 범례(SceneSimulationLegend, 장면 아래 두 카드 사이)도 이름표가 피할 요소다. 넣지 않으면 바닥판 앞 이름표(예: 유닛 이름)가 범례 밑에 가려졌다(2026-12-05).
        var viewerOverlays = new[] { "SimulationSummaryCard", "SimulationRecentCaptureCard", "SimulationSelectedDeviceCard",
            "SimulationProgressCard", "SimulationDeviceListCard" }
            .Select(SimulationOverlayCards.FindName).OfType<FrameworkElement>().Append(SceneSimulationLegend).ToArray();
        SceneViewport.SetSimulationLabelOverlays(viewerOverlays.Append(SimulationViewerTools).ToArray());
        Scene3DPreviewViewport.SimulationLabelOverlays = viewerOverlays;
        foreach (var viewport in new FrameworkElement[] { SceneViewport, Scene3DPreviewViewport })
        {
            viewport.AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler(OnSimulationViewportPointerDown), true);
            viewport.AddHandler(Mouse.PreviewMouseUpEvent, new MouseButtonEventHandler(OnSimulationViewportPointerUp), true);
            viewport.LostMouseCapture += OnSimulationViewportCaptureLost;
            viewport.MouseLeave += OnSimulationViewportMouseLeave;
        }
        foreach (var overlay in viewerOverlays)
        {
            overlay.SizeChanged += (_, _) => Scene3DPreviewViewport.RefreshSimulationLabels();
            overlay.IsVisibleChanged += (_, _) => Scene3DPreviewViewport.RefreshSimulationLabels();
        }
        if (SimulationOverlayCards.FindName("SimulationProgressCard") is FrameworkElement progress)
        {
            SceneViewport.SimulationProgressOverlay = progress;
            Scene3DPreviewViewport.SimulationProgressOverlay = progress;
            progress.SizeChanged += (_, _) =>
            {
                SceneViewport.RefreshSimulationGuide();
                Scene3DPreviewViewport.RefreshSimulationGuide();
            };
        }
        DataContextChanged += (_, _) => AttachSceneContext();
        PreviewKeyDown += OnRecorderKeyDown;
        PreviewKeyDown += OnSceneMenuKeyDown;
        // 도킹 칸에 붙는 뷰라 Loaded가 Unloaded 없이 두 번 올 수 있어 정적 이벤트에는 약한 전달자를 한 번만 건다(WeakStaticEventLease 참고).
        _outsideSceneLease = OpenVisionLab.MachineStudio.Behavior.WeakStaticEventLease.Create<SceneDocumentView, bool>(this,
            static handler => OpenVisionLab.MachineStudio.Behavior.LibraryDragBehavior.OutsideSceneChanged += handler,
            static handler => OpenVisionLab.MachineStudio.Behavior.LibraryDragBehavior.OutsideSceneChanged -= handler,
            static (view, outside) => view.OnLibraryDragOutsideSceneChanged(outside));
        Loaded += (_, _) => _outsideSceneLease.Attach();
        Unloaded += (_, _) => _outsideSceneLease.Detach();
        // Esc로 장면 전체화면에서 돌아온다(보기 안에 포커스가 있을 때).
        PreviewKeyDown += OnSceneFullscreenEscape;
        EquipmentSceneCanvasHost.PreviewKeyDown += OnSceneFullscreenEscape;
    }

    private void OnSceneFullscreenEscape(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || LineMapPanel.IsKeyboardFocusWithin || _main?.Navigation.ExitSceneFullscreenCommand is not { } exit || !exit.CanExecute(null)) return;
        exit.Execute(null);
        e.Handled = true;
    }

    private readonly OpenVisionLab.MachineStudio.Behavior.WeakStaticEventLease _outsideSceneLease;

    private void OnSimulationViewportPointerDown(object sender, MouseButtonEventArgs e)
    {
        if (SimulationOverlayCards.IsVisible) SimulationOverlayCards.SetScenePointerHeld(true);
    }

    private void OnSimulationViewportPointerUp(object sender, MouseButtonEventArgs e) => SimulationOverlayCards.SetScenePointerHeld(false);

    private void OnSimulationViewportCaptureLost(object sender, MouseEventArgs e) => SimulationOverlayCards.SetScenePointerHeld(false);

    private void OnSimulationViewportMouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement { IsMouseCaptureWithin: false }) SimulationOverlayCards.SetScenePointerHeld(false);
    }

    private void OnRecorderKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || _main is not { Navigation.IsEquipmentWorkspace: true } main) return;
        e.Handled = main._authoringTools?.TryReviewRecording(Window.GetWindow(this)) == true;
    }

    // spec5:758 라이브러리 끌기 중 장면 밖이면 "장면 위로 끌어 오세요"를 보인다. 장면 안으로 오면 끄고, 뷰포트가 좌표 안내(Scene.LibraryDrop.Guide)를 그린다.
    private void OnLibraryDragOutsideSceneChanged(bool outside)
    {
        LibraryDropOutsideGuideText.Text = OpenVisionLanguageService.T("Scene.LibraryDrop.Outside", "장면 위로 끌어 오세요", "Drag it over the scene");
        LibraryDropOutsideGuide.Visibility = outside ? Visibility.Visible : Visibility.Collapsed;
    }

    private Point? _sceneRightPress;

    private void OnSceneRightButtonDown(object sender, MouseButtonEventArgs e) => _sceneRightPress = e.GetPosition((IInputElement)sender);

    // 3D는 오른쪽 끌기가 회전이라, 끌지 않고 뗀 클릭만 메뉴로 본다. 이벤트는 처리 표시를 하지 않아 뷰포트의 마우스 해제 처리가 그대로 돈다.
    private void OnSceneRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_main?.Navigation.IsSimulationOverviewWorkspace == true) return;
        var press = _sceneRightPress;
        _sceneRightPress = null;
        var viewport = (FrameworkElement)sender;
        var point = e.GetPosition(viewport);
        if (press is not { } start || (point - start).Length > SystemParameters.MinimumHorizontalDragDistance) return;
        var item = viewport switch { MachineSceneViewport v2 => v2.ItemAt(point), MachineScene3DViewport v3 => v3.ItemAt(point), _ => null };
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => OpenSceneContextMenu(viewport, point, item)));
    }

    // Shift+F10 · 메뉴 키: 뷰포트에 포커스가 있을 때만(입력 칸 · 대화상자는 건드리지 않는다). 선택이 있으면 그 장치, 없으면 장면 가운데.
    private void OnSceneMenuKeyDown(object sender, KeyEventArgs e)
    {
        if (_main?.Navigation.IsSimulationOverviewWorkspace == true || e.Handled || e.Key != Key.Apps && !(e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift)) return;
        if (e.OriginalSource is not (MachineSceneViewport or MachineScene3DViewport) || e.OriginalSource is not FrameworkElement { IsVisible: true } viewport) return;
        var selected = _main?.Layout.SelectedItem;
        OpenSceneContextMenu(viewport, new Point(viewport.ActualWidth / 2, viewport.ActualHeight / 2), selected);
        e.Handled = true;
    }

    // 누른 장치가 선택 밖이면 먼저 선택한다(그룹 장치면 그룹 전체). 장치가 없으면 빈 곳 메뉴.
    private void OpenSceneContextMenu(FrameworkElement viewport, Point point, Model.LayoutItem? item)
    {
        if (_main is not { } main) return;
        if (item is not null) main.SelectDeviceForContextMenuCommand.Execute(item);
        var menu = new ContextMenu {
            PlacementTarget = viewport, Placement = System.Windows.Controls.Primitives.PlacementMode.RelativePoint, HorizontalOffset = point.X, VerticalOffset = point.Y };
        // 테마의 Ovl.ContextMenu가 있으면 글꼴까지 그 스타일을 따르고, 없을 때만 기존 글꼴 설정을 쓴다.
        if (TryFindResource("Ovl.ContextMenu") is Style menuStyle) menu.Style = menuStyle;
        else { menu.FontFamily = TryFindResource("Ovl.Font.Base") as FontFamily ?? new FontFamily("Segoe UI, Malgun Gothic"); menu.FontSize = 13; menu.FontWeight = FontWeights.Normal; }
        if (item is null) FillEmptyMenu(menu, main, viewport); else FillDeviceMenu(menu, main, viewport, item);
        menu.IsOpen = true;
    }

    // 편집 잠금(실행 중 등)이면 편집 항목을 끄고 이유를 툴팁으로 보인다. 명령에 묶인 항목은 CanExecute도 따로 본다.
    private static MenuItem MenuEntry(ViewModel.MainViewModel main, string header, string? gesture, ICommand? command, object? parameter = null, Action? click = null, bool enabled = true, bool edit = true)
    {
        var entry = new MenuItem { Header = header, InputGestureText = gesture ?? string.Empty, Command = command, CommandParameter = parameter, IsEnabled = enabled };
        if (click is not null) entry.Click += (_, _) => click();
        if (edit && !main.IsSceneEditable)
        {
            entry.IsEnabled = false;
            entry.ToolTip = OpenVisionLab.OpenVisionLanguageService.T("Shell.EditLockedToast");
            ToolTipService.SetShowOnDisabled(entry, true);
        }
        return entry;
    }

    private void FillDeviceMenu(ContextMenu menu, ViewModel.MainViewModel main, FrameworkElement viewport, Model.LayoutItem item)
    {
        var layout = main.Layout;
        var device = new ViewModel.EquipmentDeviceMenu(main, item);
        MenuItem Entry(string header, string? gesture, ICommand? command, object? parameter = null, Action? click = null, bool enabled = true, bool edit = true)
            => MenuEntry(main, header, gesture, command, parameter, click, enabled, edit);
        var items = menu.Items;
        // 여러 개를 골랐어도 우클릭한 맨 위 장치가 대상이며 머리글이 그 이름 · ID를 보인다(spec5:617).
        items.Add(Entry(device.RenameText, "F2", main.RenameDeviceCommand, item, enabled: layout.CanRenameDeviceMenu));
        items.Add(Entry(Tr("Seq.StepDuplicate"), "Ctrl+D", main.DuplicateLayoutSelectionCommand));
        items.Add(Entry(Tr("Shell.Delete"), "Delete", main.DeleteLayoutComponentCommand));
        items.Add(new Separator());
        items.Add(Entry(OpenVisionLab.OpenVisionLanguageService.Tr("그룹으로 묶기"), "Ctrl+G", main.CreateLayoutGroupCommand, enabled: layout.CanGroupMenu));
        items.Add(Entry(OpenVisionLab.OpenVisionLanguageService.Tr("그룹 풀기"), "Ctrl+Shift+G", main.UngroupLayoutSelectionCommand, enabled: layout.CanUngroupMenu));
        items.Add(Entry(OpenVisionLab.OpenVisionLanguageService.T("Layout.GroupRenameMenu", "그룹 이름 바꾸기…", "Rename group…"), null, null,
            click: () => Dialogs.TextInputDialog.RenameActiveLayoutGroup(main, this), enabled: layout.CanRenameGroupMenu));
        items.Add(Entry(device.SelectUnitText, null, main.SelectWholeUnitCommand, item.UnitId, edit: false));
        items.Add(new Separator());
        items.Add(Entry(Tr("R5N4.Move"), null, main.OpenBulkMoveEditorCommand));
        if (ModuleGate.IsLoaded("sequenceediting"))
            items.Add(Entry(OpenVisionLab.OpenVisionLanguageService.T("Layout.MenuInsertStep", "스텝 넣기", "Insert step"), null, null,
                click: () => OpenStepInsert(main, item), enabled: device.CanInsertStep));
        items.Add(Entry(Tr("Shell.Properties"), null, main.ShowDevicePropertiesCommand, item, edit: false));
        items.Add(Entry(FitText, "F", null, click: () => FitView(viewport), edit: false));
        AddUndoRedo(menu, main);
        // S1: 회전 스테이지 장치에만 맨 끝 항목. 막혀 있으면(실행 중 잠금 포함) 꺼지고 이유를 툴팁으로 보인다.
        if (device.RepickUnitId is { } unitId)
        {
            var reason = device.RepickDisabledReason;
            menu.Items.Add(new Separator());
            var repick = MenuEntry(main, Tr("S1K.Ng.Repick"), null, device.RepickCommand, unitId, enabled: reason is null, edit: false);
            if (reason is not null) { repick.ToolTip = reason; ToolTipService.SetShowOnDisabled(repick, true); }
            menu.Items.Add(repick);
        }
    }

    internal static Machine.Core.Sequences.SequenceDefinition? UnitSequenceOf(ViewModel.MainViewModel main, Model.LayoutItem item) =>
        ViewModel.EquipmentOutlineViewModel.UnitSequenceOf(main, item);

    // R6d 5·8: 여러 개 · 그룹을 골라도 우클릭한 장치 기준. 그 장치 유닛의 시퀀스를 고른 뒤 창을 연다(기본 위치 = 그 장치를 쓰는 마지막 스텝).
    /// <param name="afterSelectedStep">참이면 고른 스텝(같은 유닛 시퀀스일 때) 뒤에 넣는다(시안 v24 3D 장치 누름).</param>
    internal void OpenStepInsert(ViewModel.MainViewModel main, Model.LayoutItem item, bool afterSelectedStep = false)
    {
        if (Window.GetWindow(this) is not { } owner) return;
        var model = ViewModel.SequenceStepInsertPopupViewModel.ForDevice(main, item, afterSelectedStep);
        if (model is not null)
            OpenVisionLab.Machine.Extensibility.MachineModules.Current.Get<ISequenceEditingShellModule>()?.OpenStepInsert(owner, model);
    }

    private void FillEmptyMenu(ContextMenu menu, ViewModel.MainViewModel main, FrameworkElement viewport)
    {
        MenuItem Entry(string header, string? gesture, ICommand? command, object? parameter = null, Action? click = null, bool enabled = true, bool edit = true)
            => MenuEntry(main, header, gesture, command, parameter, click, enabled, edit);
        var items = menu.Items;
        items.Add(Entry(OpenVisionLab.OpenVisionLanguageService.T("Layout.MenuAddDevice", "장치 추가…", "Add device…"), "Insert", main.OpenEquipmentComponentLibraryDialogCommand, edit: false));
        items.Add(Entry(OpenVisionLab.OpenVisionLanguageService.Tr("모두 선택"), "Ctrl+A", main.Layout.SelectAllCommand, edit: false));
        items.Add(Entry(OpenVisionLab.OpenVisionLanguageService.Tr("선택 해제"), "Esc", main.Layout.ClearSelectionCommand, enabled: main.Layout.HasSelection, edit: false));
        if (main.Layout.UnitOverviewItems.Count > 0) items.Add(new Separator());
        foreach (var unit in main.Layout.UnitOverviewItems)
        {
            var text = string.Format(CultureInfo.CurrentCulture, OpenVisionLab.OpenVisionLanguageService.T("R5N4.SelectUnit"), unit.UnitName);
            items.Add(Entry(text, null, main.SelectWholeUnitCommand, unit.UnitId, edit: false));
        }
        items.Add(new Separator());
        items.Add(Entry(FitText, "F", null, click: () => FitView(viewport), edit: false));
        items.Add(Entry(OpenVisionLab.OpenVisionLanguageService.Tr("기본 보기"), "Home", null, click: ResetEquipmentView, edit: false));
        AddUndoRedo(menu, main);
    }

    private static void AddUndoRedo(ContextMenu menu, ViewModel.MainViewModel main)
    {
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuEntry(main, OpenVisionLab.OpenVisionLanguageService.Tr("실행 취소"), "Ctrl+Z", main.UndoLayoutEditCommand, edit: false));
        menu.Items.Add(MenuEntry(main, OpenVisionLab.OpenVisionLanguageService.T("Edit.RedoAgain"), "Ctrl+Y · Ctrl+Shift+Z", main.RedoLayoutEditCommand, edit: false));
    }

    private static string Tr(string key) => OpenVisionLab.OpenVisionLanguageService.T(key);

    private static string FitText => OpenVisionLab.OpenVisionLanguageService.T("Layout.MenuFitView", "맞춤 보기", "Fit view");

    // F는 선택 장치에 맞추고, 선택이 없으면 전체 장비에 맞춘다.
    private static void FitView(FrameworkElement viewport)
    {
        if (viewport is MachineScene3DViewport v3) v3.FitEquipmentCamera(selectionOnly: true);
        else if (viewport is MachineSceneViewport v2) v2.FitSelection();
    }

    // 창 전역 F(ShellKeyboardCommandBehavior): 켜진 뷰포트만 맞춘다.
    internal bool FitSelectionOrAll()
    {
        if (!IsVisible) return false;
        if (Scene3DPreviewViewport.IsVisible)
        {
            if (_main?.Navigation.IsSimulationOverviewWorkspace == true) Scene3DPreviewViewport.FitSimulationCamera(selectionOnly: true);
            else Scene3DPreviewViewport.FitEquipmentCamera(selectionOnly: true);
        }
        else SceneViewport.FitSelection();
        return true;
    }

    private void AttachSceneContext()
    {
        if (_main is not null)
        {
            _main.Navigation.PropertyChanged -= OnDockNavigationChanged;
            _main.EquipmentStepTargetLocated -= OnEquipmentStepTargetLocated;
            _main.CheckDeviceLocationRequested -= OnCheckDeviceLocationRequested;
            PropertyChangedEventManager.RemoveHandler(_main.Layout, OnLineAlignmentChanged, nameof(ViewModel.MachineLayoutViewModel.IsLineAlignmentActive));
        }
        _lineReturnView = null;
        _main = DataContext as ViewModel.MainViewModel;
        if (_main is not null)
        {
            _main.Navigation.PropertyChanged += OnDockNavigationChanged;
            _main.EquipmentStepTargetLocated += OnEquipmentStepTargetLocated;
            _main.CheckDeviceLocationRequested += OnCheckDeviceLocationRequested;
            PropertyChangedEventManager.AddHandler(_main.Layout, OnLineAlignmentChanged, nameof(ViewModel.MachineLayoutViewModel.IsLineAlignmentActive));
        }
        UpdateSimulationDockLimit();
    }

    private void OnCheckDeviceLocationRequested(object? sender, EventArgs e)
    {
        if (_main?.Layout.SelectedItem is not { } target) return;
        AfterSceneScope(() =>
        {
            if (IsVisible && _main is { Navigation.IsEquipmentWorkspace: true } main && ReferenceEquals(main, sender)
                && main.Layout.SelectedItem == target) OnSimulationLocateRequested(sender, e);
        });
    }

    private void OnEquipmentStepTargetLocated(object? sender, EventArgs e)
    {
        if (_main?.Layout.SelectedItem is not { } target) return;
        AfterSceneScope(() =>
        {
            if (_main is not { Navigation.IsEquipmentWorkspace: true } main || !ReferenceEquals(main, sender) || main.Layout.SelectedItem != target) return;
            FrameworkElement viewport = Scene3DPreviewViewport.IsVisible ? Scene3DPreviewViewport : SceneViewport;
            if (viewport.IsVisible && ((IMachineSceneView)viewport).GetRenderedItemBounds(target.Id) is { } bounds &&
                !new Rect(viewport.RenderSize).IntersectsWith(bounds)) FitSelectionOrAll();
        });
    }

    private void OnDockNavigationChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ViewModel.ShellNavigationViewModel.IsSimulationOverviewWorkspace)
            && _main is { Navigation.IsSimulationOverviewWorkspace: false } main) main.Layout.ViewOptions.ClearLocateOrigin();
        if (e.PropertyName == nameof(ViewModel.ShellNavigationViewModel.IsSimulationDiagnosticsDockedRight))
            UpdateSimulationDockLimit();
    }

    private void UpdateSimulationDockLimit()
    {
        if (SimulationStageDock.Parent != SceneWorkspaceLayout) return;
        SimulationStageDock.MaxHeight = _main?.Navigation.IsSimulationDiagnosticsDockedRight == true
            ? double.PositiveInfinity
            : Math.Max(0, ActualHeight - SceneWorkspaceLayout.RowDefinitions[1].MinHeight - 120);
    }

    private void OnSimulationZoomClick(object sender, RoutedEventArgs e)
    {
        var delta = ReferenceEquals(sender, SimulationZoomIn) ? 120 : -120;
        if (Scene3DPreviewViewport.IsVisible) Scene3DPreviewViewport.ZoomBy(delta);
        else SceneViewport.ZoomAtCenter(delta);
    }

    private void OnSimulationFitClick(object sender, RoutedEventArgs e)
    {
        _main?.Layout.ViewOptions.ClearLocateOrigin();
        if (Scene3DPreviewViewport.IsVisible) Scene3DPreviewViewport.FitSimulationCamera();
        else SceneViewport.FitToLayout();
    }

    private void OnSimulationLocateClick(object sender, RoutedEventArgs e)
    {
        if (_main is not { Navigation.IsSimulationOverviewWorkspace: true } main) return;
        main.Layout.ViewOptions.LocateOrReturn(() =>
        {
            var previous = CaptureSceneView();
            if (!CenterSelection()) return null;
            SceneViewport.SetCurrentValue(MachineSceneViewport.IsFollowingProperty, false);
            SceneViewport.SetCurrentValue(MachineSceneViewport.IsSelectionFollowingProperty, false);
            return previous;
        }, RestoreSceneView);
    }

    private void OnLineAlignmentChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_main is not { } main || !ReferenceEquals(sender, main.Layout)) return;
        var layout = main.Layout;
        var scope = layout.ViewOptions.SimulationViewScopeVersion;
        if (layout.IsLineAlignmentActive)
        {
            _lineReturnView = layout.ReturnsTo3D && IsVisible ? (scope, CaptureSceneView()) : null;
            return;
        }

        var saved = _lineReturnView;
        _lineReturnView = null;
        if (saved is not { } origin) return;
        AfterSceneScope(() =>
        {
            if (ReferenceEquals(_main, main) && main.Navigation.IsEquipmentWorkspace && layout.IsObliqueView
                && !layout.IsLineAlignmentActive && origin.Scope == layout.ViewOptions.SimulationViewScopeVersion)
                RestoreSceneView(origin.View);
        });
    }

    private ViewModel.SimulationSceneView CaptureSceneView()
    {
        if (!Scene3DPreviewViewport.IsVisible)
        {
            var (scale, offset) = SceneViewport.GetSimulationView();
            return new(scale, offset);
        }
        var (zoom, pan) = Scene3DPreviewViewport.GetSimulationView();
        var (yaw, pitch, distance, x, y, z) = Scene3DPreviewViewport.GetCameraView();
        return new(zoom, pan, (yaw, pitch, distance, x, y, z, Scene3DPreviewViewport.HasMovedCamera));
    }

    private void RestoreSceneView(ViewModel.SimulationSceneView view)
    {
        if (Scene3DPreviewViewport.IsVisible && view.Camera is { } camera)
            Scene3DPreviewViewport.SetCameraView(camera.Yaw, camera.Pitch, camera.Distance, camera.X, camera.Y, camera.Z, camera.Moved);
        else if (Scene3DPreviewViewport.IsVisible)
            Scene3DPreviewViewport.SetSimulationView(view.Zoom, view.Pan);
        else
            SceneViewport.SetSimulationView(view.Zoom, view.Pan);
    }

    private void OnSimulationViewClick(object sender, RoutedEventArgs e)
    {
        if (_main is not { Navigation.IsSimulationOverviewWorkspace: true } main) return;
        var layout = main.Layout;
        var oblique = ReferenceEquals(sender, SimulationOblique);
        if (oblique == layout.IsObliqueView) return;
        var next = layout.ViewOptions.SwitchSimulationView(layout.IsObliqueView, CaptureSceneView());
        var scopeVersion = layout.ViewOptions.SimulationViewScopeVersion;
        (oblique ? layout.ShowScene3DPreviewCommand : layout.ShowTopViewCommand).Execute(null);
        AfterSceneScope(() =>
        {
            if (!ReferenceEquals(_main, main) || !main.Navigation.IsSimulationOverviewWorkspace || oblique != layout.IsObliqueView
                || scopeVersion != layout.ViewOptions.SimulationViewScopeVersion) return;
            RestoreSceneView(next);
        });
    }

    private void OnSimulationStagesMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var steps = (ScrollViewer)sender;
        if (steps.ScrollableWidth <= 0) return;
        steps.ScrollToHorizontalOffset(steps.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    // 시각 QA E-11(2026-12-05): 공정 라인 유닛 칩 줄은 스크롤 막대를 숨겼으므로, 칩이 더 있는 쪽 끝 24 px를 투명하게 흐려 이어진다는 것을 보인다.
    // 끝까지 넘겼거나 넘치지 않으면 그쪽은 흐리지 않는다. 마스크는 화면 그리기에만 쓰며 누르기 영역은 바꾸지 않는다.
    private void OnEquipmentUnitsScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (sender is not ScrollViewer scroll) return;
        bool before = scroll.HorizontalOffset > 0.5;
        bool after = scroll.ScrollableWidth - scroll.HorizontalOffset > 0.5;
        if (!before && !after || scroll.ActualWidth <= 0)
        {
            if (scroll.OpacityMask is not null) scroll.OpacityMask = null;
            return;
        }
        double fade = Math.Min(0.25, 24 / scroll.ActualWidth);
        var mask = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        mask.GradientStops.Add(new GradientStop(before ? Colors.Transparent : Colors.Black, 0));
        mask.GradientStops.Add(new GradientStop(Colors.Black, fade));
        mask.GradientStops.Add(new GradientStop(Colors.Black, 1 - fade));
        mask.GradientStops.Add(new GradientStop(after ? Colors.Transparent : Colors.Black, 1));
        mask.Freeze();
        scroll.OpacityMask = mask;
    }

    private void OpenStepHeightEditor(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ViewModel.MainViewModel model) return;
        SimulationStepHeightInput.Text = model.Navigation.SimulationStepListHeight.ToString(CultureInfo.CurrentCulture);
        SimulationStepHeightError.Visibility = Visibility.Collapsed;
        SimulationStepHeightEditor.Visibility = Visibility.Visible;
        SimulationStepHeightInput.Focus();
        SimulationStepHeightInput.SelectAll();
    }

    private void ApplyStepHeight(object sender, RoutedEventArgs e)
    {
        if (_main?.Navigation.TryApplySimulationStepListHeight(SimulationStepHeightInput.Text) == true)
        {
            CancelStepHeight(sender, e);
            return;
        }
        SimulationStepHeightError.Visibility = Visibility.Visible;
        SimulationStepHeightInput.Focus();
        SimulationStepHeightInput.SelectAll();
    }

    private void CancelStepHeight(object sender, RoutedEventArgs e)
    {
        SimulationStepHeightEditor.Visibility = Visibility.Collapsed;
        SimulationStepHeightButton.Focus();
    }

    private void OnStepHeightEditorKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) CancelStepHeight(sender, e);
        else if (e.Key == Key.Enter && e.OriginalSource == SimulationStepHeightInput) ApplyStepHeight(sender, e);
        else return;
        e.Handled = true;
    }

    private void OnStepListVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false && SimulationStepHeightEditor is not null)
            SimulationStepHeightEditor.Visibility = Visibility.Collapsed;
    }

    private void OnSimulationStageDockKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.Escape ||
            _main?.Navigation.CloseSimulationStepListCommand is not { } close || !close.CanExecute(null) ||
            e.OriginalSource is not DependencyObject source) return;
        // [단계 목록] 단추는 진행 카드 머리에 있다(사용자 결정 2026-12-05). Esc는 아래 단계 목록만 닫고 오른쪽 장치 칸은 그대로 둔다.
        var toggle = SimulationOverlayCards.SimulationStepListToggle;
        if (source != toggle && source != SceneViewport &&
            source != Scene3DPreviewViewport && !SimulationStageDock.IsAncestorOf(source)) return;

        close.Execute(null);
        toggle.Focus();
        e.Handled = true;
    }

    // 켜진 뷰포트(3D 미리보기가 보이면 3D, 아니면 2D)만 시점을 옮긴다.
    private void OnSimulationLocateRequested(object? sender, EventArgs e) => CenterSelection();

    private bool CenterSelection() => Scene3DPreviewViewport.IsVisible
        ? Scene3DPreviewViewport.CenterOnSelection() : SceneViewport.CenterOnSelection();

    // 시안 [기본 보기 (Home)]: 뷰포트의 Home 키와 같은 카메라 초기화. 켜진 뷰포트만 옮긴다.
    private void OnHomeViewClick(object sender, RoutedEventArgs e) => ResetEquipmentView();

    internal void ResetEquipmentView()
    {
        if (_main is { Navigation.IsEquipmentWorkspace: true } main)
        {
            main.Layout.ShowObliqueViewCommand.Execute(null);
            if (main.Layout.IsScene3DPreview)
            {
                Scene3DPreviewViewport.ResetCamera();
                return;
            }
        }
        SceneViewport.ResetCamera();
    }

    // 시안 r66FocusActiveUnit3D [3D 포커스 맞춤]: 공정 라인에서 고른 유닛 장치에 맞춘다(평면도면 그 유닛 범위 전체 맞춤).
    private void OnFocusActiveUnitClick(object sender, RoutedEventArgs e)
    {
        if (_main?.Layout.ActiveUnitId is { } unitId) FitUnit(unitId);
    }

    private void FitUnit(string unitId)
    {
        if (Scene3DPreviewViewport.IsVisible)
        {
            if (!Scene3DPreviewViewport.FitEquipmentCameraToUnit(unitId)) Scene3DPreviewViewport.FitEquipmentCamera(selectionOnly: false);
        }
        else SceneViewport.FitToLayout();
    }

    // [보기 설정]을 열 때 유닛 목록·기억 여부를 다시 읽고, 지난번 안내는 지운다.
    private void OnSceneViewOptionsOpened(object sender, RoutedEventArgs e)
    {
        if (_main is null) return;
        _main.Layout.ViewOptions.OpenCommand.Execute(null);
        _suppressViewPreset = true;
        SceneViewPresetComboBox.SelectedIndex = 0;
        _suppressViewPreset = false;
        // 키보드 사용자가 바로 항목을 고르고 Esc로 닫을 수 있게 첫 항목으로 포커스를 옮긴다.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => SceneViewPresetComboBox.Focus()));
    }

    private bool _suppressViewPreset;

    // Esc로 [보기 설정]을 닫고 단추로 포커스를 돌린다. 목록이 펼쳐져 있으면 목록이 먼저 Esc를 받는다.
    private void OnSceneViewOptionsKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || SceneViewPresetComboBox.IsDropDownOpen) return;
        SceneViewOptionsButton.IsChecked = false;
        SceneViewOptionsButton.Focus();
        e.Handled = true;
    }

    // [시점 이동]: 고른 항목을 적용한 뒤 목록은 다시 [시점 선택]으로 돌린다(같은 항목을 다시 고를 수 있게).
    private void OnSceneViewPresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressViewPreset || _main is not { } main || SceneViewPresetComboBox.SelectedItem is not ViewModel.SceneViewPresetOption option || option.Kind.Length == 0) return;
        _suppressViewPreset = true;
        SceneViewPresetComboBox.SelectedIndex = 0;
        _suppressViewPreset = false;
        var bookmark = main.Layout.ViewOptions.ApplyPreset(option, main.ShowEquipmentOverviewCommand, main.ShowEquipmentUnitCommand);
        if (bookmark is not null) ApplyBookmark(bookmark);
        else if (option.UnitId is { } unitId) AfterSceneScope(() => FitUnit(unitId));
        else if (option.Kind == "all")
            AfterSceneScope(() => { if (Scene3DPreviewViewport.IsVisible) Scene3DPreviewViewport.FitEquipmentCamera(selectionOnly: false); else SceneViewport.FitToLayout(); });
    }

    // 범위 변경은 바인딩을 거쳐 뷰포트가 다시 맞추므로, 그 뒤에 시점을 옮긴다.
    private void AfterSceneScope(Action action) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded, action);

    private void OnSceneRememberViewClick(object sender, RoutedEventArgs e)
    {
        if (_main is { } main && CaptureWorkspaceView() is { } bookmark)
            main.Layout.ViewOptions.RememberCommand.Execute(bookmark);
    }

    internal ViewModel.SceneViewBookmark? CaptureWorkspaceView()
    {
        if (_main is not { } main || !IsVisible) return null;
        var oblique = main.Layout.IsObliqueView;
        ViewModel.SceneViewBookmark bookmark;
        if (Scene3DPreviewViewport.IsVisible)
        {
            var (yaw, pitch, distance, x, y, z) = Scene3DPreviewViewport.GetCameraView();
            bookmark = new(oblique, yaw, pitch, distance, x, y, z, 1, 0, 0, string.Empty);
        }
        else
        {
            var (zoom, pan) = SceneViewport.GetSimulationView();
            bookmark = new(oblique, 0, 0, 0, 0, 0, 0, zoom, pan.X, pan.Y, string.Empty);
        }

        return bookmark;
    }

    // 기억할 때의 보기(3D · 평면도)로 돌린 뒤, 켜진 뷰포트에 값을 쓴다. 3D 값이 없는 기억(평면도에서 기억)을 3D에서 쓰면 배율·이동만 쓴다.
    internal void ApplyBookmark(ViewModel.SceneViewBookmark bookmark, Func<bool>? isCurrent = null)
    {
        AfterSceneScope(() =>
        {
            if (isCurrent?.Invoke() == false) return;
            if (Scene3DPreviewViewport.IsVisible && bookmark.Distance > 0)
                Scene3DPreviewViewport.SetCameraView(bookmark.Yaw, bookmark.Pitch, bookmark.Distance, bookmark.TargetX, bookmark.TargetY, bookmark.TargetZ);
            else if (!Scene3DPreviewViewport.IsVisible)
                SceneViewport.SetSimulationView(bookmark.Zoom, new Vector(bookmark.PanX, bookmark.PanY));
        });
    }

    // [보기 초기화]: 이름·I/O 태그·범위 표시를 기본값으로, 시점은 [기본 보기]와 같게 되돌린다. 기억한 공정 시점은 지우지 않는다.
    private void OnSceneViewDefaultsClick(object sender, RoutedEventArgs e)
    {
        if (_main is null) return;
        _main.Layout.ViewOptions.ResetDisplayDefaultsCommand.Execute(null);
        ResetEquipmentView();
    }

    // "…" 메뉴의 도구 항목은 장비 배치에서 가린 기존 단추(이름 · 동작 그대로)를 대신 누른다.
    private void OnMenuSelectToolClick(object sender, RoutedEventArgs e) => EquipmentSelectionToolButton.IsChecked = true;

    private void OnMenuMoveToolClick(object sender, RoutedEventArgs e) => EquipmentMoveToolButton.IsChecked = true;

    private void OnMenuZoomOutClick(object sender, RoutedEventArgs e) => SceneZoomOutButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, SceneZoomOutButton));

    private void OnMenuZoomInClick(object sender, RoutedEventArgs e) => SceneZoomInButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, SceneZoomInButton));

    private void StationUnitEditor_OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        var opening = e.NewValue is true;
        if (opening) _stationUnitReturnFocus = Keyboard.FocusedElement;
        var target = opening ? StationUnitNameTextBox : _stationUnitReturnFocus;
        if (!opening) _stationUnitReturnFocus = null;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (IsVisible && StationUnitEditorOverlay.IsVisible == opening
                && target is UIElement { IsVisible: true, IsEnabled: true } element)
            {
                element.Focus();
            }
        }));
    }

    private void LineMapPanel_OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        var opening = e.NewValue is true;
        if (opening) _lineMapReturnFocus = Keyboard.FocusedElement as UIElement;
        var previous = _lineMapReturnFocus;
        if (!opening) _lineMapReturnFocus = null;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (!IsVisible || LineMapPanel.IsVisible != opening || _main?.Navigation.IsEquipmentWorkspace != true) return;
            if (opening) LineMap.Focus();
            else if (_main.Layout.IsLineMapOpen) return;
            else if (previous is { IsVisible: true, IsEnabled: true } && previous.Focus()) return;
            else if (LargeOverviewScrollViewer.IsVisible) LargeOverviewScrollViewer.Focus();
            else if (Scene3DPreviewViewport.IsVisible) Scene3DPreviewViewport.Focus();
            else SceneViewport.Focus();
        }));
    }

    private void LargeOverviewScrollViewer_OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && sender is ScrollViewer scrollViewer)
        {
            scrollViewer.ScrollToTop();
            Dispatcher.InvokeAsync(() =>
            {
                if (scrollViewer.IsVisible && _main?.Layout is { IsLargeOverview: true, IsScene3DPreview: true }
                    && Window.GetWindow(scrollViewer) is { IsActive: true })
                    Scene3DPreviewViewport.PrepareUnitView();
            }, DispatcherPriority.ApplicationIdle);
        }
    }
}
