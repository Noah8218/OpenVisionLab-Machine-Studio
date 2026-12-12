using System.IO;
using System.Text.Json;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>보관 청사진 한 건. ProjectJson은 유닛 하나만 남긴 레시피 문서(ProjectDocumentStore 형식)이고, ExternalIds는 보관 당시 그 유닛 밖에 있던 ID다.</summary>
public sealed record UnitBlueprintEntry(string Id, string Name, DateTimeOffset SavedAt, string SourceRecipeName, int DeviceCount, int StepCount,
    IReadOnlyList<string> ExternalIds, string ProjectJson)
{
    public IReadOnlyList<BlueprintLinkTarget>? ExternalTargets { get; init; }
}

/// <summary>
/// 역할: [현재 유닛 청사진 보관] · [보관 청사진 스탬프]의 보관함. 사용자 PC 설정 폴더의 unit-blueprints.json 하나를 읽고 쓴다.
/// 레시피 파일에는 쓰지 않으므로 레시피 저장 형식은 그대로이며, 보관한 청사진은 레시피를 저장하지 않아도 남고 다른 레시피에서도 쓸 수 있다.
/// 읽기 실패는 빈 목록으로 보고, 쓰기 실패는 false로 알려 호출자가 원인 문구를 띄운다(설정 파일 저장소 StudioUiPreferenceStore와 같은 규칙).
/// </summary>
public sealed class UnitBlueprintLibraryStore
{
    public const string FileName = "unit-blueprints.json";

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private sealed record LibraryFile(int Version, List<UnitBlueprintEntry> Blueprints);

    private readonly string _filePath;

    public UnitBlueprintLibraryStore(string filePath) => _filePath = Path.GetFullPath(filePath);

    public static UnitBlueprintLibraryStore CreateDefault() => new(Path.Combine(StudioUiPreferenceStore.ConfigDirectory(), FileName));

    public string FilePath => _filePath;

    public IReadOnlyList<UnitBlueprintEntry> Read()
    {
        try
        {
            if (!File.Exists(_filePath)) return [];
            return JsonSerializer.Deserialize<LibraryFile>(File.ReadAllText(_filePath), Options)?.Blueprints ?? [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    /// <summary>청사진을 하나 더한다. 저장했으면 새 항목, 파일을 쓰지 못했으면 null(error에 원인).</summary>
    public UnitBlueprintEntry? Add(UnitBlueprintSnapshot snapshot, string sourceRecipeName, out string? error)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        error = null;
        var list = Read().ToList();
        var next = 1;
        while (list.Any(item => item.Id == $"BP-{next:00}")) next++;
        var entry = new UnitBlueprintEntry($"BP-{next:00}", snapshot.Project.Name, DateTimeOffset.Now, sourceRecipeName, snapshot.DeviceCount, snapshot.StepCount,
            snapshot.ExternalIds, new ProjectDocumentStore().Serialize(snapshot.Project)) { ExternalTargets = snapshot.ExternalTargets };
        list.Add(entry);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            var temp = _filePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new LibraryFile(1, list), Options));
            File.Move(temp, _filePath, overwrite: true);
            return entry;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            error = exception.Message;
            return null;
        }
    }

    /// <summary>보관한 유닛 문서를 읽는다. 읽지 못하면 null.</summary>
    public static MachineProjectDocument? LoadProject(UnitBlueprintEntry entry)
    {
        try { return new ProjectDocumentStore().Load(entry.ProjectJson); }
        catch (Exception exception) when (exception is JsonException or ProjectDocumentLoadException or InvalidOperationException) { return null; }
    }
}
