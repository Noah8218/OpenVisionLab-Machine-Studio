using System.Text;

namespace OpenVisionLab.Localization;

/// <summary>한국어 문구의 "을(를)" 같은 조사 표기를 바로 앞 이름의 받침에 맞게 풀어 준다(시안 R5E6).</summary>
public static class KoreanJosa
{
    // (표기, 받침 있음, 받침 없음, ㄹ 받침 예외 사용 여부)
    private static readonly (string Marker, string WithFinal, string WithoutFinal, bool RieulAsNone)[] Rules =
    {
        ("을(를)", "을", "를", false),
        ("이(가)", "이", "가", false),
        ("은(는)", "은", "는", false),
        ("와(과)", "과", "와", false),
        ("으로(로)", "으로", "로", true),
    };

    public static string Resolve(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;

        foreach (var (marker, withFinal, withoutFinal, rieulAsNone) in Rules)
        {
            if (!text.Contains(marker, StringComparison.Ordinal)) continue;

            var sb = new StringBuilder(text.Length);
            var pos = 0;
            while (true)
            {
                var idx = text.IndexOf(marker, pos, StringComparison.Ordinal);
                if (idx < 0) break;
                sb.Append(text, pos, idx - pos);
                var final = FinalOf(text, idx);
                // 판단 불가(영문자 · 기호 · 앞 글자 없음)면 원문을 둔다.
                if (final is null) sb.Append(marker);
                else if (final.Value.HasFinal && !(rieulAsNone && final.Value.IsRieul)) sb.Append(withFinal);
                else sb.Append(withoutFinal);
                pos = idx + marker.Length;
            }
            sb.Append(text, pos, text.Length - pos);
            text = sb.ToString();
        }
        return text;
    }

    private static (bool HasFinal, bool IsRieul)? FinalOf(string text, int markerIndex)
    {
        var i = markerIndex - 1;
        while (i >= 0 && "'\"‘’“”)]〉》".Contains(text[i])) i--;
        if (i < 0) return null;

        var c = text[i];
        if (c >= '가' && c <= '힣')
        {
            var jong = (c - 0xAC00) % 28;
            return (jong != 0, jong == 8);
        }
        // 숫자는 읽는 소리 기준: 영 · 삼 · 육이 받침 있음, 일 · 칠 · 팔은 ㄹ 받침(spec5:608 ⑩).
        if (c >= '0' && c <= '9') return ("013678".Contains(c), "178".Contains(c));
        return null;
    }
}
