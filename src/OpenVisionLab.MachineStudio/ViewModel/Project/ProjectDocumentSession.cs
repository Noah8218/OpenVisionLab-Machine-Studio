using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal sealed record ProjectEditRevision(long Revision, string Json);

/// <summary>
/// Owns the active project document, its file identity, and the saved-evidence
/// baseline used by the shell's dirty-state policy.
/// </summary>
internal sealed class ProjectDocumentSession
{
    private readonly ProjectDocumentStore _projectStore;
    private readonly ProjectDirtyState _dirtyState;
    private MachineProjectDocument _project;
    private string? _currentPath;
    private long _revision = 1;
    private long _displayBase = 1;
    private readonly List<ProjectEditRevision> _editRevisions = [];
    private string? _currentRevisionEvidence;

    internal ProjectDocumentSession(
        ProjectDocumentStore projectStore,
        MachineProjectDocument project,
        string? currentPath)
    {
        _projectStore = projectStore ?? throw new ArgumentNullException(nameof(projectStore));
        _project = project ?? throw new ArgumentNullException(nameof(project));
        _currentPath = NormalizePath(currentPath);
        _dirtyState = new(CaptureCurrentRevisionEvidence);
    }

    internal MachineProjectDocument Project => _project;

    internal string SessionId { get; } = Guid.NewGuid().ToString("N");

    internal long Revision => Volatile.Read(ref _revision);

    // 화면 Rev: 프로젝트를 새로 만들거나 불러온 직후가 Rev.1이고 고칠 때마다 1씩 늘어난다. 저장 영수증 비교는 계속 Revision(단조 증가)을 쓴다.
    internal long DisplayRevision => Revision - Volatile.Read(ref _displayBase) + 1;

    internal string? CurrentPath => _currentPath;

    internal string DisplayName => _currentPath is null
        ? _project.Name
        : Path.GetFileNameWithoutExtension(_currentPath);

    internal bool HasUnsavedChanges => _dirtyState.HasUnsavedChanges;
    internal bool SavedAsBaseline { get; private set; }
    internal IReadOnlyList<ProjectEditRevision> EditRevisions => _editRevisions.ToArray();

    internal void ReplaceProject(MachineProjectDocument project)
    {
        long displayRevision = 1;
        if (ReferenceEquals(_project, project))
            displayRevision = DisplayRevision;
        else
        {
            _editRevisions.Clear();
            _currentRevisionEvidence = null;
        }
        _project = project ?? throw new ArgumentNullException(nameof(project));
        Volatile.Write(ref _displayBase, Interlocked.Increment(ref _revision) - displayRevision + 1);
        Changed?.Invoke();
    }

    /// <summary>레시피를 바꿔 끼웠거나 편집으로 바뀐 뒤(모듈 화면의 IStudioHost.ProjectChanged가 쓴다). 호출한 스레드에서 부른다.</summary>
    internal event Action? Changed;

    // 되돌리기 · 다시 하기가 스냅샷을 되살린 뒤 화면 Rev를 그 스냅샷의 값으로 맞춘다(시안 undoRedo). Revision은 저장 영수증 비교용이라 계속 오른다.
    internal void RestoreDisplayRevision(long displayRevision) =>
        Volatile.Write(ref _displayBase, Revision - Math.Max(1, displayRevision) + 1);

    internal void MarkChanged()
    {
        if (_currentRevisionEvidence is { } previous) RecordEditRevision(DisplayRevision, previous);
        Interlocked.Increment(ref _revision);
        Changed?.Invoke();
    }

    internal void RecordEditRevision(long revision, string json)
    {
        var snapshot = JsonNode.Parse(json)!.AsObject();
        snapshot.Remove("history");
        _editRevisions.Add(new(revision, snapshot.ToJsonString()));
        if (_editRevisions.Count > 60) _editRevisions.RemoveAt(0);
    }

    private string CaptureCurrentRevisionEvidence() => _currentRevisionEvidence = SerializeForEvidence();

    internal void SetCurrentPath(string? path) => _currentPath = NormalizePath(path);

    internal string SerializeForEvidence() => _projectStore.SerializeForEvidence(_project);

    internal bool RefreshDirtyState() => _dirtyState.Refresh();

    internal bool AcceptAsSaved()
    {
        bool dirtyChanged = _dirtyState.AcceptAsSaved();
        SavedAsBaseline = _project.Qualification?.IsBaseline == true;
        return dirtyChanged;
    }

    internal MachineProjectDocument? ReadSavedRecipe(bool includeUnchanged = false) =>
        CurrentPath is not null && (includeUnchanged || HasUnsavedChanges) && _dirtyState.SavedEvidence.Length > 0
            ? _projectStore.Load(_dirtyState.SavedEvidence) : null;

    internal sealed record TemplateBasis(string? Path, string SavedEvidence, long DisplayRevision)
    {
        internal bool SavedAsBaseline { get; init; }
        internal IReadOnlyList<ProjectEditRevision> EditRevisions { get; init; } = [];
    }

    internal TemplateBasis CaptureTemplateBasis() => new(CurrentPath, _dirtyState.SavedEvidence, DisplayRevision)
    {
        SavedAsBaseline = SavedAsBaseline,
        EditRevisions = EditRevisions
    };

    internal void RestoreTemplateBasis(TemplateBasis basis)
    {
        Volatile.Write(ref _displayBase, Revision - basis.DisplayRevision + 1);
        _editRevisions.Clear();
        _editRevisions.AddRange(basis.EditRevisions);
        SavedAsBaseline = basis.SavedAsBaseline;
        _dirtyState.RestoreSavedEvidence(basis.SavedEvidence);
    }

    internal bool TryApplySave(ProjectDocumentSaveReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        if (!string.Equals(receipt.SessionId, SessionId, StringComparison.Ordinal)
            || receipt.Revision != Revision
            || !string.Equals(
                receipt.ContentHash,
                ComputeContentHash(SerializeForEvidence()),
                StringComparison.Ordinal))
        {
            return false;
        }

        SetCurrentPath(receipt.SavedPath);
        return true;
    }

    internal static string ComputeContentHash(string evidence) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(evidence ?? string.Empty)));

    private static string? NormalizePath(string? path) =>
        string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path);
}
