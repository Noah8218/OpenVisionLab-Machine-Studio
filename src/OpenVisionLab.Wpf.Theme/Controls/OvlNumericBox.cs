using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace OpenVisionLab.MachineStudio.Theme;

/// <summary>
/// 역할: 숫자 하나와 단위를 받는 입력 칸. ui:NumberBox와 "TextBox + 단위 TextBlock" 조립을 대신한다.
///   숫자는 오른쪽 맞춤이고 단위 자리는 폭이 고정(Ovl.Size.UnitColumn)이라 여러 줄의 숫자 끝이 한 줄로 맞는다. 단위가 없어도 자리는 비워 둔다(맞춤 유지).
/// 흐름: 사용자가 글을 고칠 때마다 해석 결과로 IsInvalid만 갱신한다 → Enter 또는 포커스를 잃을 때 해석된 값이 범위 안이면 Value에 반영하고 Decimals 형식으로 다시 쓴다.
///   다만 포커스를 받은 뒤 글이 그대로면(사용자가 고치지 않음) Enter · 포커스 잃음은 아무것도 반영하지 않고, 해석한 값이 지금 Value와 같으면 사용자가 쓴 글을 그대로 둔다.
///   그래서 "0.30"처럼 형식과 다른 글이 들어 있는 칸을 지나가기만 해도 "0.3"으로 바뀌지 않는다(글을 문자열 모델에 직접 묶은 칸이 고치지 않은 값을 초안으로 만들지 않게).
///   ↑ ↓는 Step만큼 바꾸되 Minimum · Maximum 안으로 자르고 바로 Value에 반영한다. Esc는 글을 지금 Value로 되돌린다(되돌릴 것이 없으면 Esc를 넘겨 대화상자가 닫히게 둔다).
/// 묶는 법: 숫자 모델은 Value(double?)에 묶는다. 문자열 모델은 Text에 묶고 Value는 두지 않는다(이때 Value는 사용자가 고친 값의 해석 결과만 담는다).
/// 해석: 문화권과 무관하게 InvariantCulture(소수점 '.', 천 단위 구분 없음). 빈 글은 Value = null(유효). 숫자가 아니거나 범위 밖이면 IsInvalid = true이고 Value는 마지막 유효 값을 유지한다.
///   Value가 밖에서 범위 밖 값으로 바뀌어도 자르지 않고 그대로 보이며 IsInvalid로 표시한다(모델 값을 몰래 바꾸지 않는다).
/// 템플릿 부품: PART_ContentHost(ScrollViewer, TextBox 표준), PART_Unit(TextBlock, 단위 자리).
/// 상태 모양(Generic.xaml): 평소 field-bg · 올림 field-hover · 포커스 panel + cta-bg 테두리 + 2px 고리 · 바꾼 값(ovl:OvlPropertyRow.IsDirty) accent-tint + cta-bg 글자 600 ·
///   오류(IsInvalid · Validation.HasError · ovl:OvlPropertyRow.HasError) bad 테두리 + 1px 고리 · 읽기 전용 바탕 없음 · 꺼짐 dis-*.
/// </summary>
[TemplatePart(Name = "PART_ContentHost", Type = typeof(ScrollViewer))]
[TemplatePart(Name = "PART_Unit", Type = typeof(TextBlock))]
public class OvlNumericBox : TextBox
{
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double?), typeof(OvlNumericBox),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((OvlNumericBox)d).ShowValue()));

    public static readonly DependencyProperty UnitProperty = DependencyProperty.Register(
        nameof(Unit), typeof(string), typeof(OvlNumericBox), new FrameworkPropertyMetadata(null));

    /// <summary>소수 자리 수. 0 이상이면 그 자리로 고정해 보이고(예: 1 → "120.0"), -1이면 값 그대로의 가장 짧은 표기다.</summary>
    public static readonly DependencyProperty DecimalsProperty = DependencyProperty.Register(
        nameof(Decimals), typeof(int), typeof(OvlNumericBox), new FrameworkPropertyMetadata(-1, (d, _) => ((OvlNumericBox)d).ShowValue()));

    public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(
        nameof(Minimum), typeof(double), typeof(OvlNumericBox), new FrameworkPropertyMetadata(double.NegativeInfinity, (d, _) => ((OvlNumericBox)d).Revalidate()));

    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(OvlNumericBox), new FrameworkPropertyMetadata(double.PositiveInfinity, (d, _) => ((OvlNumericBox)d).Revalidate()));

    public static readonly DependencyProperty StepProperty = DependencyProperty.Register(
        nameof(Step), typeof(double), typeof(OvlNumericBox), new FrameworkPropertyMetadata(1d), value => value is double step && double.IsFinite(step) && step > 0);

    private static readonly DependencyPropertyKey IsInvalidPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(IsInvalid), typeof(bool), typeof(OvlNumericBox), new FrameworkPropertyMetadata(false));

    public static readonly DependencyProperty IsInvalidProperty = IsInvalidPropertyKey.DependencyProperty;

    // 포커스를 받을 때의 글. 포커스를 잃거나 Enter일 때 이 글과 같으면 사용자가 고치지 않은 것이다.
    private string? _textAtFocus;

    static OvlNumericBox()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(OvlNumericBox), new FrameworkPropertyMetadata(typeof(OvlNumericBox)));
    }

    public double? Value { get => (double?)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public string? Unit { get => (string?)GetValue(UnitProperty); set => SetValue(UnitProperty, value); }
    public int Decimals { get => (int)GetValue(DecimalsProperty); set => SetValue(DecimalsProperty, value); }
    public double Minimum { get => (double)GetValue(MinimumProperty); set => SetValue(MinimumProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public double Step { get => (double)GetValue(StepProperty); set => SetValue(StepProperty, value); }

    /// <summary>지금 글이 숫자가 아니거나 Minimum · Maximum 밖이면 true. 오류 모양과 화면 읽기 프로그램 알림의 근거다.</summary>
    public bool IsInvalid => (bool)GetValue(IsInvalidProperty);

    /// <summary>글을 InvariantCulture로 해석한다. 빈 글은 null(유효)이다. 범위는 보지 않는다.</summary>
    public static bool TryParse(string? text, out double? value)
    {
        value = null;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (!double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) || !double.IsFinite(parsed)) return false;
        value = parsed;
        return true;
    }

    /// <summary>값을 Decimals 형식의 InvariantCulture 글로 바꾼다. -0은 0으로 쓴다.</summary>
    public string Format(double? value)
    {
        if (value is not double number) return string.Empty;
        if (number == 0) number = 0;
        int decimals = Decimals;
        return decimals >= 0
            ? number.ToString("F" + Math.Min(decimals, 15).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)
            : number.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 지금 글을 해석해 유효하면 Value에 반영하고 형식대로 다시 쓴다. Decimals가 0 이상이면 그 자리로 반올림(0.5는 0에서 먼 쪽)해 반영하므로 보이는 글과 Value가 같다.
    /// 유효하지 않으면 Value를 그대로 두고 false.
    /// </summary>
    public bool Commit()
    {
        if (!TryParse(Text, out double? parsed) || !InRange(parsed))
        {
            SetValue(IsInvalidPropertyKey, true);
            return false;
        }
        double? rounded = parsed is double number && Decimals >= 0 ? Math.Round(number, Math.Min(Decimals, 15), MidpointRounding.AwayFromZero) : parsed;
        // 해석한 값이 지금 Value와 같고 반올림도 없으면 반영할 것이 없다: 사용자가 쓴 글("0.30" 등)을 형식대로 다시 쓰지 않는다.
        if (Nullable.Equals(rounded, parsed) && Nullable.Equals(rounded, Value))
        {
            SetValue(IsInvalidPropertyKey, false);
            return true;
        }
        SetCurrentValueAndShow(rounded);
        return true;
    }

    /// <summary>Step × direction만큼 바꾸고 범위 안으로 자른다. 글이 유효하지 않으면 마지막 Value(없으면 0)에서 시작한다.</summary>
    public void StepBy(int direction)
    {
        double start = TryParse(Text, out double? typed) && typed is double fromText ? fromText : Value ?? 0;
        double next = start + direction * Step;
        next = Decimals >= 0 ? Math.Round(next, Math.Min(Decimals, 15), MidpointRounding.AwayFromZero) : Math.Round(next, 10);
        next = Math.Clamp(next, Math.Min(Minimum, Maximum), Math.Max(Minimum, Maximum));
        SetCurrentValueAndShow(next);
    }

    protected override void OnTextChanged(TextChangedEventArgs e)
    {
        base.OnTextChanged(e);
        // 포커스 밖에서 바뀐 글(바인딩 · 코드)은 사용자 입력이 아니므로 비교 기준이 된다.
        if (!IsKeyboardFocusWithin) _textAtFocus = Text;
        Revalidate();
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        _textAtFocus = Text;
    }

    /// <summary>포커스를 받은 뒤(또는 포커스 밖에서 마지막으로 바뀐 뒤) 사용자가 글을 고쳤으면 true.</summary>
    private bool IsEditedByUser => !string.Equals(Text, _textAtFocus, StringComparison.Ordinal);

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (!IsReadOnly && IsEnabled)
        {
            switch (e.Key)
            {
                case Key.Up:
                    StepBy(1);
                    SelectAll();
                    e.Handled = true;
                    return;
                case Key.Down:
                    StepBy(-1);
                    SelectAll();
                    e.Handled = true;
                    return;
                case Key.Enter:
                    // Enter는 넘긴다(대화상자 기본 단추가 받도록). 사용자가 고친 글만 먼저 반영한다.
                    if (IsEditedByUser && Commit()) _textAtFocus = Text;
                    break;
                case Key.Escape when Text != Format(Value):
                    ShowValue();
                    SelectAll();
                    e.Handled = true;
                    return;
            }
        }
        base.OnPreviewKeyDown(e);
    }

    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        // 고치지 않은 칸은 지나가기만 해도 글 · 값을 건드리지 않는다.
        if (!IsReadOnly && IsEditedByUser) Commit();
        _textAtFocus = Text;
    }

    private void SetCurrentValueAndShow(double? value)
    {
        // Value가 같으면 변경 콜백이 오지 않으므로 글은 직접 다시 쓴다.
        SetCurrentValue(ValueProperty, value);
        ShowValue();
    }

    private void ShowValue()
    {
        string text = Format(Value);
        if (Text != text) SetCurrentValue(TextProperty, text);
        Revalidate();
    }

    private void Revalidate()
    {
        bool valid = TryParse(Text, out double? parsed) && InRange(parsed);
        SetValue(IsInvalidPropertyKey, !valid);
    }

    private bool InRange(double? value) => value is not double number || (number >= Minimum && number <= Maximum);
}
