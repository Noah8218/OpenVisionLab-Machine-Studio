using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using OpenVisionLab.MachineStudio.View.Scene;
using OpenVisionLab.MachineStudio.ViewModel;
using OpenVisionLab.Wpf.Docking;

namespace OpenVisionLab.MachineStudio.View.Shell;

/// <summary>Transfers existing workspace tools to the shell's single docking manager.</summary>
internal static class StudioWorkspaceDockPanes
{
    // 앱 시작 중에는 비전 화면을 늦게 만들 수 있으므로(SimulationIntegrationWorkspaceView) 꺼낼 때 만들어 둔다.
    internal static Mmi.MmiOperatorLayoutView InspectionView(SceneDocumentView scene) =>
        ((Simulation.SimulationIntegrationWorkspaceView)scene.FindName("InspectionWorkspaceView")).EnsureContent();
    private static readonly ConditionalWeakTable<FrameworkElement, Dictionary<string, IReadOnlyList<DockPane>>> Workspaces = new();

    public static IReadOnlyList<DockPane> Collect(FrameworkElement shellContentRoot, string workspaceId)
    {
        if (shellContentRoot is not SceneDocumentView scene) return Array.Empty<DockPane>();
        var workspaces = Workspaces.GetOrCreateValue(scene);
        if (workspaces.TryGetValue(workspaceId, out var cached)) return cached;
        var navigation = (scene.DataContext as MainViewModel)?.Navigation;
        IReadOnlyList<DockPane> panes = workspaceId switch
        {
            "simulation" => Simulation(scene, navigation),
            "sequence" => SequencePanes(scene),
            "inspection" => Inspection(scene, navigation),
            "experiment" => Experiment(scene, navigation),
            "results" => Results(scene),
            _ => Array.Empty<DockPane>()
        };
        // 0-f: 모듈이 이 작업 영역에 더한 칸. 모듈이 없으면(공개판) 아무것도 더하지 않는다.
        if (scene.DataContext is MainViewModel main)
            panes = [.. panes, .. ModulePanes(workspaceId, main.StudioHost,
                OpenVisionLab.Machine.Extensibility.MachineModules.Current.GetAll<OpenVisionLab.MachineStudio.Extensibility.IStudioPaneContribution>())];
        workspaces.Add(workspaceId, panes);
        return panes;
    }

    /// <summary>
    /// 기여의 DefaultPlacement("작업 영역.쪽")가 이 작업 영역인 칸만 만든다. 쪽은 left · right · bottom, 모르면 만들지 않는다.
    /// 모듈 칸은 처음에 열어 두고, 닫으면 셸의 배치 저장이 그 상태를 기억한다.
    /// </summary>
    internal static IReadOnlyList<DockPane> ModulePanes(string workspaceId, OpenVisionLab.MachineStudio.Extensibility.IStudioHost host,
        IEnumerable<OpenVisionLab.MachineStudio.Extensibility.IStudioPaneContribution> contributions)
    {
        var panes = new List<DockPane>();
        foreach (var contribution in contributions)
        {
            var parts = contribution.DefaultPlacement.Split('.');
            if (parts.Length != 2 || !string.Equals(parts[0], workspaceId, StringComparison.Ordinal)) continue;
            DockSide? side = parts[1] switch { "left" => DockSide.Left, "right" => DockSide.Right, "bottom" => DockSide.Bottom, _ => null };
            if (side is null || string.IsNullOrWhiteSpace(contribution.Id)) continue;
            panes.Add(new DockPane(contribution.Id, OpenVisionLab.OpenVisionLanguageService.T(contribution.TitleKey),
                contribution.CreateView(host), Side: side.Value));
        }
        return panes;
    }

