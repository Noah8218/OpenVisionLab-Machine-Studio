using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.Machine.Simulation.Readiness;

/// <summary>점검 · 알람 항목의 값 고치기(SetValue) 한 건을 프로젝트에 적용하는 구현. 확장 모듈이 등록한다.</summary>
public interface IRunCheckFixProvider
{
    /// <summary>적용할 수 없으면 false를 돌려주고 문서를 바꾸지 않는다.</summary>
    bool TryApply(MachineProjectDocument project, RunCheckFix fix);

    /// <summary>SetValue 대상의 지금 값(불변 문화권 문자열). 알림의 "앞 → 뒤"용이며 문서를 바꾸지 않는다. 모르면 null.</summary>
    string? TryReadCurrent(MachineProjectDocument project, RunCheckFix fix);
}

/// <summary>
/// 역할: 값 고치기(SetValue) 적용의 자리. 구현이 등록되지 않았으면(공개판) 적용은 항상 false이고, 화면은 "값 자동 고치기는 전체판에서 제공"을 알린다.
/// 원인 표시 · 대상으로 이동 · 설정 열기 같은 고칠 길은 이 자리와 관계없이 코어가 처리한다.
/// 상태: 등록된 구현 하나(static). 앱 시작 때 MachineModules.Use가 한 번 정한다.
/// </summary>
public static class RunCheckFixApplier
{
    private static IRunCheckFixProvider? _provider;

    /// <summary>값 고치기 구현이 등록돼 있으면 true(전체판).</summary>
    public static bool IsAvailable => Volatile.Read(ref _provider) is not null;

    public static void UseProvider(IRunCheckFixProvider? provider) => Volatile.Write(ref _provider, provider);

    public static bool TryApply(MachineProjectDocument project, RunCheckFix fix)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(fix);
        return Volatile.Read(ref _provider)?.TryApply(project, fix) ?? false;
    }

    public static string? TryReadCurrent(MachineProjectDocument project, RunCheckFix fix)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(fix);
        return Volatile.Read(ref _provider)?.TryReadCurrent(project, fix);
    }
}
