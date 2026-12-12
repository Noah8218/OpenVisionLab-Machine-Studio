using System.Globalization;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>Ghost 편차 초안의 원값(영상 px · 각도 · 배율 %). 모르는 값은 null이며 계산에서 복사 제외된다.</summary>
public sealed record GhostDraftValues(double? X, double? Y, double? Angle, double? Tilt, double? Gain);

/// <summary>초안을 만든 원본 영상 정보. 분해능(mm/px)이 없으면 px 값을 mm로 바꿀 수 없다.</summary>
public sealed record GhostDraftSource(string InputId, string Hash, string Camera, double? PitchMmPerPx, double? PitchYMmPerPx, string Kind, string Provenance)
{
    /// <summary>"카메라 · 입력 ID · 해시 앞 12자 · 분해능" 한 줄. 화면과 저장되는 출처 요약이 같은 문자열을 쓴다.</summary>
    public string Summary => string.Join(" · ", Camera, InputId, Hash.Length > 12 ? Hash[..12] : Hash, PitchText);

    private string PitchText => PitchMmPerPx is null && PitchYMmPerPx is null ? "—"
        : PitchMmPerPx == PitchYMmPerPx ? $"{GhostProposal.Format(PitchMmPerPx!.Value)} mm/px"
        : $"{(PitchMmPerPx is { } x ? GhostProposal.Format(x) : "—")} × {(PitchYMmPerPx is { } y ? GhostProposal.Format(y) : "—")} mm/px";
}

/// <summary>
/// 레시피 밖에 보관하는 임시 조건 초안 1건. 이름과 AddedConditionId만 보관소를 통해 바뀐다.
/// </summary>
public sealed class GhostDraft : ViewModelBase
{
    private string _name;
    private string? _addedConditionId;

    internal GhostDraft(string id, string recipeId, string name, GhostDraftValues values, GhostDraftSource source, DateTimeOffset createdAt)
    {
        Id = id;
        RecipeId = recipeId;
        _name = name;
        Values = values;
        Source = source;
        CreatedAt = createdAt;
    }

    public string Id { get; }
    public string RecipeId { get; }
    public string Name { get => _name; internal set => SetProperty(ref _name, value); }
    public GhostDraftValues Values { get; }
    public GhostDraftSource Source { get; }
    public DateTimeOffset CreatedAt { get; }
    /// <summary>이 초안으로 만든 새 촬영 조건 ID. null이면 아직 추가하지 않았다.</summary>
    public string? AddedConditionId { get => _addedConditionId; internal set => SetProperty(ref _addedConditionId, value); }
}

/// <summary>제안 표 한 줄. Proposed는 새 조건에 넣을 값이며 복사 제외 행은 null이다.</summary>
public sealed record GhostProposalRow(string Key, string OriginalText, double? Proposed, string Unit, bool Applied, string Basis)
{
    public string NameText => OpenVisionLanguageService.T($"CaptureCond.Item.{Key}");
    public string ProposedText => Proposed is { } value ? $"{GhostProposal.Format(value)} {Unit}" : "—";
    public string StateText => OpenVisionLanguageService.T(Applied ? "Ghost.Applied" : "Ghost.Excluded");
    public double RowOpacity => Applied ? 1 : 0.5;
}

/// <summary>초안 원값에서 새 촬영 조건 제안값을 계산하는 순수 함수. 범위는 CaptureConditionItems.All을 쓴다.</summary>
public static class GhostProposal
{
    public static IReadOnlyList<GhostProposalRow> Compute(GhostDraftValues v, GhostDraftSource s) =>
    [
        Make("wpDx", v.X, " px", PitchScale(s.PitchMmPerPx), "Ghost.Basis.Pitch", s.PitchMmPerPx),
        Make("wpDz", v.Y, " px", PitchScale(s.PitchYMmPerPx), "Ghost.Basis.Pitch", s.PitchYMmPerPx),
        Make("yaw", v.Angle, "°", x => x, "Ghost.Basis.Direct", null),
        // tilt는 영상 투영과 제품 기울기 모델이 달라 값이 있어도 복사하지 않는다.
        new GhostProposalRow("tilt", Original(v.Tilt, "°"), null, Item("tilt").Unit, false, OpenVisionLanguageService.T("Ghost.Basis.Tilt")),
        Make("gain", v.Gain, " %", x => x / 100, "Ghost.Basis.Gain", null),
    ];