    private static IReadOnlyList<DockPane> Simulation(SceneDocumentView scene, ShellNavigationViewModel? navigation)
    {
        var stages = (Grid)scene.FindName("SimulationStageDock");
        var sidebar = (Grid)scene.FindName("SimulationSidebarHost");
        // The shell owns tool visibility now; a previous workspace's inspector state cannot hide this tool.
        ((Border)scene.FindName("SimulationSidebarTools")).Style = null;
        ((Simulation.SimulationObservationView)scene.FindName("SimulationUnitActivities")).IsSidebar = true;
        var devices = Take(scene, scene, sidebar);
        var steps = Take(scene, scene, stages);
        var history = ShellViews.Create("simulation.condition-history");
        history?.SetBinding(FrameworkElement.DataContextProperty, new Binding("DataContext.RunHistory") { Source = scene });
        stages.ColumnDefinitions[1].Width = new GridLength(0);
        stages.RowDefinitions[0].Height = new GridLength(1, GridUnitType.Star);
        stages.RowDefinitions[1].Height = new GridLength(0);
        stages.MaxHeight = double.PositiveInfinity;
        // 사용자 결정 2026-12-05: 시뮬레이션은 장면과 위 카드 셋에 집중한다. 두 칸은 기본으로 닫혀 있고 따로 연다
        // (아래 [단계 목록]은 진행 카드의 [단계 목록], 오른쪽 장치 칸은 보기·창 → 작업 패널).
        var panes = new List<DockPane>
        {
            new DockPane("simulation.steps", GetTitle("simulation.steps")!, steps, Side: DockSide.Bottom,
                Size: navigation?.SimulationStepListHeight ?? 220, IsVisible: navigation?.IsSimulationStepListOpen ?? false),
            new DockPane("simulation.devices", GetTitle("simulation.devices")!, devices, Side: DockSide.Right,
                Size: 360, IsVisible: navigation?.IsSimulationDevicesOpen ?? false)
        };
        if (history is not null)
            panes.Add(new DockPane("simulation.condition-history", GetTitle("simulation.condition-history")!, history, Side: DockSide.Bottom,
                Size: 310, IsVisible: navigation?.IsSimulationConditionHistoryOpen ?? false));
        return panes;
    }

    /// <summary>
    /// 시안 v24(12 · 13차, 사용자 결정 2026-12-04 "시퀀스 쪽은 이런 배치로 가자"): 2. 시퀀스 편집의 칸 네 개.
    /// 기본 배치는 왼쪽 위 3D · 왼쪽 아래 장치별 트랙(목록과 다른 안쪽 열) · 오른쪽 [흐름도 | 스텝 표](문서 탭)다.
    /// 그다음은 사용자가 탭을 끌어 붙이거나 경계를 끌어 바꾸고, 배치는 단계별 도킹 배치로 저장된다.
    /// 흐름도는 문서(<c>sequence.document</c>)에 남은 편집기이고, 스텝 표는 같은 편집기를 표만 보이게 하나 더 만든다.
    /// </summary>
    private static IReadOnlyList<DockPane> SequencePanes(SceneDocumentView scene)
    {
        if (OpenVisionLab.Machine.Extensibility.MachineModules.Current.Get<ISequenceEditingShellModule>() is not { } sequenceEditing
            || ((ModuleSlot)scene.FindName("SequenceWorkspaceSlot")).Content is not ISequenceWorkspaceView workspace || workspace.Flow is not { } flow)
            return Array.Empty<DockPane>();
        var grid = workspace.Root;
        // 3D 표면의 이름(SequenceSceneViewport 등)은 모듈 화면의 이름 범위에 있으므로 그 화면을 이름 주인으로 넘긴다.
        var scenePane = Take(scene, (FrameworkElement)workspace, workspace.Surface);
        // 미니 3D가 칸으로 빠진 자리: 3D 행 · 분할선을 접고 흐름도가 남은 높이를 모두 쓴다.
        for (int row = 1; row <= 3; row++)
        {
            grid.RowDefinitions[row].Style = null;
            grid.RowDefinitions[row].MinHeight = 0;
            grid.RowDefinitions[row].Height = row == 3 ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        }
        workspace.Splitter.Visibility = Visibility.Collapsed;
        var (table, tracks) = sequenceEditing.CreateDockParts(flow, scene);
        return new[]
        {
            new DockPane("sequence.table", GetTitle("sequence.table")!, table, DockPaneKind.Document, CanClose: false),
            new DockPane("sequence.scene", GetTitle("sequence.scene")!, scenePane, Side: DockSide.Left, Size: SequenceColumnWidth,
                Group: "sequence.scene", Column: "sequence", Weight: 1.08),
            new DockPane("sequence.tracks", GetTitle("sequence.tracks")!, tracks, Side: DockSide.Left, Size: SequenceColumnWidth,
                Group: "sequence.tracks", Column: "sequence", Weight: 1)
        };
    }

