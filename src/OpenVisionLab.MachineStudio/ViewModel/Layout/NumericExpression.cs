using System.Globalization;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 역할: 장치 속성 수치 칸의 텍스트를 숫자로 바꾼다. 일반 숫자와 사칙연산 수식(예: 450+80)을 받는다.
/// 흐름: 일반 숫자로 먼저 해석하고, 실패하면 숫자 . + - * / ( ) 공백만 허용하는 재귀 하강 파서로 계산해 소수 둘째 자리로 반올림한다.
/// 상태: 없음(정적 순수 함수).
/// 연관 클래스: LayoutComponentEditorViewModel, CameraCommissioningViewModel.
/// </summary>
internal static class NumericExpression
{
    public static bool TryEvaluate(string? text, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        // 재귀 깊이를 막는다(아주 긴 "----1"·"((((1"은 스택을 넘길 수 있음).
        if (text.Length > 200) return false;
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out var plain))
        {
            value = plain;
            return double.IsFinite(plain);
        }
        foreach (var c in text)
            if (!(char.IsAsciiDigit(c) || c is '.' or '+' or '-' or '*' or '/' or '(' or ')' || char.IsWhiteSpace(c))) return false;
        var pos = 0;
        if (!Expr(text, ref pos, out var result)) return false;
        Skip(text, ref pos);
        if (pos != text.Length || !double.IsFinite(result)) return false;
        value = Math.Round(result, 2, MidpointRounding.AwayFromZero);
        return true;
    }

    private static void Skip(string s, ref int pos) { while (pos < s.Length && char.IsWhiteSpace(s[pos])) pos++; }

    private static bool Expr(string s, ref int pos, out double v)
    {
        if (!Term(s, ref pos, out v)) return false;
        while (true)
        {
            Skip(s, ref pos);
            if (pos >= s.Length || s[pos] is not ('+' or '-')) return true;
            var op = s[pos++];
            if (!Term(s, ref pos, out var r)) return false;
            v = op == '+' ? v + r : v - r;
        }
    }

    private static bool Term(string s, ref int pos, out double v)
    {
        if (!Factor(s, ref pos, out v)) return false;
        while (true)
        {
            Skip(s, ref pos);
            if (pos >= s.Length || s[pos] is not ('*' or '/')) return true;
            var op = s[pos++];
            if (!Factor(s, ref pos, out var r)) return false;
            if (op == '/' && r == 0) return false;
            v = op == '*' ? v * r : v / r;
        }
    }

    private static bool Factor(string s, ref int pos, out double v)
    {
        v = 0;
        Skip(s, ref pos);
        if (pos >= s.Length) return false;
        if (s[pos] is '-' or '+')
        {
            var neg = s[pos++] == '-';
            if (!Factor(s, ref pos, out v)) return false;
            if (neg) v = -v;
            return true;
        }
        if (s[pos] == '(')
        {
            pos++;
            if (!Expr(s, ref pos, out v)) return false;
            Skip(s, ref pos);
            if (pos >= s.Length || s[pos] != ')') return false;
            pos++;
            return true;
        }
        var start = pos;
        while (pos < s.Length && (char.IsAsciiDigit(s[pos]) || s[pos] == '.')) pos++;
        return pos > start && double.TryParse(s.AsSpan(start, pos - start), NumberStyles.Float, CultureInfo.InvariantCulture, out v);
    }
}
