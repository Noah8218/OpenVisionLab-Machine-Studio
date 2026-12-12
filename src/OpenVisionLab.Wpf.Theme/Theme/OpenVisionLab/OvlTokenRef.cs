namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>
/// 역할: 룩 파일 안에서 "이 키의 값은 저 키의 값과 같다"를 적는다(예: 고름 막대 색 → 팔레트 강조색, 굵기 의미 키 → 굵기 단계).
///   WPF 자원은 다른 자원을 따라가지 못하므로 OvlTokenComposer가 적용 사전을 만들 때 가리키는 키의 실제 값으로 바꿔 넣는다(팔레트를 덮은 뒤).
/// 규칙: 한 단계만 허용한다. 가리키는 키는 참조가 아니어야 하고, 적용 사전이나 글꼴 층(Typography)에 있어야 한다. 어기면 합칠 때 예외다.
/// 화면 XAML은 이 형식을 쓰지 않는다(값을 DynamicResource로 읽을 뿐이다).
/// </summary>
public sealed class OvlTokenRef
{
    /// <summary>가리키는 자원 키(예: "Ovl.Color.accent", "Ovl.FontWeight.SemiBold").</summary>
    public string To { get; set; } = string.Empty;

    public override string ToString() => "→ " + To;
}