    /// <summary>시안 v24 기본 배치에서 왼쪽 열(3D · 트랙) 폭. 1440 창에서 흐름도와 약 46 : 54.</summary>
    internal const double SequenceColumnWidth = 620;

    private static IReadOnlyList<DockPane> Inspection(SceneDocumentView scene, ShellNavigationViewModel? navigation)
    {
        var mmi = InspectionView(scene);
        var panel = (Grid)mmi.FindName("MmiInspectionSetupPanel");
        var properties = Take(scene, mmi, panel);
        var column = (ColumnDefinition)mmi.FindName("MmiInspectionSetupColumn");
        column.Style = null;
        column.MinWidth = 0;
        column.Width = new GridLength(0);
        // 시안 v24 V03 · V04 · V05: 오른쪽 속성 열은 위 [이미지·판정 조정 | 검사 프로그램 연동], 아래 카메라 속성(예전 목록 카드)이다.
        // 두 칸은 같은 오른쪽 열에 위아래로 쌓이고(묶음 이름이 달라 탭이 아니다), 경계를 끌어 높이를 나눈다.
        var cameraProperties = new Project.InspectionCameraPropertiesView { Name = "InspectionCameraProperties" };
        cameraProperties.SetBinding(FrameworkElement.DataContextProperty, new Binding("DataContext") { Source = scene });
        return new[]
        {
            new DockPane("inspection.properties", GetTitle("inspection.properties")!, properties,
                Size: 350, IsVisible: navigation?.IsInspectionSettingsPanelOpen ?? true, Weight: 1.15),
            new DockPane("inspection.camera", GetTitle("inspection.camera")!, cameraProperties,
                Size: 350, IsVisible: true, Group: "inspection.camera", Weight: 1)
        };
    }

    private static IReadOnlyList<DockPane> Experiment(SceneDocumentView scene, ShellNavigationViewModel? navigation)
    {
        // 앱 시작 중에는 검증 화면 내용을 늦게 만들 수 있으므로(ExperimentWorkspaceView) 탐색 칸을 꺼내기 전에 만들어 둔다.
        if (scene.ExperimentWorkspace.Content is not FrameworkElement workspace || workspace is not IExperimentWorkspace experiment) return [];
        experiment.EnsureContent();
        var explorer = Take(scene, workspace, (FrameworkElement)workspace.FindName("ExperimentExplorerPane"));
        ((Grid)workspace.FindName("ExperimentWorkspaceSplit")).ColumnDefinitions[0].Width = new GridLength(0);
        // 사용자 결정(2026-12-01, G0742): 실험·데이터 탭(촬영 조건 · 설비 이상 · 비전 통신 이상 · 이미지 세트 · 임시 조건)은 아래 도크 칸으로
        // 옮기지 않고 문서 가운데에 둔다. 4단계 관찰과 실험·데이터의 전환은 ExperimentWorkspaceView가 IsExperimentFaultConditionMode로 정한다.
        return new[]
        {
            new DockPane("experiment.explorer", GetTitle("experiment.explorer")!, explorer, Side: DockSide.Left,
                Size: navigation?.WorkspaceToolPaneWidth ?? 260, IsVisible: navigation?.IsLeftPanelOpen ?? true)
        };
    }

    private static IReadOnlyList<DockPane> Results(SceneDocumentView scene)
    {
        var tabs = (TabControl)scene.FindName("ResultsWorkspaceTabs");
        var tab = tabs.Items.OfType<TabItem>().Single(item => item.Content is View.Results.RunResultSummaryView);
        var summary = Take(scene, scene, (FrameworkElement)tab.Content);
        tabs.Items.Remove(tab);
        return new[] { new DockPane("results.summary", GetTitle("results.summary")!, summary, Size: 360, IsVisible: false) };
    }

