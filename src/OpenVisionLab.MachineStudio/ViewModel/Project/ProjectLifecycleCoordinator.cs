using System.IO;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Persistence.Projects;
using OpenVisionLab.MachineStudio.Model;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal enum ProjectLifecycleTransitionKind
{
    ProjectOpened,
    NewProjectCreated,
    BundledSampleOpened
}

internal sealed record ProjectLifecycleTransition(
    ProjectLifecycleTransitionKind Kind,
    MachineProjectDocument Project,
    string? Path,
    ProjectDocumentLoadResult? LoadResult = null);

internal sealed record ProjectSaveLifecycleResult(
    ProjectDocumentSaveReceipt Receipt,
    bool Applied);

internal sealed record ProjectTemplateUndo(
    string Snapshot,
    ProjectDocumentSession.TemplateBasis Basis,
    string? BackingFileHash,
    Action RestorePresentation,
    MachineProjectDocument Template,
    long TemplateRevision,
    string TemplateEvidenceHash);

internal sealed record SavedRevisionUndo(
    string Snapshot,
    ProjectDocumentSession.TemplateBasis Basis,
    MachineProjectDocument RestoredProject,
    long RestoredRevision,
    string RestoredEvidence);

/// <summary>
/// Owns the active project document session and every project transition
/// transaction. Runtime application and shell presentation are supplied as
/// callbacks so this owner does not depend on WPF or the simulation engine.
/// </summary>
internal sealed class ProjectLifecycleCoordinator
{
    internal const int NewProjectNameMaxLength = 60;

    private readonly ProjectDocumentStore _projectStore = new();
    private readonly ProjectDocumentFileStore _projectFileStore;
    private readonly ProjectDocumentSession _projectSession;
    private readonly ProjectDocumentOperationGate _operationGate = new();
    private readonly ProjectSaveParticipant _projectSaveParticipant = new();
    private readonly ProjectOpenWorkflow _projectOpenWorkflow;
    private readonly ProjectSaveWorkflow _projectSaveWorkflow;
    private readonly ProjectUnsavedChangesWorkflow _projectUnsavedChangesWorkflow;
    private readonly RecipeExampleCopyWorkflow _exampleCopyWorkflow;
    private readonly Func<MachineProjectDocument, Task<bool>> _applyProject;
    private readonly Action<ProjectLifecycleTransition> _onTransitionCompleted;
    private readonly Action<ProjectSaveLifecycleResult> _onSaveCompleted;
    private readonly Func<Task> _commitFocusedEditor;
    private readonly Func<string, string?> _selectProjectSaveAsPath;
    private readonly Func<string, ProjectCopyDestination?> _selectRecipeCopyDestination;
    private readonly Func<string, ProjectCopyDestination?> _selectRecipeExportDestination;
    private readonly string? _startupSamplePath;
    private readonly string? _largeLayoutSamplePath;

