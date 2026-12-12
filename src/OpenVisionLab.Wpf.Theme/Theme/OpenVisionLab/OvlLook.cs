namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>
/// 역할: 룩(모양 방향) 하나. 면 · 글 · 선 · 상태 · 컨트롤 색, 반경, 모양 토큰(Ovl.Look.*), 굵기 의미 키를 담은 룩 파일을 가리킨다. 만든 뒤에는 바뀌지 않는다.
/// 룩을 바꿔도 화면 XAML과 컨트롤 템플릿은 그대로다. 템플릿에 미리 넣은 층을 룩의 두께 · 크기 · Visibility 값이 켜고 끈다.
/// 연관: OvlLooks(목록), OvlTheme.ApplyLook(적용), OvlTokenComposer(적용 사전 만들기).
/// </summary>
public sealed class OvlLook
{
    internal OvlLook(string id, string nameKey, Uri source, Uri? darkSource, bool isDefault, bool isExperimental)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(nameKey);
        ArgumentNullException.ThrowIfNull(source);
        Id = id;
        NameKey = nameKey;
        Source = source;
        DarkSource = darkSource;
        IsDefault = isDefault;
        IsExperimental = isExperimental;
    }

    /// <summary>저장 · 조회용 소문자 영문 이름("fluent", "quiet"). 화면에는 보이지 않는다.</summary>
    public string Id { get; }

    /// <summary>화면에 보일 이름의 번역 키. 지금은 진단용 테마 갤러리에서만 쓴다.</summary>
    public string NameKey { get; }

    /// <summary>룩 파일(밝은 색 포함).</summary>
    public Uri Source { get; }

    /// <summary>어두운 색 짝 파일. 없으면 null이고, 그때는 기본 룩의 어두운 색을 쓴다.</summary>
    public Uri? DarkSource { get; }

    public bool IsDefault { get; }

    /// <summary>true면 설정 창 목록에 내지 않는다(진단용 갤러리에서만 바꿔 본다).</summary>
    public bool IsExperimental { get; }

    public override string ToString() => Id;
}