    private static UserControl Take(FrameworkElement root, FrameworkElement owner, FrameworkElement content)
    {
        var ancestors = new List<FrameworkElement>();
        for (var current = content; current is not null; current = current.Parent as FrameworkElement) ancestors.Add(current);
        var pane = new UserControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        pane.SetBinding(FrameworkElement.DataContextProperty, new Binding("DataContext") { Source = root });
        foreach (var ancestor in ancestors.AsEnumerable().Reverse())
            if (ancestor.Resources.Count > 0 || ancestor.Resources.MergedDictionaries.Count > 0)
                pane.Resources.MergedDictionaries.Add(ancestor.Resources);

        // ElementName bindings keep their original source objects after leaving the owner's namescope.
        NameScope.SetNameScope(pane, new NameScope());
        foreach (var name in new[] { "SceneViewport", "SimulationUnitSelector", "MmiRunInputsButton", "MmiCaptureWorkBandToggle",
                     "SequenceSceneSurface", "SequenceSceneViewport", "SequenceScene3DViewport", "SequenceSceneHeader", "SequenceSceneFooter", "SequenceSceneTools", "SequenceSceneStepBadges" })
            if (owner.FindName(name) is { } source) pane.RegisterName(name, source);

        switch (content.Parent)
        {
            case Panel panel: panel.Children.Remove(content); break;
            case Decorator decorator: decorator.Child = null; break;
            case ContentControl container: container.Content = null; break;
            default: throw new InvalidOperationException($"Workspace tool {content.Name} has no detachable parent.");
        }
        // The wrapper has the original MainViewModel, so local child-VM bindings stay unchanged.
        content.Style = null;
        content.Width = double.NaN;
        content.Height = double.NaN;
        content.Margin = new Thickness(0);
        content.Visibility = Visibility.Visible;
        pane.Content = content;
        // 옮긴 요소 자신에 걸린 DataContext 바인딩(SceneDocumentView의 RunResultSummaryView DataContext="{Binding RunResultSummary}")은
        // 도킹 칸으로 옮긴 뒤 값을 다시 찾지 못하고 null로 남았다(2026-12-03, 바인딩 상태 PathError). 그러면 "실행 결과" 칸이 비고,
        // 표시 조건이 걸린 단추가 조건과 상관없이 모두 보이며, NG 경로 고치기 단추는 사라진다. 같은 경로를 root의 DataContext 기준으로 다시 건다.
        if (BindingOperations.GetBinding(content, FrameworkElement.DataContextProperty) is { Source: null, ElementName: null, RelativeSource: null } local)
            content.SetBinding(FrameworkElement.DataContextProperty,
                new Binding(string.IsNullOrEmpty(local.Path?.Path) ? "DataContext" : "DataContext." + local.Path.Path) { Source = root });
        return pane;
    }

    public static string? GetTitle(string paneId) => paneId switch
    {
        "simulation.steps" => OpenVisionLab.OpenVisionLanguageService.T("SimView.StepList"),
        "simulation.devices" => OpenVisionLab.OpenVisionLanguageService.T("Inspector.EquipmentRunConditions"),
        "simulation.condition-history" => OpenVisionLab.OpenVisionLanguageService.T("Sim.Conditions.Events"),
        "inspection.properties" => OpenVisionLab.OpenVisionLanguageService.T("Camera.CaptureSetup"),
        "inspection.camera" => OpenVisionLab.OpenVisionLanguageService.T("Vision.CameraProps.Title"),
        "experiment.explorer" => OpenVisionLab.OpenVisionLanguageService.T("Experiment.Workspace"),
        "results.summary" => OpenVisionLab.OpenVisionLanguageService.T("RunResult.ViewTitle"),
        "sequence.table" => OpenVisionLab.OpenVisionLanguageService.T("Seq.Pane.Table"),
        "sequence.scene" => OpenVisionLab.OpenVisionLanguageService.T("Seq.Pane.Scene"),
        "sequence.tracks" => OpenVisionLab.OpenVisionLanguageService.T("Seq.Pane.Tracks"),
        _ => null
    };
}