    internal ProjectLifecycleCoordinator(
        MachineProjectDocument initialProject,
        string? initialProjectPath,
        string? startupSamplePath,
        Func<MachineProjectDocument, Task<bool>> applyProject,
        Action<ProjectLifecycleTransition> onTransitionCompleted,
        Action<ProjectSaveLifecycleResult> onSaveCompleted,
        Func<Task> commitFocusedEditor,
        Action<MachineProjectDocument> prepareProjectForSave,
        Action<string> persistScenarioBatchArtifacts,
        Action<string> persistParticipantResults,
        Action<string> persistVisionEvidence,
        Func<UnsavedProjectDecision> getUnsavedDecision,
        Action<Exception> handleProjectOpenFailure,
        Action<Exception> handleProjectSaveFailure,
        Func<string, string?> selectProjectSaveAsPath,
        Func<string, ProjectCopyDestination?> selectRecipeCopyDestination,
        Func<string> getRecipeOverwriteRejectedMessage,
        string? largeLayoutSamplePath = null,
        Func<string, ProjectCopyDestination?>? selectRecipeExportDestination = null,
        Func<string?>? selectPackageDirectory = null)
    {
        _applyProject = applyProject ?? throw new ArgumentNullException(nameof(applyProject));
        _onTransitionCompleted = onTransitionCompleted
            ?? throw new ArgumentNullException(nameof(onTransitionCompleted));
        _onSaveCompleted = onSaveCompleted
            ?? throw new ArgumentNullException(nameof(onSaveCompleted));
        _commitFocusedEditor = commitFocusedEditor
            ?? throw new ArgumentNullException(nameof(commitFocusedEditor));
        _selectProjectSaveAsPath = selectProjectSaveAsPath
            ?? throw new ArgumentNullException(nameof(selectProjectSaveAsPath));
        _selectRecipeCopyDestination = selectRecipeCopyDestination
            ?? throw new ArgumentNullException(nameof(selectRecipeCopyDestination));
        _selectRecipeExportDestination = selectRecipeExportDestination ?? _selectRecipeCopyDestination;
        _startupSamplePath = NormalizePath(startupSamplePath);
        _largeLayoutSamplePath = NormalizePath(largeLayoutSamplePath);
        _projectFileStore = new(_projectStore);
        _projectSession = new(
            _projectStore,
            initialProject ?? throw new ArgumentNullException(nameof(initialProject)),
            initialProjectPath);

        _projectSaveWorkflow = new(
            _projectFileStore,
            _projectStore,
            () => CurrentProject,
            prepareProjectForSave,
            persistScenarioBatchArtifacts,
            persistParticipantResults,
            persistVisionEvidence);
        _projectUnsavedChangesWorkflow = new(
            _commitFocusedEditor,
            () => HasUnsavedChanges,
            () => RefreshDirtyState(),
            getUnsavedDecision ?? throw new ArgumentNullException(nameof(getUnsavedDecision)),
            () => TrySaveCurrentProjectWithParticipantAsync(saveAs: false));
        _projectOpenWorkflow = new(
            _projectFileStore,
            ResolveUnsavedChangesCoreAsync,
            ApplyOpenedProjectAsync,
            handleProjectOpenFailure ?? throw new ArgumentNullException(nameof(handleProjectOpenFailure)),
            selectPackageDirectory);
        _exampleCopyWorkflow = new(
            _projectFileStore,
            getRecipeOverwriteRejectedMessage
                ?? throw new ArgumentNullException(nameof(getRecipeOverwriteRejectedMessage)));
        HandleProjectSaveFailure = handleProjectSaveFailure
            ?? throw new ArgumentNullException(nameof(handleProjectSaveFailure));
    }

    private Action<Exception> HandleProjectSaveFailure { get; }

    internal MachineProjectDocument CurrentProject => _projectSession.Project;

    internal event Action? ProjectChanged
    {
        add => _projectSession.Changed += value;
        remove => _projectSession.Changed -= value;
    }

    internal string DisplayName => _projectSession.DisplayName;

    internal string? CurrentPath => _projectSession.CurrentPath;

    internal string SessionId => _projectSession.SessionId;

    internal long Revision => _projectSession.Revision;

    internal long DisplayRevision => _projectSession.DisplayRevision;
    internal IReadOnlyList<ProjectEditRevision> EditRevisions => _projectSession.EditRevisions;

    internal bool HasUnsavedChanges => _projectSession.HasUnsavedChanges;

    internal bool HasStartupSample => _startupSamplePath is not null;

    internal bool HasLargeLayoutSample => _largeLayoutSamplePath is not null;

    internal string SerializeForEvidence() => _projectSession.SerializeForEvidence();

    internal void ReplaceProject(MachineProjectDocument project) => _projectSession.ReplaceProject(project);

    internal void MarkChanged() => _projectSession.MarkChanged();

    internal void RestoreDisplayRevision(long displayRevision) => _projectSession.RestoreDisplayRevision(displayRevision);

    internal bool RefreshDirtyState() => _projectSession.RefreshDirtyState();

    internal bool AcceptAsSaved() => _projectSession.AcceptAsSaved();

    internal MachineProjectDocument? ReadSavedRecipe(bool includeUnchanged = false) => _projectSession.ReadSavedRecipe(includeUnchanged);

    internal bool TryApplySave(ProjectDocumentSaveReceipt receipt) => _projectSession.TryApplySave(receipt);

