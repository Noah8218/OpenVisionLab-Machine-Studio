using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Extensibility;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>보관 모듈이 없을 때 이번에 실행한 기록만 메모리에 둔다. 앱을 닫으면 사라진다.</summary>
internal sealed class SessionRunRecordStore : IRunRecordStore
{
    private readonly object _gate = new();
    private readonly List<MachineRunRecord> _records = [];

    public Task SaveAsync(MachineRunRecord record, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _records.RemoveAll(item => item.Id == record.Id);
            _records.Add(record);
        }
        return Task.CompletedTask;
    }

    public Task SaveCylinderResetAsync(string recipeId, string runId, CylinderStopSignals signals, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            int index = _records.FindIndex(item => item.RecipeId == recipeId && item.Id == runId);
            if (index >= 0 && _records[index].CylinderStop is { } stop) _records[index] = _records[index] with { CylinderStop = stop with { AfterReset = signals } };
        }
        return Task.CompletedTask;
    }

    public Task<RunRecordReadResult> ReadAsync(string recipeId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
            return Task.FromResult(new RunRecordReadResult(_records.Where(item => item.RecipeId == recipeId).OrderByDescending(item => item.StartedAtUtc).ToArray(), []));
    }

    public void Delete(string recipeId, string runId)
    {
        lock (_gate) _records.RemoveAll(item => item.RecipeId == recipeId && item.Id == runId);
    }

    public int? CountRecords(string recipeId)
    {
        lock (_gate) return _records.Count(item => item.RecipeId == recipeId);
    }
}
