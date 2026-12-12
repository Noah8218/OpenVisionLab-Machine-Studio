using System.IO;
using System.Text;
using System.Text.Json;
using OpenVisionLab.Machine.Persistence.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>예제 목록 파일의 한 줄. Caption은 [예제·템플릿 열기] 창에 보이는 글이고, CardTitle은 이 파일을 여는 레시피 예제 카드의 제목(없으면 null)이다.</summary>
internal sealed record RecipeExampleListEntry(string FileName, string Caption, string? CardTitle, string? CaptionKey = null)
{
    internal string DisplayCaption => CaptionKey is { } key ? OpenVisionLanguageService.T(key, Caption, Caption) : Caption;
}

/// <summary>
/// 역할: example-list.tsv(File · Caption · Card · 선택적 CaptionKey)로 예제 창의 줄과 카드 연결을 읽는다.
/// 흐름: 목록이 있으면 폴더와 파일 안의 순서를 지킨다. 목록이 없는 코어는 실제 레시피 파일과 사용자 이름을 읽는다. 같은 파일 이름은 첫 줄을 쓴다.
/// 이유: 전체판 목록과 문구는 팩이 소유한다. 코어는 비공개 예제 파일 이름이나 설명을 갖지 않는다.
/// 예외: 읽지 못한 폴더와 존재하지 않는 파일을 가리키는 줄은 건너뛴다.
/// </summary>
internal static class RecipeExampleList
{
    internal const string ListFileName = "example-list.tsv";

    internal static IReadOnlyList<RecipeExampleListEntry> Load() => Load(RecipeExampleFolders.All);

    internal static IReadOnlyList<RecipeExampleListEntry> Load(IEnumerable<string> folders)
    {
        var entries = new List<RecipeExampleListEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var roots = folders.Where(Directory.Exists).ToArray();
        var hasList = roots.Any(folder => File.Exists(Path.Combine(folder, ListFileName)));
        foreach (var folder in roots)
        {
            if (!hasList)
            {
                try
                {
                    foreach (var entry in new ProjectDocumentFileCatalog().Enumerate(folder))
                        if (seen.Add(entry.FileName)) entries.Add(new(entry.FileName, entry.Document.Name, null));
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidDataException or NotSupportedException) { }
                continue;
            }
            string[] lines;
            try
            {
                var path = Path.Combine(folder, ListFileName);
                if (!File.Exists(path)) continue;
                lines = File.ReadAllLines(path, Encoding.UTF8);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                continue;
            }

            foreach (var line in lines.Skip(1))
            {
                var cells = line.Split('\t');
                if (cells.Length < 2) continue;
                var fileName = cells[0].Trim();
                var caption = cells[1].Trim();
                // 폴더 밖을 가리키는 값은 받지 않는다. 목록은 같은 폴더의 레시피 파일 이름만 적는다.
                if (fileName.Length == 0 || caption.Length == 0 || fileName != Path.GetFileName(fileName)) continue;
                if (!File.Exists(Path.Combine(folder, fileName)) || !seen.Add(fileName)) continue;
                var card = cells.Length > 2 ? cells[2].Trim() : string.Empty;
                var captionKey = cells.Length > 3 ? cells[3].Trim() : string.Empty;
                entries.Add(new(fileName, caption, card.Length == 0 ? null : card, captionKey.Length == 0 ? null : captionKey));
            }
        }

        return entries;
    }

    /// <summary>카드 제목에 목록이 정한 파일이 있으면 그 파일 이름을, 없으면 null을 돌려준다(null이면 호출한 쪽이 제목으로 찾는다).</summary>
    internal static string? FileForCard(string cardTitle) =>
        Load().FirstOrDefault(entry => string.Equals(entry.CardTitle, cardTitle, StringComparison.Ordinal))?.FileName;
}
