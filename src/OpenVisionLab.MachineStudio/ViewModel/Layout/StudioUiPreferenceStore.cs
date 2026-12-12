using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed record TaskTimerResult(DateTimeOffset CompletedUtc, long ElapsedMilliseconds, int Clicks);
public sealed record WorkspaceDockPreference(bool? Right, bool? Open, double? RightWidth, double? BottomHeight, double? LeftWidth, bool? LeftOpen, bool? SidePanesSwapped = null, double? InspectorWidth = null, bool? InspectorOpen = null,
    bool? SceneMinimap = null, bool? SceneMinimapLarge = null);
public sealed record SimulationCardFolds(bool Summary, bool Progress, bool SelectedDevice, bool DeviceList, bool RecentCapture);
public sealed record WorkspaceLayoutPreference(int Version, string Layout);
/// <summary>[보기 설정] → [이 공정 시점 기억]으로 남긴 장면 시점. Oblique가 참이면 3D 궤도 값(Yaw·Pitch·Distance·Target), 평면도면 Zoom·Pan을 쓴다. Geometry는 기억할 때의 유닛 장치 구성이며 다르면 쓰지 않는다.</summary>
public sealed record SceneViewBookmark(bool Oblique, double Yaw, double Pitch, double Distance, double TargetX, double TargetY, double TargetZ, double Zoom, double PanX, double PanY, string Geometry);

/// <summary>사용자 PC에 남기는 화면 설정. 다음 묶음에서 필드를 더한다(저장 시 읽은 값에 덮어써 다른 필드를 지우지 않는다).</summary>
public sealed record StudioUiPreferences
{
    public static readonly int[] AllowedSnapSteps = [0, 1, 5, 10, 50];

    /// <summary>격자 스냅 mm(0 = 끔). spec5:641 pixeldock-snap.</summary>
    public int SnapStep { get; init; } = 10;

    /// <summary>장비 배치 단축키 힌트 띠의 [안내 숨기기]. spec5:662 pixeldock-hint-off.</summary>
    public bool EquipmentHintHidden { get; init; }