    /// <summary>
    /// 시안 r47 act 래퍼: 문서를 바꾸는 전환(열기 · 새로 만들기 · 예제 · 템플릿 · 복구 · 닫기 전 확인) 전에 적용하지 않은 작성 상태(클릭 기록)를 확인한다.
    /// false면 저장 확인도 묻지 않고 전환을 시작하지 않는다. 확인 창이 다른 문서 작업과 겹치지 않도록 작업 게이트에 들어가기 전에 부른다.
    /// </summary>
    internal Func<bool>? ResolvePendingAuthoring { get; set; }

    private bool CanLeaveDocument() => ResolvePendingAuthoring?.Invoke() != false;

    internal Task<bool> OpenProjectAsync(string path) => CanLeaveDocument()
        ? _operationGate.RunAsync(() => _projectOpenWorkflow.OpenAsync(path))
        : Task.FromResult(false);

    internal Task<bool> OpenProjectReplacingCurrentAsync(string path, Func<bool>? resolvePendingDraft = null) => CanLeaveDocument()
        ? _operationGate.RunAsync(() => _projectOpenWorkflow.OpenAsync(path, replaceCurrent: true, resolvePendingDraft))
        : Task.FromResult(false);

    private sealed record ReversibleProjectTarget(
        MachineProjectDocument Document, string? BlankEvidence = null, ProjectDocumentLoadResult? LoadResult = null);

    internal Task<ProjectTemplateUndo?> OpenStandardTemplateWithUndoAsync(
        string name,
        Func<MachineProjectDocument, string?> seed,
        Func<Action> capturePresentation,
        Func<bool> canTransition,
        Action<string> reportSeedFailure) =>
        OpenWithUndoAsync(() =>
        {
            var template = new MachineProjectDocument { Name = name };
            string blankEvidence = _projectStore.SerializeForEvidence(template);
            if (seed(template) is { } error)
            {
                reportSeedFailure(error);
                return Task.FromResult<ReversibleProjectTarget?>(null);
            }
            return Task.FromResult<ReversibleProjectTarget?>(new(template, blankEvidence));
        }, capturePresentation, canTransition);

    internal Task<ProjectTemplateUndo?> OpenLargeInspectionSampleWithUndoAsync(
        string path, Func<Action> capturePresentation, Func<bool> canTransition) =>
        OpenWithUndoAsync(async () =>
        {
            var sample = await _projectFileStore.LoadWithProvenanceAsync(path);
            var document = sample.Document;
            var layout = document.Layouts.FirstOrDefault(item => item.Id == document.Simulation.ActiveLayoutId);
            if (sample.IsRecoveredFromBackup || document.Id != "r54-composite-inspection-120"
                || document.Stations.Sum(station => station.Units.Count) != 10 || layout is null
                || layout.Components.Count(part => part.Kind != LayoutComponentKind.Workpiece) != 120
                || !layout.Components.Any(part => part.UnitId == "U-01" && part.Kind == LayoutComponentKind.Conveyor))
                throw new InvalidDataException("The bundled inspection example is invalid.");
            return new(document, LoadResult: sample);
        }, capturePresentation, canTransition);

    internal Task<ProjectTemplateUndo?> OpenFixedHeightInspectionTemplateWithUndoAsync(
        string path, Func<Action> capturePresentation, Func<bool> canTransition) =>
        OpenWithUndoAsync(async () =>
        {
            var template = await _projectFileStore.LoadWithProvenanceAsync(path);
            if (template.IsRecoveredFromBackup || template.Document.Id != "fixed-height-inspection-54")
                throw new InvalidDataException("The bundled fixed height inspection template is invalid.");

            var blank = new MachineProjectDocument { Name = template.Document.Name };
            template.Document.Id = blank.Id;
            return new(template.Document, _projectStore.SerializeForEvidence(blank));
        }, capturePresentation, canTransition);

