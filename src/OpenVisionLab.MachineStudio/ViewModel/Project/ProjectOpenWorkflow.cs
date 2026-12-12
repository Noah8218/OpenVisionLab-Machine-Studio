using System.Text.Json;
using System.IO;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Persistence.Projects;
using OpenVisionLab.Machine.Recipes;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// Owns the file-backed project-open ordering without owning shell presentation
/// or project application state.
/// </summary>
internal sealed class ProjectOpenWorkflow
{
    private readonly ProjectDocumentFileStore _projectStore;
    private readonly Func<Task<bool>> _resolveUnsavedChanges;
    private readonly Func<ProjectDocumentLoadResult, Task<bool>> _applyOpenedProject;
    private readonly Action<Exception> _handleLoadFailure;
    private readonly Func<string?>? _selectPackageDirectory;

    internal ProjectOpenWorkflow(
        ProjectDocumentFileStore projectStore,
        Func<Task<bool>> resolveUnsavedChanges,
        Func<ProjectDocumentLoadResult, Task<bool>> applyOpenedProject,
        Action<Exception> handleLoadFailure,
        Func<string?>? selectPackageDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(projectStore);
        ArgumentNullException.ThrowIfNull(resolveUnsavedChanges);
        ArgumentNullException.ThrowIfNull(applyOpenedProject);
        ArgumentNullException.ThrowIfNull(handleLoadFailure);

        _projectStore = projectStore;
        _resolveUnsavedChanges = resolveUnsavedChanges;
        _applyOpenedProject = applyOpenedProject;
        _handleLoadFailure = handleLoadFailure;
        _selectPackageDirectory = selectPackageDirectory;
    }

    internal async Task<bool> OpenAsync(string path, bool replaceCurrent = false, Func<bool>? resolvePendingDraft = null)
    {
        if (RecipePackage.IsPackage(path))
        {
            if (_selectPackageDirectory?.Invoke() is not { } parent) return false;
            try
            {
                using var copy = await RecipePackage.PrepareImportAsync(path, parent, Path.Combine(AppContext.BaseDirectory, "Samples"));
                if (replaceCurrent && !await _resolveUnsavedChanges()) return false;
                if (resolvePendingDraft is not null && !resolvePendingDraft()) return false;
                path = copy.Publish();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                _handleLoadFailure(error);
                return false;
            }
            return await TryLoadAsync(path) is { } imported && await _applyOpenedProject(imported);
        }

        var loadResult = await TryLoadAsync(path);
        if (loadResult is null)
        {
            return false;
        }

        if (replaceCurrent)
        {
            if (!await _resolveUnsavedChanges())
            {
                return false;
            }

            loadResult = await TryLoadAsync(path);
            if (loadResult is null)
            {
                return false;
            }
        }

        if (resolvePendingDraft is not null && !resolvePendingDraft()) return false;
        return await _applyOpenedProject(loadResult);
    }

    private async Task<ProjectDocumentLoadResult?> TryLoadAsync(string path)
    {
        try
        {
            return await _projectStore.LoadWithProvenanceAsync(path);
        }
        catch (Exception exception) when (exception is IOException
                                               or UnauthorizedAccessException
                                               or JsonException
                                               or ProjectDocumentLoadException)
        {
            _handleLoadFailure(exception);
            return null;
        }
    }
}