    /// <summary>장치 라이브러리 팔레트 접힘. spec5:703 pixeldock-lib-off.</summary>
    public bool LibraryCollapsed { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<TaskTimerResult>? TaskTimerHistory { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ConfirmBeforeRun { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SimulationCardFolds? SimulationFolds { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? SequenceMiniOpen { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? SequenceDockExpanded { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? SequenceDockRight { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? SequenceDockRightWidth { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? SequenceDockHeight { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SimulationStepListHeight { get; init; }

    /// <summary>
    /// 시뮬레이션 화면 아래 [단계 목록] 칸(simulation.steps)과 오른쪽 장치 칸(simulation.devices)의 열림. null은 닫힘이다(사용자 결정 2026-12-05).
    /// 두 칸을 함께 열던 예전 값(WorkspaceDocks["simulation"].LeftOpen)과 저장한 도킹 배치의 칸 표시는 읽지 않는다. 그래서 예전에 열어 둔 사용자도 처음에는 닫힌 채 시작한다.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? SimulationStepListOpen { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? SimulationDevicesOpen { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, WorkspaceDockPreference>? WorkspaceDocks { get; init; }

    /// <summary>
    /// 하단 패널 열림. 사용자가 한 번 열거나 닫으면 장비 배치 · 공정 · 시뮬레이션 · 실험 단계가 같은 값을 쓴다(시안 dockPref).
    /// null이면 아직 조작하지 않은 것이며 작업 영역별 값(WorkspaceDocks.Open)이나 단계 기본값을 쓴다. 검사 · 결과는 이 값을 쓰지 않는다.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? DockOpen { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, WorkspaceLayoutPreference>? DockLayouts { get; init; }

    /// <summary>공정(유닛)별 기억 시점. 키는 "레시피 Id/유닛 Id"이며 레시피 파일에는 쓰지 않는다.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, SceneViewBookmark>? SceneViewBookmarks { get; init; }

    // 통합 설정 창(v20) 값. null은 "아직 고르지 않음"이며 읽는 쪽이 기본값을 쓴다(StudioSettingsViewModel).
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ShowAttention { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? AutoOpenCauseCard { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? TimingFollowsFailure { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ConfirmDeleteDeviceStep { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ConfirmClearResults { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ConfirmEditWhileRun { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LayoutPerMode { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RecentRecipeCount { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RunHistoryKeep { get; init; }

    /// <summary>"start" 또는 "last".</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StartScreen { get; init; }

    /// <summary>
    /// 색상 팔레트 Id(OvlPalettes). null은 기본 팔레트이며 기본을 고르면 null로 쓴다. 테마 모드는 저장하지 않는다(설계 결정 2026-12-05).
    /// 모르는 Id는 읽는 쪽이 기본 팔레트로 쓰고 이 값은 그대로 둔다. 다른 버전이 쓴 값일 수 있어 다른 필드를 저장할 때도 지우지 않는다.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ThemePalette { get; init; }
}

/// <summary>설정 폴더의 ui-preferences.json 하나를 읽고 쓴다. 읽기 실패는 기본값, 쓰기 실패는 무시한다.</summary>
/// <remarks>
/// 작업 탭을 바꿀 때마다 도킹 배치를 읽고 저장하느라 파일을 다시 읽고 역직렬화했다(2026-12-05 탭 전환 측정).
/// 그래서 이 인스턴스가 마지막으로 읽거나 쓴 내용을 두고, 파일의 LastWriteTimeUtc · Length가 그대로면 다시 해석하지 않는다.
/// 다른 인스턴스 · 다른 프로세스 · 시험이 파일을 직접 바꾸면 시각이나 길이가 바뀌어 다음 Read가 새 내용을 읽는다.
/// 시각이 같은 틱 안에서 바뀌어 구별되지 않을 수 있는 동안(마지막 쓰기 뒤 <see cref="RacyWindow"/> 이내에 확인한 값)은 파일 글을 다시 읽어 비교한다.
/// 돌려주는 값은 매번 새 사본이다. 호출하는 쪽이 받은 사전(WorkspaceDocks 등)을 고쳐 쓰므로 캐시와 객체를 나누면 안 된다.
/// </remarks>
public sealed class StudioUiPreferenceStore
{
    public const string FileName = "ui-preferences.json";

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    // NTFS 쓰기 시각은 시스템 시계 틱 단위로 기록되어 같은 틱 안의 두 쓰기를 구별하지 못할 수 있다. 틱(최대 약 16 ms)보다 넉넉히 잡는다.
    private static readonly TimeSpan RacyWindow = TimeSpan.FromSeconds(1);

    private readonly string _filePath;
    private readonly object _cacheGate = new();
    private CachedPreferences? _cache;

    // Trusted: 확인한 시각이 마지막 쓰기보다 RacyWindow 넘게 뒤라, 그 뒤의 쓰기는 반드시 다른 시각을 남긴다.
    private sealed record CachedPreferences(DateTime LastWriteUtc, long Length, string Text, StudioUiPreferences Value, bool Trusted);

    public StudioUiPreferenceStore(string filePath) => _filePath = Path.GetFullPath(filePath);

    // OpenVisionLanguageService.GetConfigDirectory는 private이라 같은 설정 폴더 규칙을 여기 한 곳에 둔다(MainViewModel.GetRecentRecipeListPath도 사용).
    public static string ConfigDirectory()
    {
        var smokeDirectory = Environment.GetEnvironmentVariable("OPENVISIONLAB_MACHINE_STUDIO_SMOKE_CONFIG_DIR");
        return !string.IsNullOrWhiteSpace(smokeDirectory) ? Path.GetFullPath(smokeDirectory)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OpenVisionLab", "MachineStudio", "CONFIG");
    }

    public static StudioUiPreferenceStore CreateDefault() => new(Path.Combine(ConfigDirectory(), FileName));

    public StudioUiPreferences Read() => ReadCore(out _, out _);

    // succeeded: 파일이 없으면 true(기본값), 파일이 있는데 읽기·해석에 실패하면 false.
    // corrupt: 실패 원인이 JSON 해석 오류일 때만 true(파일 잠김 같은 IO 오류는 false).
    private StudioUiPreferences ReadCore(out bool succeeded, out bool corrupt)
    {
        succeeded = true;
        corrupt = false;
        try
        {
            var observedUtc = DateTime.UtcNow;
            var file = new FileInfo(_filePath);
            if (!file.Exists)
            {
                SetCache(null);
                return new StudioUiPreferences();
            }

            CachedPreferences? cache;
            lock (_cacheGate) cache = _cache;
            if (cache is null || cache.LastWriteUtc != file.LastWriteTimeUtc || cache.Length != file.Length)
                return Parse(File.ReadAllText(_filePath), file, observedUtc);
            if (cache.Trusted) return Copy(cache.Value);
            var text = File.ReadAllText(_filePath);
            if (!string.Equals(text, cache.Text, StringComparison.Ordinal)) return Parse(text, file, observedUtc);
            if (IsSettled(file.LastWriteTimeUtc, observedUtc)) SetCache(cache with { Trusted = true });
            return Copy(cache.Value);
        }
        catch (Exception exception)
        {
            succeeded = false;
            corrupt = exception is JsonException;
            return new StudioUiPreferences();
        }
    }

    private StudioUiPreferences Parse(string text, FileInfo file, DateTime observedUtc)
    {
        var value = Normalize(JsonSerializer.Deserialize<StudioUiPreferences>(text, Options) ?? new StudioUiPreferences());
        SetCache(new CachedPreferences(file.LastWriteTimeUtc, file.Length, text, Copy(value), IsSettled(file.LastWriteTimeUtc, observedUtc)));
        return value;
    }

    private static StudioUiPreferences Normalize(StudioUiPreferences value) =>
        Array.IndexOf(StudioUiPreferences.AllowedSnapSteps, value.SnapStep) >= 0 ? value : value with { SnapStep = 10 };

    private static bool IsSettled(DateTime lastWriteUtc, DateTime observedUtc) => observedUtc - lastWriteUtc > RacyWindow;

    // 파일이 지금 이 글을 담고 있는지. 캐시가 시각만으로 믿을 수 없는 동안에는 파일 글을 읽어 비교한다.
    private bool HoldsText(string text)
    {
        CachedPreferences? cache;
        lock (_cacheGate) cache = _cache;
        if (cache is null || !string.Equals(cache.Text, text, StringComparison.Ordinal)) return false;
        var file = new FileInfo(_filePath);
        if (!file.Exists || file.LastWriteTimeUtc != cache.LastWriteUtc || file.Length != cache.Length) return false;
        return cache.Trusted || string.Equals(File.ReadAllText(_filePath), text, StringComparison.Ordinal);
    }

    private void SetCache(CachedPreferences? cache)
    {
        lock (_cacheGate) _cache = cache;
    }

    // 받은 쪽이 사전 · 목록을 고쳐 써도 캐시가 바뀌지 않도록 모음만 새로 만든다. 모음 안의 항목은 바꿀 수 없는 record다.
    // StudioUiPreferences에 바꿀 수 있는 모음 필드를 더하면 여기에도 더한다.
    private static StudioUiPreferences Copy(StudioUiPreferences value) => value with
    {
        TaskTimerHistory = value.TaskTimerHistory?.ToList(),
        WorkspaceDocks = value.WorkspaceDocks is { } docks ? new Dictionary<string, WorkspaceDockPreference>(docks, docks.Comparer) : null,
        DockLayouts = value.DockLayouts is { } layouts ? new Dictionary<string, WorkspaceLayoutPreference>(layouts, layouts.Comparer) : null,
        SceneViewBookmarks = value.SceneViewBookmarks is { } bookmarks ? new Dictionary<string, SceneViewBookmark>(bookmarks, bookmarks.Comparer) : null,
        ExtensionData = value.ExtensionData is { } data ? new Dictionary<string, JsonElement>(data, data.Comparer) : null,
    };


    // 한 필드만 바꿔도 다른 필드를 지우지 않도록 읽고 → 바꾸고 → 쓴다.
    // IO 오류(잠김 등)로 못 읽으면 사용자 파일을 잃지 않게 쓰지 않는다. JSON이 손상됐으면 .bak으로 옮기고 기본값에서 다시 시작해, 설정이 영영 저장되지 않는 상태를 피한다.
    public void Update(Func<StudioUiPreferences, StudioUiPreferences> change)
    {
        var current = ReadCore(out var succeeded, out var corrupt);
        if (!succeeded)
        {
            if (!corrupt) return;
            try { File.Move(_filePath, _filePath + ".bak", overwrite: true); }
            catch (Exception) { return; }
        }
        Write(change(current));
    }

    public void Write(StudioUiPreferences value)
    {
        string? temporaryPath = null;
        try
        {
            var text = JsonSerializer.Serialize(value, Options);
            // 작업 탭을 바꿀 때마다 바뀌지 않은 도킹 배치도 저장한다. 파일에 이미 같은 글이 있으면 다시 쓰지 않는다.
            if (HoldsText(text)) return;
            var directory = Path.GetDirectoryName(_filePath)!;
            Directory.CreateDirectory(directory);
            // 쓰다 중단돼도 기존 파일이 반쯤 쓰인 상태로 남지 않도록 임시 파일에 쓴 뒤 교체한다.
            temporaryPath = Path.Combine(directory, $".{FileName}.{Guid.NewGuid():N}.tmp");
            File.WriteAllText(temporaryPath, text);
            if (File.Exists(_filePath)) File.Replace(temporaryPath, _filePath, null, ignoreMetadataErrors: true);
            else File.Move(temporaryPath, _filePath);
            // 방금 쓴 글과 값을 둔다. 쓴 직후라 시각만으로는 믿지 않고, 다음 Read가 글을 비교한 뒤에 쓴다.
            var file = new FileInfo(_filePath);
            SetCache(new CachedPreferences(file.LastWriteTimeUtc, file.Length, text, Normalize(Copy(value)), Trusted: false));
        }
        catch (Exception)
        {
            // 설정을 못 남겨도 작업은 계속한다. 파일이 어떤 상태인지 모르므로 다음 Read는 파일을 다시 읽는다.
            SetCache(null);
        }
        finally
        {
            try { if (temporaryPath is not null) File.Delete(temporaryPath); }
            catch (Exception) { /* 임시 파일 정리 실패는 설정 저장 결과와 무관하다. */ }
        }
    }
}
