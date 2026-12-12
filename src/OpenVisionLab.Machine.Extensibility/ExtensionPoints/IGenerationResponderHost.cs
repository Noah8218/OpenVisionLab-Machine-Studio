namespace OpenVisionLab.Machine.Extensibility;

/// <summary>
/// 역할: 이미지 생성 교환 폴더(openvisionlab.image-generation)에 붙는 생성 응답기 하나를 시작 · 정지한다.
/// 코어는 교환 계약과 예시 응답기만 가진다. 실제 생성기에 잇는 응답기는 모듈이 이 자리로 등록한다.
/// 응답기가 등록되지 않았으면 실행 전 점검의 "생성 엔진 연결 안 됨" 항목에 "전체판에서 제공" 원인 줄이 붙는다.
/// </summary>
public interface IGenerationResponderHost
{
    /// <summary>응답기 이름 문구의 카탈로그 키.</summary>
    string DisplayNameKey { get; }

    /// <summary>
    /// 응답기를 시작한다. exchangeRoot는 프로젝트 폴더의 exchange\image-generation 전체 경로, profilePath는 응답기 설정 파일(없으면 null).
    /// 반환한 세션을 Dispose하면 응답기가 멈춘다. 시작할 수 없으면 InvalidOperationException(메시지는 로그용 원문).
    /// </summary>
    IDisposable Start(string exchangeRoot, string? profilePath, Action<string>? log);
}