    // Capture after the explicit save/discard decision so a completed Save As supplies the new basis.
    private Task<ProjectTemplateUndo?> OpenWithUndoAsync(
        Func<Task<ReversibleProjectTarget?>> createTarget, Func<Action> capturePresentation, Func<bool> canTransition)
    {
        if (!CanLeaveDocument()) return Task.FromResult<ProjectTemplateUndo?>(null);
        var expected = CurrentProject;
        long revision = Revision;
        return _operationGate.RunAsync<ProjectTemplateUndo?>(async () =>
        {
            if (!ReferenceEquals(CurrentProject, expected) || Revision != revision || !canTransition()) return null;
            var target = await createTarget();
            if (target is null || !ReferenceEquals(CurrentProject, expected) || Revision != revision || !canTransition()) return null;

            var decision = await _projectUnsavedChangesWorkflow.ResolveAsync();
            if (!decision.IsAccepted || !ReferenceEquals(CurrentProject, expected) || !canTransition()) return null;
            if (decision.Outcome == ProjectUnsavedChangesOutcome.Saved && HasUnsavedChanges) return null;

            var basis = _projectSession.CaptureTemplateBasis();
            string snapshot = _projectStore.Serialize(expected);
            var restorePresentation = capturePresentation();
            using var backingFile = basis.Path is { } path ? File.OpenRead(path) : null;
            if (backingFile is not null && !MatchesTemplateSavedEvidence(backingFile, basis.SavedEvidence)) return null;
            string? backingHash = Fingerprint(backingFile);

            if (!await ApplyProjectAtPathAsync(target.Document, null)) return null;

            if (target.BlankEvidence is { } blankEvidence)
            {
                _projectSession.MarkChanged();
                _projectSession.RestoreTemplateBasis(new(null, blankEvidence, 2));
            }
            var kind = target.LoadResult is null
                ? ProjectLifecycleTransitionKind.NewProjectCreated
                : ProjectLifecycleTransitionKind.BundledSampleOpened;
            _onTransitionCompleted(new(kind, target.Document, null, target.LoadResult));
            return new(snapshot, basis, backingHash, restorePresentation, target.Document, Revision, TemplateEvidenceHash());
        });
    }

    internal Task<bool> RestoreTemplateAsync(ProjectTemplateUndo undo, Func<bool> canTransition, Action<bool> setRestoring) =>
        _operationGate.RunAsync(async () =>
        {
            if (!ReferenceEquals(CurrentProject, undo.Template) || Revision != undo.TemplateRevision
                || CurrentPath is not null || !canTransition()
                || TemplateEvidenceHash() != undo.TemplateEvidenceHash) return false;

            // Exclude writes and replacement until the guarded transition finishes. Undo never
            // writes the saved file, and must leave an externally changed file and template alone.
            using var backingFile = undo.Basis.Path is { } path ? File.OpenRead(path) : null;
            if (Fingerprint(backingFile) != undo.BackingFileHash) return false;

            var original = _projectStore.Load(undo.Snapshot);
            setRestoring(true);
            try
            {
                if (!await ApplyProjectAtPathAsync(original, undo.Basis.Path)) return false;
                _projectSession.RestoreTemplateBasis(undo.Basis);
                _onTransitionCompleted(new(ProjectLifecycleTransitionKind.ProjectOpened, original, undo.Basis.Path));
                undo.RestorePresentation();
                _projectSession.RefreshDirtyState();
                return true;
            }
            finally
            {
                setRestoring(false);
            }
        });

    private bool MatchesTemplateSavedEvidence(Stream backingFile, string savedEvidence)
    {
        using var reader = new StreamReader(backingFile, leaveOpen: true);
        var fileDocument = _projectStore.Load(reader.ReadToEnd());
        var savedDocument = _projectStore.Load(savedEvidence);
        backingFile.Position = 0;
        return _projectStore.SerializeForSaveEvidence(fileDocument) == _projectStore.SerializeForSaveEvidence(savedDocument);
    }

    private string TemplateEvidenceHash() => ProjectDocumentSession.ComputeContentHash(SerializeForEvidence());

