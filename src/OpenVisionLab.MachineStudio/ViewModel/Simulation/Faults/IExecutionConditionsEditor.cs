using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

public interface IExecutionConditionsEditor
{
    bool HasLocalResponder { get; }
    bool RequiresLocalResponder { get; }
    bool IsEditing { get; }
    internal bool HasValidDefinition { get; }
    internal void Refresh(bool refreshDeviceList = false, bool refreshAssets = false);
    internal void RefreshLocalization();
    internal object? Capture();
    internal object? CaptureLocalBaseline();
    internal bool RecipeRequiresLocalResponder();
    internal bool HasMissingTestTarget(object? options, MachineProjectDocument project);
    internal bool RequestsLocalResponder(object? options);
    internal bool CanUseLocalResponder(object conditions);
    internal (string? ComponentId, string? UnitId)? LocateRecordedTarget(object recorded);
    internal IReadOnlyList<string> Describe(MachineProjectDocument project, object? conditions);
}

internal sealed class InactiveExecutionConditionsEditor : IExecutionConditionsEditor
{
    public bool HasLocalResponder => false;
    public bool RequiresLocalResponder => false;
    public bool IsEditing => false;
    bool IExecutionConditionsEditor.HasValidDefinition => false;
    void IExecutionConditionsEditor.Refresh(bool refreshDeviceList, bool refreshAssets) { }
    void IExecutionConditionsEditor.RefreshLocalization() { }
    object? IExecutionConditionsEditor.Capture() => null;
    object? IExecutionConditionsEditor.CaptureLocalBaseline() => null;
    bool IExecutionConditionsEditor.RecipeRequiresLocalResponder() => false;
    bool IExecutionConditionsEditor.HasMissingTestTarget(object? options, MachineProjectDocument project) => false;
    bool IExecutionConditionsEditor.RequestsLocalResponder(object? options) => false;
    bool IExecutionConditionsEditor.CanUseLocalResponder(object conditions) => false;
    (string? ComponentId, string? UnitId)? IExecutionConditionsEditor.LocateRecordedTarget(object recorded) => null;
    IReadOnlyList<string> IExecutionConditionsEditor.Describe(MachineProjectDocument project, object? conditions) => [];
}
