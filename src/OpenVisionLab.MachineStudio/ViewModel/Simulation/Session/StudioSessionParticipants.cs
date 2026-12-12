using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.MachineStudio.Extensibility;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 모듈이 실행 세션에 넣은 참여자들을 셸이 하나처럼 다루게 한다(1-c4). 모듈이 없으면 빈 목록이고 모든 호출이 아무 일도 하지 않는다.
/// 수명은 SimulationRuntimeResourceOwner가 맡는다: CurrentTask가 끝난 뒤에만 Dispose한다.
/// </summary>
internal sealed class StudioSessionParticipants(IReadOnlyList<IStudioSessionParticipant> items) : IDisposable
{
    internal static StudioSessionParticipants Empty { get; } = new([]);

    internal bool IsBusy => items.Any(item => item.IsBusy);

    /// <summary>참여자들의 진행 중이거나 마지막으로 끝난 작업. 시작한 적이 없으면 null.</summary>
    internal Task? CurrentTask
    {
        get
        {
            var tasks = items.Select(item => item.CurrentTask).OfType<Task>().ToArray();
            return tasks.Length switch { 0 => null, 1 => tasks[0], _ => Task.WhenAll(tasks) };
        }
    }

    /// <summary>모두 기다린다. 제한 시간을 넘긴 참여자가 있으면 그 결과를, 없으면 실패 · 취소 · 완료 중 첫 결과를 돌려준다.</summary>
    internal async Task<StudioSessionParticipantResult> ObserveAsync(TimeSpan timeout)
    {
        var results = await Task.WhenAll(items.Select(item => item.ObserveAsync(timeout)));
        return results.FirstOrDefault(result => result.IsTimedOut)
            ?? results.FirstOrDefault(result => result.Outcome == StudioSessionParticipantOutcome.Failed)
            ?? results.FirstOrDefault(result => result.Outcome != StudioSessionParticipantOutcome.Idle)
            ?? new(StudioSessionParticipantOutcome.Idle);
    }

    internal void Cancel() => Each(item => item.Cancel());
    internal void InvalidatePendingCommands() => Each(item => item.InvalidatePendingCommands());
    internal void LoadProject(MachineProjectDocument project) => Each(item => item.LoadProject(project));
    internal void ResetEvidence() => Each(item => item.ResetEvidence());
    internal void RestoreEvidence() => Each(item => item.RestoreEvidence());
    internal void PersistForProjectPath(string path) => Each(item => item.PersistForProjectPath(path));
    internal void NotifyDefinitionChanged(SimulationSnapshot snapshot) => Each(item => item.NotifyDefinitionChanged(snapshot));
    internal void ApplySnapshot(SimulationSnapshot snapshot) => Each(item => item.ApplySnapshot(snapshot));
    internal void Refresh(bool invalidateCommands) => Each(item => item.Refresh(invalidateCommands));
    internal void RefreshCommands() => Each(item => item.RefreshCommands());
    internal void RefreshLocalization() => Each(item => item.RefreshLocalization());
    public void Dispose() => Each(item => item.Dispose());

    private void Each(Action<IStudioSessionParticipant> action)
    {
        foreach (var item in items) action(item);
    }
}
