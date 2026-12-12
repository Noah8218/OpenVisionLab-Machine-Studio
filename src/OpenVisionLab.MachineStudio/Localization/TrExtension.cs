using System.Globalization;
using System.Windows.Data;
using System.Windows.Markup;
using OpenVisionLab.MachineStudio.Converter;

namespace OpenVisionLab.MachineStudio.Localization;

/// <summary>
/// 역할: XAML에서 한국어 문구를 키로 받아 현재 언어의 글로 바꾸는 마크업 확장이다.
/// 흐름: ProvideValue가 언어 변경 리비전에 묶인 바인딩을 만들고, 변경될 때마다 OpenVisionLanguageService.Tr를 다시 부른다.
/// 상태: Text(한국어 원문)와 KoreanWordWrap만 가진다.
/// 연관 클래스: LocalizationBindingSource(언어 변경 알림), OpenVisionLanguageService.Tr(번역), KoreanWordWrappingConverter(줄바꿈 제한).
/// </summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TrExtension : MarkupExtension
{
    public TrExtension()
    {
    }

    public TrExtension(string text)
    {
        Text = text;
    }

    // 쉼표 · 중괄호가 든 문구는 위치 인수로 쓸 수 없어 Text="..." 속성으로도 받는다.
    [ConstructorArgument("text")]
    public string Text { get; set; } = string.Empty;

    // 참이면 한글 낱말 중간 줄바꿈을 막는다(LocExtension.KoreanWordWrap과 같은 뜻).
    public bool KoreanWordWrap { get; set; }

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        return new Binding(nameof(LocalizationBindingSource.Revision))
        {
            Source = LocalizationBindingSource.Instance,
            Mode = BindingMode.OneWay,
            Converter = new TrConverter { KoreanWordWrap = KoreanWordWrap, FixedText = Text }
        }.ProvideValue(serviceProvider);
    }
}

/// <summary>
/// 역할: 바인딩된 한국어 문구(동적 문구)를 현재 언어로 옮긴다.
/// 흐름: 값이 문자열이면 Tr로 옮기고, 문자열이 아니면 그대로 돌려준다. FixedText가 있으면 그 문구를 옮긴다(TrExtension용).
/// 상태: KoreanWordWrap 옵션만 가진다.
/// 연관 클래스: OpenVisionLanguageService.Tr. 언어 변경에 따라 다시 계산하려면 LocExtension.RevisionSource를 함께 묶은 MultiBinding으로 쓴다.
/// </summary>
public sealed class TrConverter : IValueConverter, IMultiValueConverter
{
    private static readonly KoreanWordWrappingConverter Wrapper = new();

    public bool KoreanWordWrap { get; set; }

    // 값이 아니라 고정 문구를 옮길 때(TrExtension)만 채운다.
    public string? FixedText { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        object? source = FixedText ?? value;
        if (source is not string korean) return source ?? string.Empty;

        string english = OpenVisionLanguageService.Tr(korean);
        return KoreanWordWrap ? Wrapper.Convert(english, targetType, parameter, culture) : english;
    }

    // values[0]이 옮길 문구, 나머지는 언어 변경 리비전 같은 갱신용 값이다.
    public object Convert(object[] values, Type targetType, object? parameter, CultureInfo culture) =>
        Convert(values.Length == 0 ? null : values[0], targetType, parameter, culture);

    public object[] ConvertBack(object? value, Type[] targetTypes, object? parameter, CultureInfo culture) =>
        targetTypes.Select(_ => Binding.DoNothing).ToArray();

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
