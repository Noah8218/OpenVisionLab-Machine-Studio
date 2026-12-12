using System.Text.Json;
using System.Text.RegularExpressions;

namespace OpenVisionLab.Machine.Extensibility;

/// <summary>
/// 역할: 모듈 폴더의 module.json 한 개. 형식:
/// { "id": "...", "displayNameKey": "...", "version": "...", "contract": "2.12",
///   "assembly": "X.dll"(코드가 있을 때), "examples": "폴더"(예제 팩일 때), "localization": "문구.tsv"(Key · Korean · English) }
/// 경로 값은 모두 모듈 폴더 기준 상대 경로이고, 모듈 폴더 밖을 가리키면 거부한다.
/// </summary>
public sealed partial record MachineModuleManifest(
    string Id,
    string? DisplayNameKey,
    string? Version,
    string Contract,
    string? Assembly,
    string? Examples,
    string? Localization)
{
    public IReadOnlyList<string> Requires { get; init; } = [];

    public const string FileName = "module.json";
    private const int MaxBytes = 64 * 1024;

    public static MachineModuleManifest Read(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists) throw new FileNotFoundException("Module manifest not found.", path);
        if (info.Length is 0 or > MaxBytes) throw new InvalidDataException("Module manifest size is out of range.");
        // 메모장 등이 붙이는 UTF-8 BOM은 건너뛴다.
        var bytes = File.ReadAllBytes(path);
        using var document = JsonDocument.Parse(bytes.AsMemory(bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }) ? 3 : 0), new JsonDocumentOptions { MaxDepth = 8, CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Module manifest must be a JSON object.");
        string id = Text(root, "id") ?? throw new InvalidDataException("Module manifest has no id.");
        if (!IdPattern().IsMatch(id)) throw new InvalidDataException("Module id has unsupported characters.");
        string contract = Text(root, "contract") ?? throw new InvalidDataException("Module manifest has no contract version.");
        var manifest = new MachineModuleManifest(id, Text(root, "displayNameKey"), Text(root, "version"), contract,
            Text(root, "assembly"), Text(root, "examples"), Text(root, "localization"));
        if (manifest.Assembly is null && manifest.Examples is null && manifest.Localization is null)
            throw new InvalidDataException("Module manifest names no assembly, examples or localization.");
        if (!root.TryGetProperty("requires", out var dependencies)) return manifest;
        if (dependencies.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Module dependencies must be an array.");
        var required = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in dependencies.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || item.GetString() is not { } name || !IdPattern().IsMatch(name)
                || string.Equals(name, id, StringComparison.OrdinalIgnoreCase) || !required.Add(name))
                throw new InvalidDataException("Invalid module dependency.");
        }
        return manifest with { Requires = required.ToArray() };
    }

    /// <summary>모듈 폴더 안의 전체 경로. 폴더 밖(.., 절대 경로)을 가리키면 InvalidDataException.</summary>
    public static string Inside(string folder, string relative)
    {
        var root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (Path.IsPathRooted(relative)) throw new InvalidDataException("Module paths must be relative.");
        var full = Path.GetFullPath(Path.Combine(root, relative));
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && !string.Equals(full + Path.DirectorySeparatorChar, root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Module path points outside the module folder.");
        return full;
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text.Trim() : null;

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$")]
    private static partial Regex IdPattern();
}
