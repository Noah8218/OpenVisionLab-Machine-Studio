using System.Globalization;

namespace OpenVisionLab.Machine.Extensibility;

/// <summary>
/// 역할: 확장 계약의 판(X.Y)을 정하고 모듈이 적은 판이 앱과 맞는지 판단한다.
/// 규칙: 모듈은 만들 때 쓴 계약 판을 module.json의 contract와 <see cref="IMachineModule.ContractVersion"/>에 적는다.
/// 앱은 X와 Y가 모두 같을 때만 모듈을 올린다. 계약에 형식 · 멤버를 더하면 Minor를, 지우거나 뜻을 바꾸면 Major를 올린다.
/// </summary>
public static class MachineModuleContract
{
    public const int Major = 2;
    public const int Minor = 12;

    public static string Version { get; } = string.Create(CultureInfo.InvariantCulture, $"{Major}.{Minor}");

    /// <summary>"X.Y" 또는 "X.Y.Z" 형식이고 X.Y가 앱의 계약 판과 같으면 true. 빈 값 · 숫자가 아닌 값은 false.</summary>
    public static bool IsCompatible(string? version)
    {
        if (string.IsNullOrWhiteSpace(version)) return false;
        var parts = version.Trim().Split('.');
        return parts.Length is 2 or 3
            && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var minor)
            && (parts.Length == 2 || int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out _))
            && major == Major && minor == Minor;
    }
}
