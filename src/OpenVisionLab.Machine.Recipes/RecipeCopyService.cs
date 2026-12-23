using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Persistence.Projects;
using OpenVisionLab.Machine.Simulation.Compilation;

namespace OpenVisionLab.Machine.Recipes;

/// <summary>Copies recipes and project-owned inputs without a WPF session.</summary>
public sealed class RecipeCopyService
{
    private const string ExampleSourceKey = "ovl.exampleSourceId";

    public static string ExampleSourceId(MachineProjectDocument project) =>
        project.ExtensionData is { } data && data.TryGetValue(ExampleSourceKey, out var source)
            && source.ValueKind == System.Text.Json.JsonValueKind.String && source.GetString() is { Length: > 0 } id
            ? id : project.Id;

    private readonly ProjectDocumentFileStore _files;
    private readonly ProjectDocumentStore _documents;

    public RecipeCopyService(ProjectDocumentFileStore? files = null, ProjectDocumentStore? documents = null)
    {
        _documents = documents ?? new ProjectDocumentStore();
        _files = files ?? new ProjectDocumentFileStore(_documents);
    }

    /// <summary>Exports a snapshot. Relocated references in the saved copy never modify the supplied document.</summary>
    public async Task ExportAsync(MachineProjectDocument document, string? sourcePath,
        ProjectCopyDestination destination, string protectedDirectory, Action<MachineProjectDocument>? prepareCopy = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var copy = _documents.Load(_documents.Serialize(document));
        prepareCopy?.Invoke(copy);
        using var assets = new RecipeAssetTransfer(destination.Path, $"assets/recipe-export/{Guid.NewGuid():N}");
        var references = new RecipeAssetCollector(_documents, assets, sourcePath);
        await references.CollectAsync(copy, cancellationToken).ConfigureAwait(false);
        await assets.PublishAsync(cancellationToken).ConfigureAwait(false);
        var protectedSource = sourcePath ?? Path.Combine(protectedDirectory, "R19InspectionFlow.ovmachine");
        await assets.SaveAsync(_files, copy, destination, protectedSource, [protectedDirectory], cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Stage Save As inputs at their original relative paths. The caller can check for edits before saving.
    /// Dispose the returned session even if the document is not saved.
    /// </summary>
    public async Task<PreparedRecipeCopy> PrepareSaveAsAsync(MachineProjectDocument snapshot, string sourcePath,
        ProjectCopyDestination destination, string protectedDirectory, CancellationToken cancellationToken = default)
    {
        var assets = new RecipeAssetTransfer(destination.Path, $"assets/recipe-export/{Guid.NewGuid():N}",
            preserveRelativePaths: true);
        try
        {
            var references = new RecipeAssetCollector(_documents, assets, sourcePath);
            await references.CollectAsync(snapshot, cancellationToken).ConfigureAwait(false);
            await assets.PublishAsync(cancellationToken).ConfigureAwait(false);
            return new PreparedRecipeCopy(_files, assets, sourcePath, destination, protectedDirectory);
        }
        catch
        {
            assets.Dispose();
            throw;
        }
    }

    /// <summary>Creates a new recipe identity and relocates registered height references to its own folder.</summary>
    public async Task<string> CopyExampleAsync(string sourcePath, ProjectCopyDestination destination,
        IReadOnlyList<string> protectedDirectories, CancellationToken cancellationToken = default)
    {
        string source = Path.GetFullPath(sourcePath);
        foreach (string directory in protectedDirectories)
        {
            if (ProjectCopyDestination.TargetsProtectedPath(destination.Path, source, directory)
                || destination.ExistingFileObserved &&
                   ProjectCopyDestination.TargetsProtectedPath(destination.Path + ".bak", source, directory))
                throw new RecipeCopyException(RecipeCopyError.ProtectedExample, destination.Path);
        }

        var loaded = await _files.LoadWithProvenanceAsync(source, cancellationToken).ConfigureAwait(false);
        using var sourceFile = File.Open(loaded.SourcePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var project = loaded.Document;
        // Retain the catalog identity across a new example copy without changing the authored names.
        (project.ExtensionData ??= new()).TryAdd(ExampleSourceKey, System.Text.Json.JsonSerializer.SerializeToElement(project.Id));
        project.Id = Guid.NewGuid().ToString("N");
        project.CreatedAt = project.ModifiedAt = DateTimeOffset.UtcNow;
        string?[] sets = project.Devices.Where(MachineProjectRuntimeCompiler.IsRegisteredHeightReference)
            .Select(device => device.Camera?.ImageSetId).ToArray();
        using var assets = new RecipeAssetTransfer(destination.Path, $"assets/gallery-height/{project.Id}",
            registeredHeight: true);
        if (sets.Length > 0)
            await RegisteredHeightCopy.CollectAsync(project, loaded.SourcePath, sets, assets, cancellationToken)
                .ConfigureAwait(false);

        await assets.PublishAsync(cancellationToken).ConfigureAwait(false);
        await assets.SaveAsync(_files, project, destination, loaded.SourcePath, protectedDirectories, cancellationToken)
            .ConfigureAwait(false);
        return destination.Path;
    }
}

/// <summary>Holds the checked assets until the editable document has been saved or the operation is abandoned.</summary>
public sealed class PreparedRecipeCopy : IDisposable
{
    private readonly ProjectDocumentFileStore _store;
    private readonly RecipeAssetTransfer _assets;
    private readonly string _source;
    private readonly ProjectCopyDestination _destination;
    private readonly string _protectedDirectory;

    internal PreparedRecipeCopy(ProjectDocumentFileStore store, RecipeAssetTransfer assets, string source,
        ProjectCopyDestination destination, string protectedDirectory)
    {
        _store = store;
        _assets = assets;
        _source = source;
        _destination = destination;
        _protectedDirectory = protectedDirectory;
    }

    public bool HasStagedFiles => _assets.HasStagedFiles;

    public Task SaveAsync(MachineProjectDocument document, CancellationToken cancellationToken = default) =>
        _assets.SaveAsync(_store, document, _destination, _source, [_protectedDirectory], cancellationToken);

    public void Dispose() => _assets.Dispose();
}
