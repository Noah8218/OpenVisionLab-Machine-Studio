namespace OpenVisionLab.Machine.Extensibility;

public enum MachineModuleLoadStatus
{
    Loaded,
    /// <summary>모듈은 읽었지만 계약 판 · ID가 맞지 않아 올리지 않았다.</summary>
    Rejected,
    /// <summary>모듈 설명 파일 · 어셈블리를 읽거나 등록하다 오류가 났다.</summary>
    Failed
}

/// <summary>
/// 모듈 하나를 읽은 결과. ReasonKey는 코어 카탈로그의 Module.Reason.* 키이고 ReasonArguments가 그 인자다.
/// Detail은 로그용 기술 원문(예외 형식과 메시지)이며 화면에는 [자세히] · 로그에만 둔다.
/// </summary>
public sealed record MachineModuleLoadResult(
    string Id,
    string Folder,
    MachineModuleLoadStatus Status,
    string? ReasonKey = null,
    IReadOnlyList<string>? ReasonArguments = null,
    string? Detail = null,
    string? ModuleVersion = null,
    string? DisplayNameKey = null)
{
    public IReadOnlyList<string> Arguments => ReasonArguments ?? [];
}