    private static string? Fingerprint(Stream? stream) =>
        stream is null ? null : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));

    internal Task<bool> CreateNewProjectAsync() => CanLeaveDocument()
        ? _operationGate.RunAsync(() => CreateNewProjectCoreAsync("Untitled"))
        : Task.FromResult(false);

    // seed는 새 문서를 적용하기 전에 초기 구성(예: 빈 유닛 1개)을 채운다. 적용 전이라 변경 이력 · 미저장 상태가 생기지 않는다.
    internal Task<bool> CreateNewProjectAsync(string? name, Action<MachineProjectDocument>? seed = null)
    {
        if (!TryNormalizeNewProjectName(name, out var normalizedName) || !CanLeaveDocument())
        {
            return Task.FromResult(false);
        }

        return _operationGate.RunAsync(() => CreateNewProjectCoreAsync(normalizedName, seed));
    }

    internal static bool TryNormalizeNewProjectName(string? candidate, out string normalizedName)
    {
        normalizedName = candidate?.Trim() ?? string.Empty;
        return normalizedName.Length is > 0 and <= NewProjectNameMaxLength;
    }

    internal Task OpenBundledSampleAsync() => CanLeaveDocument()
        ? _operationGate.RunAsync(() => OpenBundledSampleCoreAsync(_startupSamplePath))
        : Task.CompletedTask;

    internal Task OpenLargeLayoutSampleAsync() => CanLeaveDocument()
        ? _operationGate.RunAsync(() => OpenBundledSampleCoreAsync(_largeLayoutSamplePath))
        : Task.CompletedTask;

    internal Task SaveProjectAsync(string path) =>
        _projectSaveParticipant.TrackSaveAsync(
            () => _operationGate.RunAsync(() => SaveProjectCoreAsync(path)));

    internal async Task<bool> TrySaveCurrentProjectAsync(bool saveAs = false) =>
        (await TrySaveCurrentProjectWithResultAsync(saveAs)).IsSuccessful;

    internal Task<bool> TryExportRecipeFileAsync() => _operationGate.RunAsync(async () =>
    {
        await _commitFocusedEditor();
        try
        {
            if (_selectRecipeExportDestination($"{CurrentProject.Name}.ovmachine") is not { } destination)
                return false;

            var bundledDirectory = Path.Combine(AppContext.BaseDirectory, "Samples");
            await _projectSaveWorkflow.ExportCopyAsync(destination, CurrentPath, bundledDirectory);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            HandleProjectSaveFailure(exception);
            return false;
        }
    });

    internal Task<SavedRevisionUndo?> RestoreSavedRevisionAsync(
        MachineProjectDocument revision, Func<bool> canRestore, Action<bool> setRestoring, bool isSessionEdit = false) =>
        _operationGate.RunAsync<SavedRevisionUndo?>(async () =>
        {
            var current = CurrentProject;
            if (revision.Id != current.Id || !canRestore()) return null;
            if (!isSessionEdit)
            {
                var decision = await _projectUnsavedChangesWorkflow.ResolveAsync();
                if (!decision.IsAccepted || !ReferenceEquals(current, CurrentProject) || !canRestore()
                    || decision.Outcome == ProjectUnsavedChangesOutcome.Saved && HasUnsavedChanges) return null;
            }

            var basis = _projectSession.CaptureTemplateBasis();
            string snapshot = _projectStore.Serialize(current);
            ProjectRevisionHistory.Restore(revision, ProjectRevisionHistory.Snapshot(current));
            if (isSessionEdit && _projectStore.SerializeForEvidence(revision) == SerializeForEvidence()) return null;
            setRestoring(true);
            try
            {
                if (!await ApplyProjectAtPathAsync(revision, basis.Path)) return null;
                _projectSession.RestoreTemplateBasis(basis with { DisplayRevision = basis.DisplayRevision + 1 });
                _projectSession.RecordEditRevision(basis.DisplayRevision, snapshot);
                _projectSession.RefreshDirtyState();
                return new(snapshot, basis, revision, Revision, SerializeForEvidence());
            }
            finally { setRestoring(false); }
        });

    internal Task<bool> UndoSavedRevisionAsync(SavedRevisionUndo undo, Func<bool> canRestore, Action<bool> setRestoring) =>
        _operationGate.RunAsync(async () =>
        {
            if (!canRestore() || !ReferenceEquals(CurrentProject, undo.RestoredProject) || Revision != undo.RestoredRevision
                || CurrentPath != undo.Basis.Path || SerializeForEvidence() != undo.RestoredEvidence) return false;

            var original = _projectStore.Load(undo.Snapshot);
            setRestoring(true);
            try
            {
                if (!await ApplyProjectAtPathAsync(original, undo.Basis.Path)) return false;
                _projectSession.RestoreTemplateBasis(undo.Basis);
                _projectSession.RefreshDirtyState();
                return true;
            }
            finally { setRestoring(false); }
        });

    internal Task<ProjectSaveAttemptResult> TrySaveCurrentProjectWithResultAsync(bool saveAs) =>
        _projectSaveParticipant.TrackAttemptAsync(() => _operationGate.RunAsync(() => TrySaveCurrentProjectCoreAsync(saveAs)));

    internal Task<ProjectSaveParticipantResult> ObserveSaveAsync() =>
        _projectSaveParticipant.ObserveAsync();

    internal Task<ProjectSaveParticipantResult> ObserveSaveAsync(TimeSpan timeout) =>
        _projectSaveParticipant.ObserveAsync(timeout);

    internal Task<bool> CreateExampleCopyAsync(
        string sourcePath,
        string? destinationPath,
        Action<string>? openingCopy = null) => CanLeaveDocument()
        ? _operationGate.RunAsync(() => CreateExampleCopyCoreAsync(sourcePath, destinationPath, openingCopy))
        : Task.FromResult(false);

    internal Task<bool> TryResolveUnsavedChangesAsync() => CanLeaveDocument()
        ? _operationGate.RunAsync(ResolveUnsavedChangesCoreAsync)
        : Task.FromResult(false);

    internal Task<bool> ApplyProjectRecoveryAsync(ProjectDocumentRecoveryPreview preview) => CanLeaveDocument()
        ? _operationGate.RunAsync(() => ApplyProjectRecoveryCoreAsync(preview))
        : Task.FromResult(false);

    private Task<bool> ResolveUnsavedChangesCoreAsync() =>
        ResolveUnsavedChangesResultAsync();

    private async Task<bool> ResolveUnsavedChangesResultAsync() =>
        (await _projectUnsavedChangesWorkflow.ResolveAsync()).IsAccepted;

    private async Task<bool> ApplyOpenedProjectAsync(ProjectDocumentLoadResult loadResult)
    {
        ArgumentNullException.ThrowIfNull(loadResult);
        if (!await ApplyProjectAtPathAsync(loadResult.Document, loadResult.ProjectPath))
        {
            return false;
        }

        _onTransitionCompleted(new(
            ProjectLifecycleTransitionKind.ProjectOpened,
            loadResult.Document,
            _projectSession.CurrentPath,
            loadResult));
        return true;
    }

    private async Task<bool> ApplyProjectRecoveryCoreAsync(ProjectDocumentRecoveryPreview preview)
    {
        ArgumentNullException.ThrowIfNull(preview);
        if (HasUnsavedChanges
            || !string.Equals(
                NormalizePath(preview.ProjectPath),
                CurrentPath,
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        await _projectFileStore.RestoreBackupAsync(preview);
        var recoveredProject = await _projectFileStore.LoadWithProvenanceAsync(preview.ProjectPath);
        return await ApplyOpenedProjectAsync(recoveredProject);
    }

    private async Task<bool> CreateNewProjectCoreAsync(string name, Action<MachineProjectDocument>? seed = null)
    {
        if (!await ResolveUnsavedChangesCoreAsync())
        {
            return false;
        }

        var project = new MachineProjectDocument { Name = name };
        seed?.Invoke(project);
        if (!await ApplyProjectAtPathAsync(project, null))
        {
            return false;
        }

        _onTransitionCompleted(new(
            ProjectLifecycleTransitionKind.NewProjectCreated,
            CurrentProject,
            null));
        return true;
    }

    /// <summary>
    /// 코드로 만든 예제 문서를 번들 예제와 같은 전환(BundledSampleOpened)으로 연다. build가 오류 설명을 돌려주면 열지 않고 그 설명을 돌려준다.
    /// 문서를 적용 전에 다 채우므로 편집 기록이 남지 않고 저장 안 한 변경도 없다.
    /// </summary>
    internal async Task<string?> OpenGeneratedSampleAsync(string name, Func<MachineProjectDocument, string?> build)
    {
        if (!CanLeaveDocument()) return null;
        string? error = null;
        await _operationGate.RunAsync(async () =>
        {
            var project = new MachineProjectDocument { Name = name };
            error = build(project);
            if (error is not null || !await ApplyProjectAtPathAsync(project, null)) return;
            _onTransitionCompleted(new(ProjectLifecycleTransitionKind.BundledSampleOpened, project, null));
        });
        return error;
    }

    private async Task OpenBundledSampleCoreAsync(string? samplePath)
    {
        if (samplePath is null)
        {
            return;
        }

        var loadResult = await _projectFileStore.LoadWithProvenanceAsync(samplePath);
        if (!await ApplyProjectAtPathAsync(loadResult.Document, null))
        {
            return;
        }

        _onTransitionCompleted(new(
            ProjectLifecycleTransitionKind.BundledSampleOpened,
            loadResult.Document,
            null,
            loadResult));
    }

    private async Task<bool> ApplyProjectAtPathAsync(MachineProjectDocument project, string? path)
    {
        string? previousPath = CurrentPath;
        bool applied = false;
        _projectSession.SetCurrentPath(path);
        try
        {
            applied = await _applyProject(project);
            return applied;
        }
        finally
        {
            if (!applied) _projectSession.SetCurrentPath(previousPath);
        }
    }

    private async Task<ProjectSaveLifecycleResult> SaveProjectCoreAsync(string path, bool saveAs = false, bool editorCommitted = false)
    {
        if (!editorCommitted) await _commitFocusedEditor();
        var source = CurrentPath;
        if (source is not null && _projectSession.SavedAsBaseline && (saveAs || HasEditedSavedBaseline())
            && ProjectCopyDestination.TargetsProtectedPath(path, source, source))
        {
            throw new IOException(OpenVisionLanguageService.T("Project.BaselineCopyRequired"));
        }

        var receipt = saveAs && source is not null
            ? await _projectSaveWorkflow.SaveAsWithReceiptAsync(source, path, SessionId, Revision)
            : await _projectSaveWorkflow.SaveWithReceiptAsync(path, SessionId, Revision);
        var result = new ProjectSaveLifecycleResult(receipt, TryApplySave(receipt));
        _onSaveCompleted(result);
        return result;
    }

    private bool HasEditedSavedBaseline()
    {
        if (!_projectSession.SavedAsBaseline || CurrentPath is null) return false;
        RefreshDirtyState();
        return HasUnsavedChanges;
    }

    private async Task<bool> TrySaveCurrentProjectWithParticipantAsync(bool saveAs)
    {
        var result = await _projectSaveParticipant.TrackAttemptAsync(
            () => TrySaveCurrentProjectCoreAsync(saveAs));
        return result.IsSuccessful;
    }

    private async Task<ProjectSaveAttemptResult> TrySaveCurrentProjectCoreAsync(bool saveAs)
    {
        try
        {
            await _commitFocusedEditor();
            if (!saveAs && CurrentPath is { } path && !HasEditedSavedBaseline())
            {
                return new(
                    ProjectSaveAttemptOutcome.Saved,
                    await SaveProjectCoreAsync(path, editorCommitted: true));
            }

            return await TrySaveProjectAsCoreAsync();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            HandleProjectSaveFailure(exception);
            var partial = exception is ProjectAuxiliarySaveException auxiliaryFailure
                ? new ProjectSaveLifecycleResult(auxiliaryFailure.Receipt, Applied: false)
                : null;
            return new(ProjectSaveAttemptOutcome.Failed, Save: partial, Exception: exception);
        }
    }

    private async Task<ProjectSaveAttemptResult> TrySaveProjectAsCoreAsync()
    {
        var path = _selectProjectSaveAsPath(CurrentProject.Name);
        if (path is null)
        {
            return new(ProjectSaveAttemptOutcome.Cancelled);
        }

        return new(
            ProjectSaveAttemptOutcome.Saved,
            await SaveProjectCoreAsync(path, saveAs: true));
    }

    private async Task<bool> CreateExampleCopyCoreAsync(
        string sourcePath,
        string? destinationPath,
        Action<string>? openingCopy)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        var destination = string.IsNullOrWhiteSpace(destinationPath)
            ? _selectRecipeCopyDestination(Path.GetFileName(sourcePath)) : ProjectCopyDestination.CreateNew(destinationPath);

        if (destination is null || !await ResolveUnsavedChangesCoreAsync())
        {
            return false;
        }

        var copyPath = await _exampleCopyWorkflow.CopyAsync(sourcePath, destination);
        openingCopy?.Invoke(copyPath);
        return await _projectOpenWorkflow.OpenAsync(copyPath);
    }

    private static string? NormalizePath(string? path) =>
        string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path);
}
