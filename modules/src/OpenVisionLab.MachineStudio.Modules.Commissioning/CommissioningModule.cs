using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.MachineStudio.View.Dialogs;
using OpenVisionLab.MachineStudio.View.Scene;
using OpenVisionLab.MachineStudio.ViewModel;
using OpenVisionLab.Machine.Simulation.Workpieces;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Layouts;
using System.Runtime.CompilerServices;
using System.Windows;
using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.MachineStudio.Extensibility;
using OpenVisionLab.MachineStudio.Modules.Commissioning.Axis;
using OpenVisionLab.MachineStudio.Modules.Commissioning.Devices;
using OpenVisionLab.MachineStudio.Modules.Commissioning.MultiAxis;
using OpenVisionLab.MachineStudio.Modules.Commissioning.Teaching;

namespace OpenVisionLab.MachineStudio.Modules.Commissioning;

/// <summary>
/// 시운전 모듈(화면). 축 시운전(1-c1)과 장치 수동 조작(1-c2)을 속성 칸에 더한다: 축 설정의 이동 머리(원점 · 목표 이동 · 조그), 단일 부품 확인의 축 부분,
/// 수동 조작 탭의 축 칸, 수동 조작 탭의 센서 · 실린더 · 컨베이어 칸, 단일 부품 확인의 장치 부분. 모듈이 없으면 셸은 이 자리를 비워 둔다(단추 · 머리 글 없음).
/// 수동 조작 흐름(시작 · 멈춤 · 잠금)은 공개 기능도 써서 셸에 남는다. 위치 티칭 표와 [현재값 티칭](1-c3), 다축 시운전(1-c4: 레시피 편집 · 묶음 이동 · 반복 검증 · 검증 기록)도 이 모듈이다.
/// </summary>
public sealed class CommissioningModule : IMachineModule
{
    public string Id => "openvisionlab.commissioning";
    public string DisplayNameKey => "Module.Commissioning.Name";
    public string ModuleVersion => "0.3.0";
    public string ContractVersion => "2.12";

    public void Register(IMachineModuleRegistry registry)
    {
        registry.Add<IMaterialHandlingShellModule>(new MaterialHandlingShell());
        registry.Add<IShellViews>(new MaterialHandlingViews());
        registry.Add<IStudioInspectorSectionContribution>(new Section("openvisionlab.commissioning.axis-motion", StudioInspectorPlacements.AxisMotion,
            viewModel => new AxisMotionSectionView { DataContext = viewModel }));
        registry.Add<IStudioInspectorSectionContribution>(new Section("openvisionlab.commissioning.manual-axis", StudioInspectorPlacements.ManualAxis,
            viewModel => new ManualAxisSectionView { DataContext = viewModel }));
        registry.Add<IStudioInspectorSectionContribution>(new Section("openvisionlab.commissioning.single-part-axis", StudioInspectorPlacements.SinglePartAxis,
            viewModel => new SinglePartAxisSectionView { DataContext = viewModel }));
        registry.Add<IStudioInspectorSectionContribution>(new DeviceSection("openvisionlab.commissioning.manual-devices", StudioInspectorPlacements.ManualDevices,
            viewModel => new ManualDeviceSectionView { DataContext = viewModel }));
        registry.Add<IStudioInspectorSectionContribution>(new DeviceSection("openvisionlab.commissioning.single-part-devices", StudioInspectorPlacements.SinglePartDevices,
            viewModel => new SinglePartDeviceSectionView { DataContext = viewModel }));
        registry.Add<IStudioAxisTeachingContribution>(new AxisTeaching());
        registry.Add<IStudioSessionParticipantContribution>(new MultiAxisParticipant());
        registry.Add<IStudioInspectorSectionContribution>(new MultiAxisSection("openvisionlab.commissioning.multi-axis", StudioInspectorPlacements.EquipmentOverview,
            session => new MultiAxisMoveView { DataContext = session }));
        registry.Add<IStudioInspectorSectionContribution>(new MultiAxisSection("openvisionlab.commissioning.multi-axis-records", StudioInspectorPlacements.ValidationRecords,
            session => new MultiAxisValidationRecordsView { DataContext = session }));
    }

    // 세 자리는 같은 셸의 축 시운전 화면 모델 하나를 함께 쓴다(목표 · 조그 입력이 세 칸에서 같다). 셸이 사라지면 함께 수거된다.
    private static readonly ConditionalWeakTable<IStudioHost, AxisCommissioningViewModel> AxisViewModels = new();

    internal static AxisCommissioningViewModel AxisViewModelFor(IStudioHost host) => AxisViewModels.GetValue(host, item => new AxisCommissioningViewModel(item));

