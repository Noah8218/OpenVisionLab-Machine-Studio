using System.Security.Cryptography;
using System.Text;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.Machine.Recipes;

public sealed record RecipeStorage(long Assets, int AssetCount, long Records, int RecordCount, IReadOnlyList<FileInfo> Temporary)
{
    // Only inspect the current recipe's files. Never descend into linked folders or infer ownership from a .tmp extension alone.
    public static async Task<RecipeStorage> ReadAsync(MachineProjectDocument document, string? source, string historyRoot)
    {
        var assets = await RecipePackage.InspectAssetsAsync(document, source).ConfigureAwait(false);
        var temp = new List<FileInfo>();
        long bytes = 0;
        int count = 0;
        string folder = Path.Combine(historyRoot, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(document.Id))));
        foreach (var file in PlainFiles(folder))
        {
            string[] parts = file.Name.Split('.');
            if (!Guid.TryParseExact(parts[0], "N", out _)) continue;
            if (parts is [_, "json"] or [_, "json", "reset"])
            {
                bytes += file.Length;
                if (parts.Length == 2) count++;
            }
            else if (parts is [_, "json", _, "tmp"] && Guid.TryParseExact(parts[2], "N", out _)) temp.Add(file);
        }
        if (source is not null)
        {
            string prefix = "." + Path.GetFileName(source) + ".";
            foreach (var file in PlainFiles(Path.GetDirectoryName(Path.GetFullPath(source))!))
            {
                if (!file.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                string[] parts = file.Name[prefix.Length..].Split('.');
                if ((parts is [_, "tmp"] or [_, "recovery", "tmp"]) && Guid.TryParseExact(parts[0], "N", out _)) temp.Add(file);
            }
        }
        return new(assets.Values.Sum(file => file.Length), assets.Count, bytes, count, temp);
    }

    private static IEnumerable<FileInfo> PlainFiles(string directory)
    {
        var root = new DirectoryInfo(directory);
        if (!root.Exists) yield break;
        for (var current = root; current is not null; current = current.Parent)
            if ((current.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Storage folder is linked.");
        foreach (var file in root.EnumerateFiles())
            if ((file.Attributes & FileAttributes.ReparsePoint) == 0) yield return file;
    }

    // The user can set aside an inactive temporary file; neither live records nor camera inputs can enter this list.
    public string ArchiveTemporary(FileInfo file)
    {
        if (!Temporary.Contains(file)) throw new InvalidOperationException();
        var checkedFile = PlainFiles(file.DirectoryName!).SingleOrDefault(item => item.FullName == file.FullName);
        if (checkedFile is null || checkedFile.Length != file.Length || checkedFile.LastWriteTimeUtc != file.LastWriteTimeUtc ||
            DateTime.UtcNow - checkedFile.LastWriteTimeUtc < TimeSpan.FromDays(7)) throw new IOException("Temporary file changed or in use.");
        using var lease = checkedFile.Open(FileMode.Open, FileAccess.Read, FileShare.Delete);
        string target = checkedFile.FullName + ".preserved";
        File.Move(checkedFile.FullName, target, overwrite: false);
        return target;
    }
}
