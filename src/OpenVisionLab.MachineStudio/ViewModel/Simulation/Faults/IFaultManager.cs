using System.ComponentModel;
using System.Windows.Input;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.MachineStudio.Extensibility;

namespace OpenVisionLab.MachineStudio.ViewModel;

public interface IFaultManager : INotifyPropertyChanged, IDisposable
{
    VisionResponseConditionsViewModel VisionConditions { get; }
    bool HasActiveFaults { get; }
    int ActiveFaultCount { get; }
    string ActiveFaultChipText { get; }
    int ActiveConditionCount { get; }
    bool HasActiveConditions { get; }
    bool IsOperationPending { get; }
    ICommand QuickClearAllCommand { get; }
    IReadOnlyList<(string TargetId, string DisplayText)> ActiveFaultDetails { get; }

    internal Action<string>? ToastNotifier { get; set; }
    internal Action<string, string, Action>? ToastActionNotifier { get; set; }
    internal void ObserveLessonActions(IStudioLessons? lessons);
    internal IReadOnlyList<SimulationCommand> CaptureObservationStimuli();
    internal Task ApplyRunConditionsAsync(IReadOnlyList<SimulationCommand> conditions, SimulationSnapshot snapshot, CancellationToken cancellationToken);
    internal IReadOnlyList<string> DescribeRunConditions();
    internal string? RunDelayWarning();
    internal void ClearRunConditions();
    internal Task ApplyPendingAsync();
    internal void SetLive(bool value);
    internal void SetEnabled(bool value, bool invalidateCommands);
    internal void SetPaused(bool value);
    internal void InvalidateCommands();
    void SetVerificationResultShown(bool shown);
    void RefreshLocalization();
    void ApplySnapshot(SimulationSnapshot snapshot);
}

internal sealed class InactiveFaultManager : ViewModelBase, IFaultManager
{
    private static readonly RelayCommand Unavailable = new(_ => { }, _ => false);

    public VisionResponseConditionsViewModel VisionConditions { get; } = new();
    public bool HasActiveFaults => false;
    public int ActiveFaultCount => 0;
    public string ActiveFaultChipText => string.Empty;
    public int ActiveConditionCount => VisionConditions.ActiveCount;
    public bool HasActiveConditions => ActiveConditionCount > 0;
    public bool IsOperationPending => false;
    public ICommand QuickClearAllCommand => Unavailable;
    public IReadOnlyList<(string TargetId, string DisplayText)> ActiveFaultDetails => [];

    Action<string>? IFaultManager.ToastNotifier { get => null; set { } }
    Action<string, string, Action>? IFaultManager.ToastActionNotifier { get => null; set { } }
    void IFaultManager.ObserveLessonActions(IStudioLessons? lessons) { }
    IReadOnlyList<SimulationCommand> IFaultManager.CaptureObservationStimuli() => [];
    Task IFaultManager.ApplyRunConditionsAsync(IReadOnlyList<SimulationCommand> conditions, SimulationSnapshot snapshot, CancellationToken cancellationToken) => Task.CompletedTask;
    IReadOnlyList<string> IFaultManager.DescribeRunConditions() => [];
    string? IFaultManager.RunDelayWarning() => null;
    void IFaultManager.ClearRunConditions() { }
    Task IFaultManager.ApplyPendingAsync() => Task.CompletedTask;
    void IFaultManager.SetLive(bool value) { }
    void IFaultManager.SetEnabled(bool value, bool invalidateCommands) { }
    void IFaultManager.SetPaused(bool value) { }
    void IFaultManager.InvalidateCommands() { }
    public void SetVerificationResultShown(bool shown) { }
    public void RefreshLocalization() => VisionConditions.RefreshLocalization();
    public void ApplySnapshot(SimulationSnapshot snapshot) { }
    public void Dispose() { }
}