    // 장치 칸 두 자리(수동 조작 탭 · 단일 부품 확인, 1-c2)도 셸마다 장치 화면 모델 하나를 함께 쓴다.
    private static readonly ConditionalWeakTable<IStudioHost, DeviceManualViewModel> DeviceViewModels = new();

    internal static DeviceManualViewModel DeviceViewModelFor(IStudioHost host) => DeviceViewModels.GetValue(host, item => new DeviceManualViewModel(item));

    // 다축 시운전은 셸이 시작할 때 세션 참여자로 만들고(1-c4), 화면 두 자리가 그 객체를 함께 쓴다. 셸은 화면보다 참여자를 먼저 만든다.
    private static readonly ConditionalWeakTable<IStudioHost, MultiAxisCommissioningSession> MultiAxisSessions = new();

    internal static MultiAxisCommissioningSession MultiAxisSessionFor(IStudioHost host) => MultiAxisSessions.TryGetValue(host, out var session) ? session
        : throw new InvalidOperationException("The multi-axis commissioning session has not been created for this host.");

    private sealed class MaterialHandlingShell : IMaterialHandlingShellModule
    {
        public MaterialPositionSettingsViewModel CreatePositionDraft(MachineLayoutDefinition layout, LayoutComponentDefinition component,
            IReadOnlyList<MachineUnitDefinition> units, MachineProjectDocument project) =>
            new MaterialHandlingPositionDraft(layout, component, units, project);

        public IReadOnlyList<EquipmentUnitSlotItem> DescribePositions(SimulationSnapshot snapshot, int? runNumber) =>
            MaterialHandlingPresentation.DescribePositions(snapshot, runNumber);

        public IReadOnlyList<(double X, double Y, double Width)> DescribeBufferMarkers(LayoutComponentDefinition? component, double rotation, double width) =>
            MaterialHandlingPresentation.DescribeBufferMarkers(component, rotation, width);
    }

    private sealed class MaterialHandlingViews : IShellViews
    {
        public FrameworkElement? CreateView(string slot) => MaterialFlowRuntimeProviders.IsAvailable ? slot switch
        {
            "material.position-slots" => new MaterialSlotEditorView(),
            "material.ng-rule" => new MaterialNgRuleView(),
            "material.ng-settings" => new MaterialNgSettingsView(),
            _ => null
        } : null;
    }

    private sealed class MultiAxisParticipant : IStudioSessionParticipantContribution
    {
        public IStudioSessionParticipant Create(IStudioHost host, IStudioSessionContext session)
        {
            var created = new MultiAxisCommissioningSession(host, session);
            MultiAxisSessions.Add(host, created);
            return created;
        }
    }

    private sealed class MultiAxisSection(string id, string placementId, Func<MultiAxisCommissioningSession, FrameworkElement> create) : IStudioInspectorSectionContribution
    {
        public string Id => id;
        public string PlacementId => placementId;
        public int Order => 100;
        public FrameworkElement CreateView(IStudioHost host) => create(MultiAxisSessionFor(host));
    }

    // 축 스테이지 설정의 위치 티칭 표(1-c3). 편집기가 축 부품을 고를 때마다 표 하나를 만든다. 셸이 표의 수명(칸 연결 · 해제)을 맡는다.
    internal static FrameworkElement CreateTeachingToolbar(AxisTeachingTableViewModel table) =>
        new AxisTeachingToolbarView { DataContext = table };

    internal static FrameworkElement CreateTeachingBody(AxisTeachingTableViewModel table) =>
        new AxisTeachingBodyView { DataContext = table };

    private sealed class AxisTeaching : IStudioAxisTeachingContribution
    {
        public IStudioAxisTeachingEditor? Create(IStudioHost host, StudioAxisTeachingTarget target) => new AxisTeachingTableViewModel(host, target);
    }

    private sealed class DeviceSection(string id, string placementId, Func<DeviceManualViewModel, FrameworkElement> create) : IStudioInspectorSectionContribution
    {
        public string Id => id;
        public string PlacementId => placementId;
        public int Order => 100;
        public FrameworkElement CreateView(IStudioHost host) => create(DeviceViewModelFor(host));
    }

    private sealed class Section(string id, string placementId, Func<AxisCommissioningViewModel, FrameworkElement> create) : IStudioInspectorSectionContribution
    {
        public string Id => id;
        public string PlacementId => placementId;
        public int Order => 100;
        public FrameworkElement CreateView(IStudioHost host) => create(AxisViewModelFor(host));
    }
}
