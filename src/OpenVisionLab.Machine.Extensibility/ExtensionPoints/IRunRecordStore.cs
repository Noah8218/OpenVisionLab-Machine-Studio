using OpenVisionLab.Machine.Core.History;

namespace OpenVisionLab.Machine.Extensibility;

public sealed record RunRecordReadResult(IReadOnlyList<MachineRunRecord> Records, IReadOnlyList<string> Errors);

/// <summary>
/// 실행 기록을 앱을 닫은 뒤에도 남기는 자리. 등록되지 않았으면 셸은 이번에 실행한 기록만 메모리에 두고, 앱을 닫으면 사라진다.
/// </summary>
public interface IRunRecordStoreFactory
{
    IRunRecordStore Open(string root);
}

/// <summary>보관 수를 넘으면 ReadAsync와 같은 순서로 유효한 실행 ID만 읽는다.</summary>
internal interface IRunRecordRetentionReader
{
    Task<IReadOnlyList<string>> ReadValidIdsAsync(string recipeId, CancellationToken cancellationToken = default);
}

/// <summary>레시피별 실행 기록. 부르는 쪽이 한 번에 하나씩 부른다.</summary>
public interface IRunRecordStore
{
    Task SaveAsync(MachineRunRecord record, CancellationToken cancellationToken = default);
    Task SaveCylinderResetAsync(string recipeId, string runId, CylinderStopSignals signals, CancellationToken cancellationToken = default);

    /// <summary>최신 기록부터. 읽지 못한 기록은 건너뛰고 이유를 Errors에 둔다.</summary>
    Task<RunRecordReadResult> ReadAsync(string recipeId, CancellationToken cancellationToken = default);

    void Delete(string recipeId, string runId);

    /// <summary>기록 수. 셀 수 없으면 null.</summary>
    int? CountRecords(string recipeId);
}
