using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows.Input;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>리비전 콤보의 한 항목. Text는 "Rev.1 · 현재"처럼 이미 완성된 표시 문구, IsCurrent는 현재 편집 중인 리비전 여부.</summary>
public sealed record RevisionHistoryItem(string Text, bool IsCurrent)
{
    public MachineProjectDocument? Snapshot { get; init; }
    public bool IsSessionEdit { get; init; }

    public string Comparison { get; init; } = string.Empty;
}

internal sealed class RevisionHistoryDialogViewModel : ViewModelBase
{
    private readonly RelayCommand _restoreCommand;
    private RevisionHistoryItem? _selectedRevision;

    internal RevisionHistoryDialogViewModel(IEnumerable<RevisionHistoryItem>? revisions = null)
    {
        Revisions = revisions?.ToArray() ??
            [new(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Revision.CurrentEntry"), 1), true)];
        _selectedRevision = Revisions.LastOrDefault(item => item.IsCurrent) ?? Revisions.LastOrDefault();
        _restoreCommand = new RelayCommand(_ => Restore(), _ => SelectedRevision?.Snapshot is not null, useCommandManagerRequery: false);
    }

    internal RevisionHistoryDialogViewModel(MachineProjectDocument current, long currentRevision, IReadOnlyList<ProjectEditRevision> edits)
        : this(BuildRevisionItems(current, currentRevision, edits))
    {
    }

    internal event Action? CloseRequested;

    public IReadOnlyList<RevisionHistoryItem> Revisions { get; }

    public RevisionHistoryItem? SelectedRevision
    {
        get => _selectedRevision;
        set
        {
            if (SetProperty(ref _selectedRevision, value)) _restoreCommand.RaiseCanExecuteChanged();
        }
    }

    internal RevisionHistoryItem? AcceptedRevision { get; private set; }

    public ICommand RestoreCommand => _restoreCommand;

    private void Restore()
    {
        if (SelectedRevision is not { Snapshot: not null } revision) return;

        AcceptedRevision = revision;
        CloseRequested?.Invoke();
    }

    internal static IReadOnlyList<RevisionHistoryItem> BuildRevisionItems(
        MachineProjectDocument current, long currentRevision, IReadOnlyList<ProjectEditRevision> edits)
    {
        var store = new ProjectDocumentStore();
        var currentJson = JsonNode.Parse(store.Serialize(current))!.AsObject();
        var items = new List<RevisionHistoryItem>();
        foreach (var saved in (current.History ?? []).OrderBy(entry => entry.Revision))
        {
            var title = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Revision.SavedEntry"),
                saved.Revision, saved.SavedAt.ToLocalTime());
            items.Add(CreateSnapshotItem(title, saved.Json));
        }
        foreach (var edit in edits)
        {
            var title = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Revision.EditEntry"), edit.Revision);
            items.Add(CreateSnapshotItem(title, edit.Json) with { IsSessionEdit = true });
        }

        items.Add(new(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Revision.CurrentEntry"), currentRevision), true));
        return items;

        RevisionHistoryItem CreateSnapshotItem(string title, string json)
        {
            try
            {
                var snapshot = store.Load(json);
                bool belongsToRecipe = snapshot.Id == current.Id;
                return new(title, false)
                {
                    Snapshot = belongsToRecipe ? snapshot : null,
                    Comparison = belongsToRecipe
                        ? Compare(currentJson, JsonNode.Parse(store.Serialize(snapshot))!.AsObject())
                        : OpenVisionLanguageService.T("Revision.InvalidSnapshot")
                };
            }
            catch (Exception exception) when (exception is JsonException or ProjectDocumentLoadException)
            {
                return new(title, false) { Comparison = OpenVisionLanguageService.T("Revision.InvalidSnapshot") };
            }
        }
    }

    private static string Compare(JsonObject current, JsonObject saved)
    {
        bool Changed(params string[] keys) => keys.Any(key => !JsonNode.DeepEquals(current[key], saved[key]));
        var sections = new List<string>();
        if (Changed("layouts", "devices", "axes", "channels", "customEquipmentTypes"))
            AddSection("Revision.Layout", EquipmentItems(saved), EquipmentItems(current));
        if (Changed("stations"))
            AddSection("Revision.Units", NestedItems(saved, "stations", "units"), NestedItems(current, "stations", "units"));
        if (Changed("sequences"))
            AddSection("Revision.Steps", NestedItems(saved, "sequences", "steps"), NestedItems(current, "sequences", "steps"));
        if (Changed("conditions", "imageSets"))
            AddSection("Revision.Acquisition", Items(saved, "conditions", "imageSets"), Items(current, "conditions", "imageSets"));
        if (Changed("name", "simulation", "materialFlow", "semiconductorStationSetup", "multiAxisCommissioningRecipe"))
            sections.Add(OpenVisionLanguageService.T("Revision.Settings"));
        return sections.Count == 0 ? OpenVisionLanguageService.T("Revision.NoChanges")
            : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Revision.ChangedSections"), "\n" + string.Join("\n", sections));

        void AddSection(string section, IEnumerable<RevisionItem> before, IEnumerable<RevisionItem> after)
        {
            var previous = before.ToLookup(item => item.Id);
            var updated = after.ToLookup(item => item.Id);
            var added = updated.Where(item => !previous.Contains(item.Key)).Select(item => item.First().Name).ToArray();
            var removed = previous.Where(item => !updated.Contains(item.Key)).Select(item => item.First().Name).ToArray();
            var changed = updated.Where(item => previous.Contains(item.Key) &&
                !JsonNode.DeepEquals(previous[item.Key].First().Value, item.First().Value)).Select(item => item.First().Name).ToArray();
            string title = OpenVisionLanguageService.T(section);
            var details = new List<string>();
            AddNames("Revision.AddedItems", added);
            AddNames("Revision.RemovedItems", removed);
            AddNames("Revision.ChangedItems", changed);
            sections.Add(details.Count == 0 ? title : $"{title}  +{added.Length} −{removed.Length} ~{changed.Length}\n{string.Join("\n", details)}");

            void AddNames(string key, string[] names)
            {
                if (names.Length == 0) return;
                string preview = string.Join(", ", names.Take(8));
                if (names.Length > 8) preview += " …";
                details.Add(string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(key), preview));
            }
        }
    }

    private sealed record RevisionItem(string Id, string Name, JsonObject Value);

    private static IEnumerable<RevisionItem> EquipmentItems(JsonObject document) =>
        NestedItems(document, "layouts", "components")
            .Concat(Items(document, "devices", "axes", "channels", "customEquipmentTypes"));

    private static IEnumerable<RevisionItem> NestedItems(JsonObject document, string parent, string child) =>
        Items(document, parent).SelectMany(item => Items(item.Value, child)
            .Select(nested => nested with { Id = item.Id + "/" + nested.Id }));

    private static IEnumerable<RevisionItem> Items(JsonObject document, params string[] groups) =>
        groups.SelectMany(group => (document[group] as JsonArray ?? []).OfType<JsonObject>()
            .Select(item => (Item: item, Id: item["id"]?.GetValue<string>(), Name: item["name"]?.GetValue<string>()))
            .Where(item => !string.IsNullOrWhiteSpace(item.Id))
            .Select(item => new RevisionItem(group + "/" + item.Id, string.IsNullOrWhiteSpace(item.Name) ? item.Id! : item.Name, item.Item)));
}
