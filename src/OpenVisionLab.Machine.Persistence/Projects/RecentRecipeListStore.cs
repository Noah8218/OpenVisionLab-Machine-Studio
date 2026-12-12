using System.Text.Json;

namespace OpenVisionLab.Machine.Persistence.Projects;

public sealed record RecentRecipeEntry(string Path, string Name, DateTimeOffset LastUsedUtc);

/// <summary>Items are newest first. Error is null on success; a missing file is an empty list, not an error.</summary>
public sealed record RecentRecipeListResult(IReadOnlyList<RecentRecipeEntry> Items, string? Error);

/// <summary>
/// 역할: 최근 레시피 목록 파일(recent-recipes.json) 하나를 읽고 쓴다.
/// 흐름: 읽기 → (추가: 같은 경로 제거 후 맨 앞 삽입, 20개로 자름) → 임시 파일에 쓴 뒤 File.Replace/File.Move로 교체.
/// 상태: 없음. 호출마다 파일을 읽고 보유 자원이 없으며, 실패는 예외 대신 결과 Error로 돌려준다.
/// 연관 클래스:
/// - MainViewModel: 설정 폴더 규칙으로 파일 경로를 정해 열기·저장 성공 뒤 Add를 호출하고 시작 화면 목록을 채운다.
/// </summary>
public sealed class RecentRecipeListStore
{
    public const string FileName = "recent-recipes.json";
    public const int MaxItems = 20;

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly string _filePath;

    public RecentRecipeListStore(string filePath) => _filePath = System.IO.Path.GetFullPath(filePath);

    public RecentRecipeListResult Read() => ReadCore(out _);

    // contentBroken: JSON 내용이 깨진 경우만 true. 잠금·권한 같은 읽기 실패는 false.
    private RecentRecipeListResult ReadCore(out bool contentBroken)
    {
        contentBroken = false;
        try
        {
            if (!File.Exists(_filePath)) return new RecentRecipeListResult([], null);
            var document = JsonSerializer.Deserialize<ListDocument>(File.ReadAllText(_filePath), Options);
            var items = (document?.Items ?? [])
                .Where(item => !string.IsNullOrWhiteSpace(item.Path))
                .Select(item => new RecentRecipeEntry(item.Path!, item.Name ?? System.IO.Path.GetFileNameWithoutExtension(item.Path!), item.LastUsedUtc))
                .ToList();
            return new RecentRecipeListResult(items, null);
        }
        catch (Exception exception)
        {
            contentBroken = exception is JsonException;
            return new RecentRecipeListResult([], exception.Message);
        }
    }

    /// <summary>Returns the list after the add and the write error (null on success). A list with broken JSON is replaced; an existing list that cannot be read (locked, no permission) is not overwritten and its read error is returned.</summary>
    public RecentRecipeListResult Add(string recipePath, string name)
    {
        string fullPath;
        try { fullPath = System.IO.Path.GetFullPath(recipePath); }
        catch (Exception exception) { return new RecentRecipeListResult(Read().Items, exception.Message); }

        var read = ReadCore(out var contentBroken);
        if (read.Error is not null && !contentBroken) return read;

        var items = read.Items
            .Where(item => !string.Equals(Normalize(item.Path), fullPath, StringComparison.OrdinalIgnoreCase))
            .Prepend(new RecentRecipeEntry(fullPath, name, DateTimeOffset.UtcNow))
            .Take(MaxItems)
            .ToList();
        var error = Write(items);
        return new RecentRecipeListResult(items, error);
    }

    private static string Normalize(string path)
    {
        try { return System.IO.Path.GetFullPath(path); }
        catch (Exception) { return path; }
    }

    private string? Write(List<RecentRecipeEntry> items)
    {
        string? temporaryPath = null;
        try
        {
            var directory = System.IO.Path.GetDirectoryName(_filePath)!;
            Directory.CreateDirectory(directory);
            temporaryPath = System.IO.Path.Combine(directory, $".{FileName}.{Guid.NewGuid():N}.tmp");
            var document = new ListDocument
            {
                Version = 1,
                Items = items.Select(item => new ItemDocument { Path = item.Path, Name = item.Name, LastUsedUtc = item.LastUsedUtc }).ToList()
            };
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(document, Options));
            if (File.Exists(_filePath)) File.Replace(temporaryPath, _filePath, null, ignoreMetadataErrors: true);
            else File.Move(temporaryPath, _filePath);
            return null;
        }
        catch (Exception exception)
        {
            return exception.Message;
        }
        finally
        {
            try { if (temporaryPath is not null) File.Delete(temporaryPath); }
            catch (Exception) { /* 임시 파일 정리 실패는 목록 결과와 무관하다. */ }
        }
    }

    private sealed class ListDocument
    {
        public int Version { get; set; }
        public List<ItemDocument>? Items { get; set; }
    }

    private sealed class ItemDocument
    {
        public string? Path { get; set; }
        public string? Name { get; set; }
        public DateTimeOffset LastUsedUtc { get; set; }
    }
}
