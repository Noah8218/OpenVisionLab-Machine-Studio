using System.Security.Cryptography;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Infrastructure.Vision;
using OpenVisionLab.Machine.Persistence.Projects;

namespace OpenVisionLab.Machine.Recipes;

/// <summary>Owns one copy's staging files, destination read locks and publication lifetime.</summary>
internal sealed class RecipeAssetTransfer : IDisposable
{
    private readonly Dictionary<string, (long Length, string Hash)> _verified = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _directories = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _created = new();
    private readonly List<FileStream> _leases = new();
    private readonly string _directory;
    private readonly bool _registeredHeight;
    private ProjectAssetPathResolver? _source;
    private string? _stage;
    private string? _final;
    private bool _moved;
    private bool _keep;
    private bool _disposed;

    internal RecipeAssetTransfer(string destinationPath, string relativeRoot,
        bool preserveRelativePaths = false, bool registeredHeight = false)
    {
        _directory = Path.GetDirectoryName(destinationPath)!;
        RelativeRoot = relativeRoot;
        PreserveRelativePaths = preserveRelativePaths;
        _registeredHeight = registeredHeight;
    }

    internal string RelativeRoot { get; }
    internal bool PreserveRelativePaths { get; }
    internal bool HasStagedFiles => _stage is not null;
    internal IReadOnlyDictionary<string, (long Length, string Hash)> VerifiedFiles => _verified;

    internal async Task<string> StageFileAsync(string? sourcePath, string relativePath, long? length, string? hash,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (sourcePath is null) throw new RecipeCopyException(RecipeCopyError.InvalidAssetReference);
        string sourceDirectory = Path.GetDirectoryName(sourcePath)!;
        _source ??= new ProjectAssetPathResolver(sourceDirectory);
        var source = _source.ResolveExistingFile(relativePath);
        bool relocate = !string.Equals(sourceDirectory, _directory, StringComparison.OrdinalIgnoreCase);
        if (!_verified.TryGetValue(source.RelativePath, out var verified))
        {
            await using var input = File.Open(source.FullPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            verified = (input.Length, await HashAsync(input, cancellationToken).ConfigureAwait(false));
            ValidateReference(relativePath, length, hash, verified);
            if (relocate)
            {
                input.Position = 0;
                await StageStreamAsync(source.RelativePath, input, verified.Hash, cancellationToken).ConfigureAwait(false);
            }
            else _verified.Add(source.RelativePath, verified);
        }
        else ValidateReference(relativePath, length, hash, verified);

        return relocate && !PreserveRelativePaths ? $"{RelativeRoot}/{source.RelativePath}" : relativePath;
    }

    internal async Task StageHeightAsync(string name, byte[] bytes, CancellationToken cancellationToken)
    {
        using var input = new MemoryStream(bytes, writable: false);
        await StageStreamAsync(name, input, Convert.ToHexString(SHA256.HashData(bytes)), cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task<string> HashAsync(Stream stream, CancellationToken cancellationToken) =>
        Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));

    private static void ValidateReference(string path, long? length, string? hash, (long Length, string Hash) actual)
    {
        if (length.HasValue && length.Value != actual.Length ||
            hash is not null && !string.Equals(hash, actual.Hash, StringComparison.OrdinalIgnoreCase))
            throw new IOException($"Export asset differs from the recipe record: {path}");
    }

    private async Task StageStreamAsync(string relativePath, Stream input, string hash, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_stage is null)
        {
            if (_registeredHeight) EnsurePlainDirectories(Path.Combine(_directory, "assets", "gallery-height"));
            var resolver = new ProjectAssetPathResolver(_directory);
            _final = Path.GetDirectoryName(resolver.ResolveFileForWrite($"{RelativeRoot}/.recipe-assets").FullPath)!;
            string stage = _final + ".staging";
            if (Path.Exists(stage) || Path.Exists(_final)) throw new IOException($"Asset destination already exists: {_final}");
            Directory.CreateDirectory(stage);
            _stage = stage;
            if (_registeredHeight) EnsurePlainDirectories(stage);
        }
        string outputPath = new ProjectAssetPathResolver(_stage).ResolveFileForWrite(relativePath).FullPath;
        string folder = Path.GetDirectoryName(outputPath)!;
        Directory.CreateDirectory(folder);
        for (string parent = folder; parent != _stage; parent = Path.GetDirectoryName(parent)!)
            _directories.Add(Path.GetRelativePath(_stage, parent));

        await using (var output = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            _verified.Add(relativePath, (input.Length, hash));
            await input.CopyToAsync(output, token).ConfigureAwait(false);
            output.Flush(flushToDisk: true);
        }
        await using var copy = File.OpenRead(outputPath);
        if (copy.Length != input.Length || await HashAsync(copy, token).ConfigureAwait(false) != hash)
            throw new IOException($"Asset changed during copy: {relativePath}");
    }

    internal async Task PublishAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (_stage is null || _final is null) return;
        if (!PreserveRelativePaths)
        {
            if (_registeredHeight) EnsurePlainDirectories(_stage);
            Directory.Move(_stage, _final);
            _moved = true;
        }

        var target = new ProjectAssetPathResolver(PreserveRelativePaths ? _directory : _final);
        foreach (var (relative, expected) in _verified)
        {
            token.ThrowIfCancellationRequested();
            string path = target.ResolveFileForWrite(relative).FullPath;
            if (PreserveRelativePaths && !File.Exists(path))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.Move(Path.Combine(_stage, relative), path, overwrite: false);
                _created.Add(path);
            }
            var lease = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            _leases.Add(lease);
            if (lease.Length != expected.Length || await HashAsync(lease, token).ConfigureAwait(false) != expected.Hash)
                throw new RecipeCopyException(RecipeCopyError.DestinationConflict, relative);
        }
    }

    internal async Task SaveAsync(ProjectDocumentFileStore store, MachineProjectDocument document,
        ProjectCopyDestination destination, string source, IReadOnlyList<string> protectedDirectories,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_keep) throw new InvalidOperationException("This recipe copy has already been saved.");
        try
        {
            await store.SaveCopyAsync(document, destination, source, protectedDirectories, cancellationToken)
                .ConfigureAwait(false);
            _keep = true;
        }
        catch (Exception error)
        {
            // A committed document already depends on its assets even if cleanup then failed.
            _keep = ProjectDocumentFileStore.WasSavedBeforeCleanupFailure(error);
            throw;
        }
    }

    private static void EnsurePlainDirectories(string path)
    {
        for (DirectoryInfo? parent = new DirectoryInfo(path); parent is not null; parent = parent.Parent)
        {
            FileAttributes attributes = parent.Attributes;
            if (attributes != (FileAttributes)(-1) && (attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("A height copy cannot use a linked directory.");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var lease in _leases) lease.Dispose();
        if (!_keep)
        {
            foreach (var file in _created)
            {
                try { File.Delete(file); }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
            }
        }

        string? root = _moved ? _final : _stage;
        if ((_keep && _moved) || root is null || !Directory.Exists(root)) return;
        try
        {
            if (_registeredHeight) EnsurePlainDirectories(root);
            if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) return;
            var resolver = new ProjectAssetPathResolver(root);
            foreach (string relative in _verified.Keys)
            {
                if (PreserveRelativePaths && _created.Contains(Path.Combine(_directory, relative))) continue;
                File.Delete(resolver.ResolveFileForWrite(relative).FullPath);
            }
            foreach (var directory in _directories.OrderByDescending(path => path.Length))
                Directory.Delete(Path.Combine(root, directory));
            Directory.Delete(root);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Never remove unrecognized files, and keep the original save error.
        }
    }
}
