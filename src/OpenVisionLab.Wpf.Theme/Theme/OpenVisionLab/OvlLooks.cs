namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>
/// 역할: 미리 만든 룩 목록.
///   Fluent(C, Windows 11 정렬) — 기본 룩. 2026-12-05 사용자 결정.
///   Quiet(A, 조용한 정밀) — 실험 룩. 설정 창에는 내지 않고 진단용 테마 갤러리에서만 바꿔 본다(2026-12-05 사용자 결정). 어두운 색 짝 파일이 없어 기본 룩의 어두운 색을 쓴다.
///   B(선명한 흑연, Id "graphite")는 이름 자리만 정해 두고 만들지 않았다. 만들 때는 촘촘한 밀도 파일이 함께 필요하다(층 구조 설계 6절 5단계).
/// 룩 하나를 더하는 절차: Looks\OpenVisionLab.Look.Fluent.xaml을 복사해 값만 바꾸고(키를 더하거나 빼지 않는다) 아래에 한 줄을 더한다.
/// </summary>
public static class OvlLooks
{
    /// <summary>B 룩에 쓸 Id. 아직 등록하지 않았다.</summary>
    public const string GraphiteId = "graphite";

    private const string Base = "pack://application:,,,/OpenVisionLab.Wpf.Theme;component/Theme/OpenVisionLab/Looks/";

    public static OvlLook Fluent { get; } = new("fluent", "Theme.Look.Fluent", new Uri(Base + "OpenVisionLab.Look.Fluent.xaml"),
        new Uri(Base + "OpenVisionLab.Look.Fluent.Dark.xaml"), isDefault: true, isExperimental: false);

    public static OvlLook Quiet { get; } = new("quiet", "Theme.Look.Quiet", new Uri(Base + "OpenVisionLab.Look.Quiet.xaml"),
        darkSource: null, isDefault: false, isExperimental: true);

    /// <summary>기본 룩(<see cref="Fluent"/>).</summary>
    public static OvlLook Default => Fluent;

    public static IReadOnlyList<OvlLook> All { get; } = Array.AsReadOnly(new[] { Fluent, Quiet });

    /// <summary>Id로 룩을 찾는다(대소문자 무시). 없거나 비었으면 false를 돌려주고 look에는 <see cref="Default"/>를 넣는다.</summary>
    public static bool TryGet(string? id, out OvlLook look)
    {
        foreach (var candidate in All)
        {
            if (!string.IsNullOrWhiteSpace(id) && string.Equals(candidate.Id, id, StringComparison.OrdinalIgnoreCase))
            {
                look = candidate;
                return true;
            }
        }

        look = Default;
        return false;
    }
}
