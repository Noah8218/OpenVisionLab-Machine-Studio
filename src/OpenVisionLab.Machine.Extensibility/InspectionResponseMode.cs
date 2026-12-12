namespace OpenVisionLab.Machine.Extensibility;

/// <summary>검사 결과를 어떻게 돌려줄지 정하는 시험 조건. 내장 카메라가 흉내 낼 수 없는 값은 검사 연동 모듈만 쓴다.</summary>
public enum InspectionResponseMode
{
    FollowRecipe,
    AlwaysOk,
    AlwaysNg,
    ProcessingError,
    NoResponse,
    FormatError,
    OtherRequest,
    Duplicate,
    DisconnectDuringInspection,
}

public static class InspectionResponseDelay
{
    public static readonly TimeSpan Default = TimeSpan.FromSeconds(0.8);
    public static readonly TimeSpan Maximum = TimeSpan.FromSeconds(30);
}
