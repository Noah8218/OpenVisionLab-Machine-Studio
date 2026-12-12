using System.IO;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Persistence.Projects;
using OpenVisionLab.Machine.Recipes;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal sealed class ProjectAuxiliarySaveException(
    ProjectDocumentSaveReceipt receipt,
    string artifact,
    Exception innerException)
    : IOException($"The project document was saved to '{receipt.SavedPath}'. Saving {artifact} failed. {innerException.Message}", innerException)
{
    internal ProjectDocumentSaveReceipt Receipt { get; } = receipt;
    internal string Artifact { get; } = artifact;
}

/// <summary>
/// Owns the file-backed project save transaction and the deterministic
/// post-save artifact phase without owning WPF presentation or shell state.
/// </summary>
internal sealed class ProjectSaveWorkflow
{
    private readonly ProjectDocumentFileStore _projectStore;
    private readonly ProjectDocumentStore _documentStore;
    private readonly RecipeCopyService _copies;
    private readonly Func<MachineProjectDocument> _getProject;
    private readonly Action<MachineProjectDocument> _prepareProject;
    private readonly Action<string> _persistScenarioBatchArtifacts;
    private readonly Action<string> _persistParticipantResults;
    private readonly Action<string> _persistVisionEvidence;

    internal ProjectSaveWorkflow(
        ProjectDocumentFileStore projectStore,
        ProjectDocumentStore documentStore,
        Func<MachineProjectDocument> getProject,
        Action<MachineProjectDocument> prepareProject,
        Action<string> persistScenarioBatchArtifacts,
        Action<string> persistParticipantResults,
        Action<string> persistVisionEvidence)
    {
        _projectStore = projectStore ?? throw new ArgumentNullException(nameof(projectStore));
        _documentStore = documentStore ?? throw new ArgumentNullException(nameof(documentStore));
        _copies = new RecipeCopyService(_projectStore, _documentStore);
        _getProject = getProject ?? throw new ArgumentNullException(nameof(getProject));
        _prepareProject = prepareProject ?? throw new ArgumentNullException(nameof(prepareProject));
        _persistScenarioBatchArtifacts = persistScenarioBatchArtifacts
            ?? throw new ArgumentNullException(nameof(persistScenarioBatchArtifacts));
        _persistParticipantResults = persistParticipantResults
            ?? throw new ArgumentNullException(nameof(persistParticipantResults));
        _persistVisionEvidence = persistVisionEvidence
            ?? throw new ArgumentNullException(nameof(persistVisionEvidence));
    }

    internal async Task<string> SaveAsync(string path)
    {
        var receipt = await SaveWithReceiptAsync(path, string.Empty, 0);
        return receipt.SavedPath;
    }

    internal async Task ExportCopyAsync(ProjectCopyDestination destination, string? sourcePath, string bundledDirectory)
    {
        try
        {
            if (RecipePackage.IsPackage(destination.Path))
                await RecipePackage.ExportAsync(_getProject(), sourcePath, destination.Path, bundledDirectory, _prepareProject);
            else
                await _copies.ExportAsync(_getProject(), sourcePath, destination, bundledDirectory, _prepareProject);
        }
        catch (RecipeCopyException error)
        {
            throw LocalizeCopyError(error);
        }
    }

    internal async Task<ProjectDocumentSaveReceipt> SaveAsWithReceiptAsync(
        string sourcePath, string path, string sessionId, long revision)
    {
        var project = _getProject();
        var selected = ProjectCopyDestination.ObserveSelection(path);
        var destination = selected.ExistingFileObserved ? selected.ApproveOverwrite() : selected;
        string evidence = _documentStore.SerializeForEvidence(project);
        var snapshot = _documentStore.Load(evidence);
        try
        {
            using var copy = await _copies.PrepareSaveAsAsync(snapshot, sourcePath, destination,
                Path.Combine(AppContext.BaseDirectory, "Samples"));
            if (!ReferenceEquals(project, _getProject()) || evidence != _documentStore.SerializeForEvidence(project))
                throw new IOException(OpenVisionLanguageService.T("Project.SaveAsRecipeChanged"));

            if (!copy.HasStagedFiles) return await SaveWithReceiptAsync(path, sessionId, revision);
            return await SaveWithReceiptAsync(path, sessionId, revision, prepared => copy.SaveAsync(prepared));
        }
        catch (RecipeCopyException error)
        {
            throw LocalizeCopyError(error);
        }
    }

    private static IOException LocalizeCopyError(RecipeCopyException error)
    {
        string key = error.Error switch
        {
            RecipeCopyError.ImageSetAssets => "Project.ExportImageSetAssets",
            RecipeCopyError.DestinationConflict => "Project.SaveAsAssetConflict",
            RecipeCopyError.PackageExists => "RecipePackage.Exists",
            RecipeCopyError.ExportPackage => "RecipePackage.ExportError",
            RecipeCopyError.UnsupportedPackageFile => "RecipePackage.UnsupportedFile",
            RecipeCopyError.PackageFileCountExceeded => "RecipePackage.TooManyFiles",
            RecipeCopyError.PackageDocumentTooLarge => "RecipePackage.DocumentTooLarge",
            RecipeCopyError.PackageContentTooLarge => "RecipePackage.ContentTooLarge",
            RecipeCopyError.PackageManifestTooLarge => "RecipePackage.ManifestTooLarge",
            RecipeCopyError.ProtectedExample => "Gallery.TemplateOverwriteRejected",
            _ => "Project.ExportInvalidAssetReference"
        };
        return new IOException(string.Format(OpenVisionLanguageService.T(key), error.Subject), error);
    }

    internal async Task<ProjectDocumentSaveReceipt> SaveWithReceiptAsync(
        string path,
        string sessionId,
        long revision,
        Func<MachineProjectDocument, Task>? writeDocument = null)
    {
        var project = _getProject()
            ?? throw new InvalidOperationException("The current project is not available.");
        _prepareProject(project);
        // spec5 7.10: 저장 이력(개정 번호 · 최근 20건)은 파일에 쓰기 전에 문서에 넣는다. 쓰기가 실패하면 되돌려 메모리와 파일을 맞춘다.
        var previousHistory = ProjectRevisionHistory.Snapshot(project);
        ProjectRevisionHistory.Record(project, _documentStore, DateTimeOffset.UtcNow);
        var contentHash = ProjectDocumentSession.ComputeContentHash(
            _documentStore.SerializeForSaveEvidence(project));
        try
        {
            if (writeDocument is null) await _projectStore.SaveAsync(project, path);
            else await writeDocument(project);
        }
        catch { ProjectRevisionHistory.Restore(project, previousHistory); throw; }

        var receipt = new ProjectDocumentSaveReceipt(sessionId, revision, Path.GetFullPath(path), contentHash);
        var artifact = "scenario batch evidence";
        try
        {
            _persistScenarioBatchArtifacts(receipt.SavedPath);
            artifact = "multi-axis commissioning results";
            _persistParticipantResults(receipt.SavedPath);
            artifact = "vision execution evidence";
            _persistVisionEvidence(receipt.SavedPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ProjectAuxiliarySaveException(receipt, artifact, exception);
        }

        return receipt;
    }
}
