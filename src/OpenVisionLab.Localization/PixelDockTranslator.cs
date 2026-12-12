using System.Reflection;
using System.Text.RegularExpressions;

namespace OpenVisionLab;

/// <summary>
/// 역할: 한국어 문구를 PixelDock 시안의 사전과 번역 규칙으로 영어로 옮긴다.
/// 흐름: 자원 TSV를 한 번 읽어 사전을 만들고, ToEnglish가 i18n-rules.md 규칙 1~10을 순서대로 적용한다.
/// 상태: 읽기 전용 사전만 가진다(상태 없는 정적 클래스, 스레드 안전).
/// 연관 클래스: OpenVisionLanguageService(Tr가 현재 언어에 따라 호출), 자원 PixelDockI18n.tsv · PixelDockI18nDirect.tsv.
/// </summary>
public static partial class PixelDockTranslator
{
    private const string MainResource = "PixelDockI18n.tsv";
    private const string DirectResource = "PixelDockI18nDirect.tsv";
    private const string TestWord = "시험";
    private const string TestAlias = "테스트";

    private static readonly Dictionary<string, string> Map = new(StringComparer.Ordinal);

    static PixelDockTranslator()
    {
        MainKeyCount = AddResource(MainResource);
        int afterMain = Map.Count;
        AddResource(DirectResource);
        DirectAddedCount = Map.Count - afterMain;

        // 화면에는 "시험" 대신 "테스트"를 쓰므로 사전 원문은 두고 별칭 키만 더한다(원문 키가 우선).
        foreach (var pair in Map.Where(p => p.Key.Contains(TestWord, StringComparison.Ordinal)).ToList())
        {
            if (Map.TryAdd(pair.Key.Replace(TestWord, TestAlias, StringComparison.Ordinal), pair.Value)) AliasCount++;
        }
    }

    /// <summary>시안 사전(I18N + GLOSSARY)의 고유 한국어 키 수.</summary>
    public static int MainKeyCount { get; }

    /// <summary>직접 분기 쌍 중 사전에 없어 새로 보태진 키 수.</summary>
    public static int DirectAddedCount { get; }

    /// <summary>"시험" → "테스트" 별칭으로 보태진 키 수.</summary>
    public static int AliasCount { get; }

    /// <summary>사전 전체 키 수(원문 + 직접 쌍 + 별칭).</summary>
    public static int EntryCount => Map.Count;

    public static bool Contains(string korean) => Map.ContainsKey(korean.Trim());

    /// <summary>규칙 1~10으로 옮긴다. 못 옮기면 null. 앞뒤 공백은 결과에 그대로 되붙인다.</summary>
    public static string? ToEnglish(string korean)
    {
        ArgumentNullException.ThrowIfNull(korean);
        var trimmed = korean.AsSpan().Trim();
        if (trimmed.IsEmpty) return null;
        if (trimmed.Length == korean.Length) return Translate(korean);

        string? english = Translate(trimmed.ToString());
        if (english is null) return null;
        int lead = korean.Length - korean.AsSpan().TrimStart().Length;
        return string.Concat(korean.AsSpan(0, lead), english, korean.AsSpan(lead + trimmed.Length));
    }

    private const string ProductKorean = "Machine Studio";
    private const string ProductSian = "PixelDock";

    // 앱 문구 → 시안 원문 되돌림 표. 시안은 브라우저에서 도는 시안이라 "브라우저" · ".json"이 든 문구를 앱 사실에 맞게 바꿔 쓰므로, 사전은 시안 꼴로 찾는다. 구체 문구가 일반 치환보다 앞이다.
    private static readonly (string App, string Sian)[] AppWording =
    [
        ("프로그램 안의 시뮬레이션 체험입니다.", "브라우저 안의 시뮬레이션 체험입니다."),
        ("저장한 레시피는 여기에서 다시 열 수 있습니다.", "저장한 레시피는 이 브라우저에서 다시 열 수 있습니다."),
        ("레시피는 레시피 파일(.ovmachine)로 저장됩니다 · 레시피를 연 뒤 메뉴 파일 › 다른 이름으로 저장", "레시피는 이 브라우저에 저장됩니다 · 파일로 옮기려면 레시피를 연 뒤 메뉴 파일 › 레시피 파일로 저장 (.json)"),
        ("이 PC", "이 브라우저"),
        (".ovmachine", ".json")
    ];

    // 영어 쪽은 대응이 뚜렷한 "browser" · ".json"만 앱 사실에 맞게 바꾼다.
    private static readonly (string Sian, string App)[] AppWordingEnglish = [("this browser", "this PC"), ("browser", "PC"), (".json", ".ovmachine")];

    // 조사: 제품 이름을 바꾸면 받침이 달라져 생기는 어긋남(앱 쪽 조사 → 시안의 "PixelDock" 조사).
    private static readonly (string App, string Sian)[] ProductJosa = [("는", "은"), ("가", "이"), ("를", "을"), ("와", "과")];