    internal static string Format(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static CaptureConditionItem Item(string key) => CaptureConditionItems.All.Single(item => item.Key == key);

    private static string Original(double? raw, string unit) => raw is { } value ? Format(value) + unit : "—";

    private static Func<double, double>? PitchScale(double? pitch) =>
        pitch is { } p && double.IsFinite(p) && p > 0 ? x => x * p : null;

    private static GhostProposalRow Make(string key, double? raw, string rawUnit, Func<double, double>? convert, string basisKey, double? basisArg)
    {
        var item = Item(key);
        var original = Original(raw, rawUnit);
        GhostProposalRow Excluded(string basisText) => new(key, original, null, item.Unit, false, basisText);
        if (raw is null) return Excluded(OpenVisionLanguageService.T("Ghost.Basis.NoValue"));
        if (!double.IsFinite(raw.Value)) return Excluded(OpenVisionLanguageService.T("Ghost.Basis.NotFinite"));
        if (convert is null) return Excluded(OpenVisionLanguageService.T("Ghost.Basis.NoPitch"));
        var value = convert(raw.Value);
        if (!double.IsFinite(value)) return Excluded(OpenVisionLanguageService.T("Ghost.Basis.NotFinite"));
        if (value < item.Min || value > item.Max)
            return Excluded(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Ghost.Basis.OutOfRange"),
                Format(value), item.Unit, Format(item.Min), Format(item.Max)));
        var basis = basisArg is { } arg
            ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(basisKey), Format(arg))
            : OpenVisionLanguageService.T(basisKey);
        return new GhostProposalRow(key, original, value, item.Unit, true, basis);
    }
}

/// <summary>
/// 역할: Ghost 편차 초안을 레시피(프로젝트) 단위 키로 나눠 보관한다. 생산자(장면 겹쳐 보기의 새 실험 초안 복사)가 Add를 부른다.
/// 상태: RecipeId별 초안 목록. 연관: GhostDraftViewModel(표시 · 새 조건 추가), CaptureConditionEditorViewModel(조건 목록 쓰기).
/// </summary>
public sealed class GhostDraftStore
{
    public const int MaxNameLength = 60;

    private readonly Func<string> _recipeIdProvider;
    // shortcut: 메모리 보관 — 앱 종료 시 사라짐, 앱 사용자 데이터 저장소가 생기면 옮긴다
    private readonly Dictionary<string, List<GhostDraft>> _byRecipe = new(StringComparer.Ordinal);

    public GhostDraftStore(Func<string> recipeIdProvider) => _recipeIdProvider = recipeIdProvider;

    /// <summary>생산자가 Add 뒤에 보여 줄 안내 문구.</summary>
    public static string CopiedMessage => OpenVisionLanguageService.T("Ghost.Copied");

    /// <summary>현재 레시피의 초안(만든 순서).</summary>
    public IReadOnlyList<GhostDraft> List() =>
        _byRecipe.TryGetValue(_recipeIdProvider(), out var list) ? list.ToArray() : Array.Empty<GhostDraft>();

    /// <summary>현재 레시피에 초안을 추가한다. 이름 "Ghost 편차 초안 n", ID "GD-n"의 n은 레시피별 순번이다.</summary>
    public GhostDraft Add(GhostDraftSource source, GhostDraftValues values)
    {
        var recipeId = _recipeIdProvider();
        if (!_byRecipe.TryGetValue(recipeId, out var list)) _byRecipe[recipeId] = list = [];
        var n = list.Count + 1;
        var name = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Ghost.DefaultName"), n);
        var draft = new GhostDraft($"GD-{n.ToString(CultureInfo.InvariantCulture)}", recipeId, name, values, source, DateTimeOffset.Now);
        list.Add(draft);
        return draft;
    }

    /// <summary>이름을 1~60자(앞뒤 공백 제외)로 바꾼다. 범위를 벗어나면 바꾸지 않고 false.</summary>
    public bool Rename(GhostDraft draft, string name)
    {
        var trimmed = name.Trim();
        if (trimmed.Length is 0 or > MaxNameLength) return false;
        draft.Name = trimmed;
        return true;
    }

    public void MarkAdded(GhostDraft draft, string conditionId) => draft.AddedConditionId = conditionId;
}
