using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>
/// 역할: 한국어 어절이 줄 끝에서 갈라지지 않게("넣 / 으세요") 표시 문자열에만 보이지 않는 WORD JOINER(U+2060)를 넣는다. 줄은 공백에서만 바뀐다.
///   한글 앞뒤에 붙은 공백 아닌 글자(숫자 · 영문 · 문장 부호)까지 묶어 "7장을" · "300.0mm"도 갈라지지 않는다. 한글이 없는 영어 문장은 그대로다.
///   칸보다 긴 어절은 TextWrapping.Wrap이 칸 끝에서 자른다.
/// 선택: keepBracketsTogether = [단추 이름] · (괄호 설명) 안의 공백을 줄 바꿈 없는 공백(U+00A0)으로 바꿔 묶음 전체를 한 줄에 둔다.
///   keepMiddleDotWithPrevious = " · " 앞 공백을 U+00A0으로 바꿔 줄이 바뀔 때 "·"가 다음 줄 맨 앞에 오지 않게 한다.
/// 쓰는 법: (1) 문자열 함수 WrapKoreanPhrases, (2) 변환기 OvlPhraseWrapConverter, (3) TextBlock 첨부 속성 ovl:OvlText.PhraseWrap="True"(묶음 · 가운뎃점 옵션 둘 다 켬).
///   테마 컨트롤(OvlPropertyRow 오류 문구 · 이름, OvlSection 머리)은 (3)을 기본으로 켠다. 앱의 KoreanPhraseWrappingConverter도 이 함수를 부른다(같은 구현).
/// 주의: 표시 글자에 U+2060 · U+00A0이 들어간다. 글을 비교하는 시험 · 코드는 StripWrapMarks로 되돌린 뒤 비교한다.
///   (3)은 바꾼 TextBlock의 AutomationProperties.Name이 비어 있으면 원문을 넣어 화면 읽기 프로그램이 표시용 글자를 읽지 않게 한다.
/// </summary>
public static class OvlText
{
    public const char WordJoiner = '⁠';
    public const char NoBreakSpace = ' ';

    private static readonly Regex Boundary = new(@"(?<=[가-힣])(?=[^\s⁠])|(?<=[^\s⁠])(?=[가-힣])", RegexOptions.CultureInvariant);
    private static readonly Regex Bracketed = new(@"\[[^\[\]\r\n]*\]|\([^()\r\n]*\)", RegexOptions.CultureInvariant);

    public static readonly DependencyProperty PhraseWrapProperty = DependencyProperty.RegisterAttached(
        "PhraseWrap", typeof(bool), typeof(OvlText), new FrameworkPropertyMetadata(false, OnPhraseWrapChanged));

    // PhraseWrap이 켜진 TextBlock의 Text를 자기 자신에서 읽어 오는 내부 속성. Text가 바뀌면(바인딩 · 템플릿 바인딩 포함) 다시 감싼다.
    private static readonly DependencyProperty SourceTextProperty = DependencyProperty.RegisterAttached(
        "SourceText", typeof(string), typeof(OvlText), new FrameworkPropertyMetadata(null, OnSourceTextChanged));

    // 이 클래스가 마지막으로 넣은 자동화 이름(화면이 직접 준 이름과 구분).
    private static readonly DependencyProperty SyncedNameProperty = DependencyProperty.RegisterAttached(
        "SyncedName", typeof(string), typeof(OvlText), new FrameworkPropertyMetadata(null));

    public static bool GetPhraseWrap(DependencyObject element) => (bool)element.GetValue(PhraseWrapProperty);

    public static void SetPhraseWrap(DependencyObject element, bool value) => element.SetValue(PhraseWrapProperty, value);

    /// <summary>어절 안 줄바꿈을 막는 표시용 글을 만든다. 같은 글에 두 번 적용해도 결과가 같다.</summary>
    public static string WrapKoreanPhrases(string text, bool keepBracketsTogether = false, bool keepMiddleDotWithPrevious = false)
    {
        text = Boundary.Replace(text, WordJoiner.ToString());
        if (keepMiddleDotWithPrevious) text = text.Replace(" · ", NoBreakSpace + "· ", StringComparison.Ordinal);
        return keepBracketsTogether ? Bracketed.Replace(text, match => match.Value.Replace(' ', NoBreakSpace)) : text;
    }

    /// <summary>표시용 글에서 U+2060을 빼고 U+00A0을 보통 공백으로 되돌린다(원문에 U+00A0이 있었다면 그것도 공백이 된다).</summary>
    public static string StripWrapMarks(string text) => text.Replace(WordJoiner.ToString(), string.Empty, StringComparison.Ordinal).Replace(NoBreakSpace, ' ');

    private static void OnPhraseWrapChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock block) return;
        if (e.NewValue is true)
            BindingOperations.SetBinding(block, SourceTextProperty, new Binding { Path = new PropertyPath(TextBlock.TextProperty), RelativeSource = RelativeSource.Self, Mode = BindingMode.OneWay });
        else
            BindingOperations.ClearBinding(block, SourceTextProperty);
    }

    private static void OnSourceTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock block || !GetPhraseWrap(block) || e.NewValue is not string text) return;
        string wrapped = WrapKoreanPhrases(text, keepBracketsTogether: true, keepMiddleDotWithPrevious: true);
        if (wrapped == text) return;
        // SetCurrentValue: Text의 바인딩 · 템플릿 바인딩을 지우지 않는다. 바뀐 글이 다시 들어와도 결과가 같아 한 번에 멈춘다.
        block.SetCurrentValue(TextBlock.TextProperty, wrapped);
        string plain = StripWrapMarks(wrapped);
        string current = AutomationProperties.GetName(block);
        if (string.IsNullOrEmpty(current) || current == (string?)block.GetValue(SyncedNameProperty))
        {
            block.SetValue(AutomationProperties.NameProperty, plain);
            block.SetValue(SyncedNameProperty, plain);
        }
    }
}

/// <summary>
/// 역할: OvlText.WrapKoreanPhrases를 바인딩 변환기로 쓴다. Inner가 있으면 그 변환(예: 번역)을 먼저 하고 결과를 묶는다.
/// 앱의 KoreanPhraseWrappingConverter와 같은 속성 · 같은 결과다(기본값: 묶음 · 가운뎃점 옵션 꺼짐).
/// </summary>
public sealed class OvlPhraseWrapConverter : IValueConverter
{
    public IValueConverter? Inner { get; set; }
    public bool KeepBracketsTogether { get; set; }
    public bool KeepMiddleDotWithPrevious { get; set; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        object? source = Inner is null ? value : Inner.Convert(value, targetType, parameter, culture);
        return source is string text ? OvlText.WrapKoreanPhrases(text, KeepBracketsTogether, KeepMiddleDotWithPrevious) : source ?? string.Empty;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
}
