using System.Text.Json.Nodes;

namespace OpenVisionLab.Machine.Core.Projects;

/// <summary>
/// spec5 7.10 저장 이력. 저장할 때 호출해 레시피 사본을 document.History에 개정별로 쌓는다(최근 <see cref="MaxEntries"/>건).
/// 개정 번호는 직전 저장본과 내용이 다를 때만 1 오르고, 같으면 같은 개정의 사본을 새 저장 시각으로 교체한다.
/// 파일 쓰기가 실패하면 호출한 쪽이 <see cref="Snapshot"/>으로 되돌린다(이전 저장본은 파일 쪽 교체 방식이 이미 지킨다).
/// </summary>
public static class ProjectRevisionHistory
{
    public const int MaxEntries = 20;

    public readonly record struct State(int Revision, List<ProjectRevisionSnapshot>? History);

    public static State Snapshot(MachineProjectDocument document) => new(document.Revision, document.History?.ToList());

    public static void Restore(MachineProjectDocument document, State state)
    {
        document.Revision = state.Revision;
        document.History = state.History;
    }

    public static void Record(MachineProjectDocument document, ProjectDocumentStore store, DateTimeOffset savedAt)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(store);
        var history = document.History?.ToList() ?? [];
        var latest = history.MaxBy(entry => entry.Revision);
        int revision = latest is null
            ? Math.Max(1, document.Revision)
            : Comparable(Content(document, store, 0)) == Comparable(latest.Json)
                ? latest.Revision
                : Math.Max(latest.Revision, document.Revision) + 1;

        history.RemoveAll(entry => entry.Revision == revision);
        history.Add(new ProjectRevisionSnapshot { Revision = revision, SavedAt = savedAt, Json = Content(document, store, revision) });
        history.Sort((left, right) => left.Revision.CompareTo(right.Revision));
        if (history.Count > MaxEntries) history.RemoveRange(0, history.Count - MaxEntries);
        document.Revision = revision;
        document.History = history;
    }

    // 개정 번호 · 이력 · 수정 시각을 뺀 비교용 문자열. 개정 0은 직렬화에서 빠지므로 revision 키가 없다.
    private static string Comparable(string json)
    {
        var node = JsonNode.Parse(json)!.AsObject();
        node.Remove("revision");
        node.Remove("history");
        node.Remove("modifiedAt");
        return node.ToJsonString();
    }

    // history를 뺀 레시피 직렬화. 개정 번호를 임시로 바꿨다가 되돌린다.
    private static string Content(MachineProjectDocument document, ProjectDocumentStore store, int revision)
    {
        var (savedRevision, savedHistory) = (document.Revision, document.History);
        try
        {
            document.Revision = revision;
            document.History = null;
            return store.SerializeForEvidence(document);
        }
        finally
        {
            document.Revision = savedRevision;
            document.History = savedHistory;
        }
    }
}