    // 원문 그대로 못 찾으면 앱 문구를 시안 원문 꼴(제품 이름 · 조사 · 브라우저 문구)로 되돌려 사전 · 규칙을 적용하고, 얻은 영어를 다시 앱 꼴로 바꾼다.
    private static string? Translate(string text)
    {
        string? english = TranslateRules(text);
        if (english is not null) return english;

        string sian = text;
        foreach (var (app, josa) in ProductJosa) sian = sian.Replace(ProductKorean + app, ProductSian + josa, StringComparison.Ordinal);
        sian = sian.Replace(ProductKorean, ProductSian, StringComparison.Ordinal);
        foreach (var (app, original) in AppWording) sian = sian.Replace(app, original, StringComparison.Ordinal);
        if (ReferenceEquals(sian, text) || sian == text) return null;

        english = TranslateRules(sian);
        if (english is null) return null;
        english = english.Replace(ProductSian, ProductKorean, StringComparison.Ordinal);
        foreach (var (browser, app) in AppWordingEnglish) english = english.Replace(browser, app, StringComparison.Ordinal);
        return english;
    }

    private static string? TranslateRules(string text)
    {
        // 규칙 1: 사전 정확 일치
        if (Map.TryGetValue(text, out var exact)) return exact;

        // 규칙 2: "다음: " — 나머지가 못 옮겨지면 전체가 null(다른 규칙으로 넘어가지 않는다)
        if (text.StartsWith("다음: ", StringComparison.Ordinal))
        {
            string? rest = Translate(text[4..]);
            return rest is null ? null : "Next: " + rest;
        }

        // 규칙 3: "X 삭제"
        var m = DeleteRegex().Match(text);
        if (m.Success) return "Delete " + Or(m.Groups[1].Value);

        // 규칙 4: "X 기록에 남지 않는 시험 실행" ("테스트 실행" 꼴도 받는다)
        m = UnrecordedRegex().Match(text);
        if (m.Success) return "Unrecorded test run: " + Or(m.Groups[1].Value);

        // 규칙 5: 유닛 · 장치 · 스텝 개수(1이면 단수형)
        m = CountsRegex().Match(text);
        if (m.Success)
        {
            string u = m.Groups[1].Value, d = m.Groups[2].Value, s = m.Groups[3].Value;
            return $"{u} {(u == "1" ? "unit" : "units")} · {d} {(d == "1" ? "device" : "devices")} · {s} {(s == "1" ? "step" : "steps")}";
        }

        // 규칙 6~8
        m = SimilarLineRegex().Match(text);
        if (m.Success) return $"Pick a similar line · {m.Groups[1].Value} examples";
        m = RecipeExamplesRegex().Match(text);
        if (m.Success) return $"Recipe examples ({m.Groups[1].Value})";
        m = RecipeLibraryRegex().Match(text);
        if (m.Success) return $"Example library ({m.Groups[1].Value})…";

        // 규칙 9: "5개" → "5"
        m = CountOnlyRegex().Match(text);
        if (m.Success) return m.Groups[1].Value;

        // 규칙 10: 끝 접미(숫자 · (N) · … · → · ON · OFF)는 그대로 두고 앞부분만 사전에서 찾는다
        m = SuffixRegex().Match(text);
        if (m.Success && Map.TryGetValue(m.Groups[1].Value, out var head)) return head + m.Groups[2].Value;

        return null;
    }

    private static string Or(string korean) => Translate(korean) ?? korean;

    private static int AddResource(string name)
    {
        var assembly = typeof(PixelDockTranslator).Assembly;
        string resource = assembly.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("." + name, StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"임베디드 자원을 찾을 수 없습니다: {name}");
        using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
        int added = 0, lineNumber = 0;
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            lineNumber++;
            if (line.Length == 0) continue;
            string[] cells = line.Split('\t');
            if (cells.Length != 2) throw new InvalidDataException($"{name} {lineNumber}행: 열이 2개가 아닙니다({cells.Length}개).");
            // 시안 TSV는 값 안의 탭 · 줄바꿈을 \t · \n 두 글자로 적어 두었다.
            if (Map.TryAdd(Unescape(cells[0]), Unescape(cells[1]))) added++;
        }

        return added;
    }

    private static string Unescape(string value) => value.Replace("\\n", "\n", StringComparison.Ordinal).Replace("\\t", "\t", StringComparison.Ordinal);

    [GeneratedRegex("^(.+) 삭제$")]
    private static partial Regex DeleteRegex();

    [GeneratedRegex("^(.+) 기록에 남지 않는 (?:시험|테스트) 실행$")]
    private static partial Regex UnrecordedRegex();

    [GeneratedRegex("^([0-9]+)개 유닛 · ([0-9]+)개 장치 · ([0-9]+)개 스텝$")]
    private static partial Regex CountsRegex();

    [GeneratedRegex("^비슷한 라인 고르기 · 예제 ([0-9]+)개$")]
    private static partial Regex SimilarLineRegex();

    [GeneratedRegex("^레시피 예제 ([0-9]+)개$")]
    private static partial Regex RecipeExamplesRegex();

    [GeneratedRegex("^레시피 예제 \\(([0-9]+)종\\)…$")]
    private static partial Regex RecipeLibraryRegex();

    [GeneratedRegex("^([0-9]+)개$")]
    private static partial Regex CountOnlyRegex();

    [GeneratedRegex("^(.*?)((?:\\s*(?:\\([0-9]+\\)|…|→|ON|OFF|[0-9]+))+)$")]
    private static partial Regex SuffixRegex();
}
