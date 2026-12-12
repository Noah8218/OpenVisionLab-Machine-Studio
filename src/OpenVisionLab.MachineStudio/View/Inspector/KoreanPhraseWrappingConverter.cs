using System.Globalization;
using System.Windows.Data;
using OpenVisionLab.MachineStudio.Theme;

namespace OpenVisionLab.MachineStudio.View.Inspector;

/// <summary>
/// 한국어 어절이 줄 끝에서 갈라지지 않게 표시 문자열에만 WORD JOINER(U+2060)를 넣는다. 줄은 공백에서만 바뀐다.
/// KoreanWordWrappingConverter는 한글과 한글 사이만 묶어서 "7장을" · "2레인"처럼 숫자 · 영문이 붙은 어절이 "7 / 장을"로 갈라진다.
/// 이 변환기는 한글 앞뒤에 붙은 공백 아닌 글자까지 묶는다. 영어 문장은 한글이 없어 그대로다.
/// Inner가 있으면 그 변환(예: 번역 TrConverter)을 먼저 하고 결과를 묶는다. 칸보다 긴 어절은 TextWrapping.Wrap이 칸 끝에서 자른다.
/// 구현은 테마 라이브러리의 OvlText.WrapKoreanPhrases 하나다(테마 컨트롤의 오류 문구 · 머리 글과 같은 규칙). 이 형식은 기존 화면 XAML이 쓰는 이름이라 남긴다.
/// </summary>
public sealed class KoreanPhraseWrappingConverter : IValueConverter
{
    public IValueConverter? Inner { get; set; }

    /// <summary>
    /// 참이면 대괄호 단추 이름("[실행 입력으로 사용]")과 괄호 설명("(레시피에는 저장 안 됨)") 안의 공백을 줄 바꿈 없는 공백(U+00A0)으로 바꿔
    /// 묶음 전체가 한 줄에 놓이게 한다. 칸이 묶음보다 좁으면 TextWrapping.Wrap이 칸 끝에서 자른다. 기본값은 거짓이라 기존 사용처는 그대로다.
    /// </summary>
    public bool KeepBracketsTogether { get; set; }

    /// <summary>참이면 " · " 앞 공백을 줄 바꿈 없는 공백으로 바꿔, 줄이 바뀔 때 "·"가 다음 줄 맨 앞에 오지 않고 앞 낱말 뒤에 남게 한다. 기본값은 거짓이다.</summary>
    public bool KeepMiddleDotWithPrevious { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        object? source = Inner is null ? value : Inner.Convert(value, targetType, parameter, culture);
        if (source is not string text) return source ?? string.Empty;
        return OvlText.WrapKoreanPhrases(text, KeepBracketsTogether, KeepMiddleDotWithPrevious);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}
