using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>One position's setup draft; the containing material settings owner commits it.</summary>
public class MaterialPositionSettingsViewModel : ViewModelBase
{
    private readonly MachineLayoutDefinition _layout;
    private readonly MachineProjectDocument? _project;
    private readonly MaterialSlotDefinition? _storedSlots;
    private string? _unitId;
    private string? _conveyorId;
    private string? _route;

    public MaterialPositionSettingsViewModel(MachineLayoutDefinition layout, LayoutComponentDefinition component,
        IReadOnlyList<MachineUnitDefinition> units, MachineProjectDocument? project = null)
    {
        _layout = layout;
        _project = project;
        _storedSlots = component.MaterialSlots;
        Id = component.Id;
        Name = component.Name;
        IsExit = component.Kind == LayoutComponentKind.ExitPosition;
        Units = units;
        _unitId = component.UnitId;
        _conveyorId = component.MaterialConveyorId;
        _route = component.MaterialRoute;
    }

    public string Id { get; }
    public string Name { get; }
    public bool IsExit { get; }
    public virtual bool HasSlots => _storedSlots is not null;
    public virtual bool IsBuffer => false;
    public virtual string ReceivingUnitName => string.Empty;
    public virtual string ReceivingRobotName => string.Empty;
    internal virtual void RefreshReceivingNames() { }
    public virtual MaterialSlotDefinition? BuildSlots() => _storedSlots;

    public IReadOnlyList<MachineUnitDefinition> Units { get; }
    public string? UnitId
    {
        get => _unitId;
        set
        {
            if (!SetProperty(ref _unitId, value)) return;
            if (!Conveyors.Any(conveyor => conveyor.Id == ConveyorId)) ConveyorId = null;
            OnPropertyChanged(nameof(Conveyors));
        }
    }
    public string? ConveyorId { get => _conveyorId; set => SetProperty(ref _conveyorId, value); }
    // 옛 레시피의 "auto"는 공통 배출(COMMON)로 보이되, 사용자가 고르지 않으면 저장 값(StoredRoute)은 그대로 둔다.
    public string? Route { get => _route == "auto" ? "COMMON" : _route; set { if (value != Route) { _route = value; OnPropertyChanged(); OnPropertyChanged(nameof(StoredRoute)); } } }
    public string? StoredRoute => _route;
    public IReadOnlyList<LayoutComponentDefinition> Conveyors => _layout.Components
        .Where(component => LayoutComponentAuthoringService.IsMaterialCarrier(component, UnitId, _project?.Devices ?? [])).ToArray();
    public IReadOnlyList<LayoutPropertyOption> Routes => [new("COMMON", OpenVisionLanguageService.T("R5E0.RouteCommon")),
        new("OK", OpenVisionLanguageService.T("MaterialFlow.RouteOk")), new("NG", OpenVisionLanguageService.T("MaterialFlow.RouteNg"))];
}
