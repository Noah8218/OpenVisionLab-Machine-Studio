namespace OpenVisionLab.Machine.Extensibility;

/// <summary>
/// 역할: 확장 모듈 하나의 입구. 앱은 Modules\&lt;폴더&gt;\module.json이 가리키는 어셈블리에서 이 형식을 찾아 매개변수 없는 생성자로 만든다.
/// 수명: 앱 프로세스가 끝날 때까지 유지한다(모듈 어셈블리는 내리지 않는다).
/// 규칙: <see cref="Register"/>는 기여(확장 지점 구현 · 문구 · 예제 팩)를 등록만 한다. 파일 · 프로세스 · 창을 열지 않는다.
/// Register가 예외를 던지면 그 모듈의 등록은 모두 버리고 앱은 모듈 없이 계속 뜬다.
/// </summary>
public interface IMachineModule
{
    /// <summary>모듈 ID. module.json의 id와 같아야 한다. 화면에는 쓰지 않고 이름 키(DisplayNameKey)의 문구를 쓴다.</summary>
    string Id { get; }

    /// <summary>모듈 이름 문구의 카탈로그 키. 모듈이 자기 문구(IModuleLocalization)로 KO/EN을 함께 싣는다.</summary>
    string DisplayNameKey { get; }

    /// <summary>모듈 자체의 판(정보용).</summary>
    string ModuleVersion { get; }

    /// <summary>모듈을 만들 때 쓴 계약 판(X.Y). <see cref="MachineModuleContract.IsCompatible"/>로 확인한다.</summary>
    string ContractVersion { get; }

    void Register(IMachineModuleRegistry registry);
}

/// <summary>
/// 모듈이 기여를 등록하는 곳. 등록은 Register 호출이 끝난 뒤 한 번에 반영된다(도중에 실패하면 하나도 반영하지 않는다).
/// 같은 확장 지점에 여러 모듈이 등록하면 하나만 쓰는 자리(예: 고칠 값 계산)는 먼저 올라온 모듈의 것을 쓴다.
/// </summary>
public interface IMachineModuleRegistry
{
    string ModuleId { get; }

    /// <summary>모듈 폴더의 전체 경로. 직접 활성화한 모듈(시험)은 빈 문자열이다.</summary>
    string ModuleFolder { get; }

    void Add<TContribution>(TContribution contribution) where TContribution : class;
}
