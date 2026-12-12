using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Infrastructure.Vision;
using OpenVisionLab.Machine.Persistence.Projects;

namespace OpenVisionLab.Machine.Recipes;

/// <summary>Transfers one recipe snapshot and its project-owned camera files, including revision inputs.</summary>
public static class RecipePackage
{
    public const string Extension = ".ovmachinepack";
    internal const string DocumentName = "recipe.ovmachine";
    private const string ManifestName = "manifest.json";
    private const int MaxFiles = 4096;
    private const int MaxManifestBytes = 2 * 1024 * 1024;
    private const int MaxDocumentBytes = 32 * 1024 * 1024;
    private const long MaxContentBytes = 1024L * 1024 * 1024;

    private sealed record PackageFile(string Name, long Length, string Sha256);
    private sealed record Manifest(int Version, PackageFile[] Files);

    public static bool IsPackage(string path) => string.Equals(Path.GetExtension(path), Extension, StringComparison.OrdinalIgnoreCase);

    /// <summary>Creates a new package. Neither the supplied document nor an existing file is replaced.</summary>
    public static async Task ExportAsync(MachineProjectDocument document, string? sourcePath, string packagePath,
        string? protectedDirectory = null, Action<MachineProjectDocument>? prepareCopy = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string target = Path.GetFullPath(packagePath);
        if (Path.Exists(target)) throw new RecipeCopyException(RecipeCopyError.PackageExists);
        var store = new ProjectDocumentStore();
        var snapshot = store.Load(store.Serialize(document));
        prepareCopy?.Invoke(snapshot);
        try
        {
            CheckDestination(target, protectedDirectory);
            var source = sourcePath is null ? null : Path.GetFullPath(sourcePath);
            var assets = await CollectAsync(store, snapshot, source, target, cancellationToken).ConfigureAwait(false);
            var json = Encoding.UTF8.GetBytes(store.SerializeForSave(snapshot, DateTimeOffset.UtcNow));
            var files = new List<PackageFile> { new(DocumentName, json.Length, Convert.ToHexString(SHA256.HashData(json))) };
            foreach (var (name, file) in assets) files.Add(new(name, file.Length, file.Hash));
            var manifest = new Manifest(1, files.ToArray());
            CheckManifest(manifest);
            byte[] metadata = JsonSerializer.SerializeToUtf8Bytes(manifest);
            if (metadata.Length > MaxManifestBytes) throw new RecipeCopyException(RecipeCopyError.PackageManifestTooLarge);

            var resolver = source is null ? null : new ProjectAssetPathResolver(Path.GetDirectoryName(source)!);
            string temporary = Path.Combine(Path.GetDirectoryName(target)!, Path.GetRandomFileName());
            var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true);
            bool published = false;
            try
            {
                await using (output)
                using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
                {
                    await using (var entry = zip.CreateEntry(ManifestName).Open())
                        await entry.WriteAsync(metadata, cancellationToken).ConfigureAwait(false);
                    foreach (var file in files)
                    {
                        await using Stream input = file.Name == DocumentName ? new MemoryStream(json, writable: false)
                            : File.OpenRead(resolver!.ResolveExistingFile(file.Name).FullPath);
                        await using var entry = zip.CreateEntry(file.Name, CompressionLevel.Fastest).Open();
                        await CopyVerifiedAsync(input, entry, file, cancellationToken).ConfigureAwait(false);
                    }
                }
                cancellationToken.ThrowIfCancellationRequested();
                File.Move(temporary, target, overwrite: false);
                published = true;
            }
            finally
            {
                if (!published) File.Delete(temporary);
            }
        }
        catch (RecipeCopyException) { throw; }
        catch (Exception error) when (IsFileError(error))
        {
            throw new RecipeCopyException(RecipeCopyError.ExportPackage, inner: error);
        }
    }

    /// <summary>Verifies a package under the chosen parent. Dispose to cancel, or publish a new editable copy.</summary>
    public static async Task<PreparedRecipeImport> PrepareImportAsync(string packagePath, string parentDirectory,
        string? protectedDirectory = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string path = Path.GetFullPath(packagePath);
        string parent = Path.GetFullPath(parentDirectory);
        PreparedRecipeImport? staged = null;
        try
        {
            CheckDestination(Path.Combine(parent, DocumentName), protectedDirectory);
            await using var input = File.OpenRead(path);
            if (input.Length > MaxContentBytes + 16 * 1024 * 1024) throw new InvalidDataException("Package is too large.");
            using var zip = new ZipArchive(input, ZipArchiveMode.Read);
            if (zip.Entries.Count is < 2 or > MaxFiles + 1 || zip.GetEntry(ManifestName) is not { } metadata ||
                metadata.Length is < 1 or > MaxManifestBytes)
                throw new InvalidDataException("Unexpected package directory.");

            byte[] bytes = new byte[metadata.Length];
            await using (var entry = metadata.Open())
            {
                await entry.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
                if (entry.ReadByte() != -1) throw new InvalidDataException("Invalid manifest length.");
            }
            var manifest = JsonSerializer.Deserialize<Manifest>(bytes);
            CheckManifest(manifest);
            if (zip.Entries.Count != manifest!.Files.Length + 1) throw new InvalidDataException("Unexpected package contents.");
            staged = new PreparedRecipeImport(parent, Path.GetFileNameWithoutExtension(path));
            foreach (var file in manifest.Files)
            {
                var entry = zip.GetEntry(file.Name);
                if (entry is null || entry.Length != file.Length || (entry.ExternalAttributes & 0xF0000000u) == 0xA0000000u ||
                    (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Invalid package entry.");
                await using var source = entry.Open();
                await using var output = staged.CreateFile(file.Name);
                await CopyVerifiedAsync(source, output, file, cancellationToken).ConfigureAwait(false);
            }

            var store = new ProjectDocumentStore();
            string json = await File.ReadAllTextAsync(staged.DocumentPath, cancellationToken).ConfigureAwait(false);
            using (var payload = JsonDocument.Parse(json))
            {
                var root = payload.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schema", out var schema) ||
                    schema.ValueKind != JsonValueKind.String || !root.TryGetProperty("id", out var id) ||
                    id.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(id.GetString()))
                    throw new InvalidDataException("A package must contain an identified recipe.");
            }
            var document = store.Load(json);
            var assets = await CollectAsync(store, document, staged.DocumentPath, staged.DocumentPath, cancellationToken).ConfigureAwait(false);
            if (assets.Count != manifest.Files.Length - 1 || manifest.Files.Skip(1).Any(file => !assets.ContainsKey(file.Name)))
                throw new InvalidDataException("The archive includes files outside the recipe.");
            cancellationToken.ThrowIfCancellationRequested();
            var result = staged;
            staged = null;
            return result;
        }
        catch (Exception error) when (error is InvalidDataException or JsonException or ProjectDocumentLoadException
            or ArgumentException or RecipeCopyException or EndOfStreamException or FileNotFoundException)
        {
            throw new RecipeCopyException(RecipeCopyError.InvalidPackage, inner: error);
        }
        catch (Exception error) when (IsFileError(error))
        {
            throw new RecipeCopyException(RecipeCopyError.ImportPackage, inner: error);
        }
        finally
        {
            staged?.Dispose();
        }
    }

    private static async Task<IReadOnlyDictionary<string, (long Length, string Hash)>> CollectAsync(
        ProjectDocumentStore store, MachineProjectDocument document, string? source, string destination, CancellationToken token)
    {
        // The original directory selects the collector's verification path, without copying or rewriting references.
        using var transfer = new RecipeAssetTransfer(source ?? destination, string.Empty, preserveRelativePaths: true);
        await new RecipeAssetCollector(store, transfer, source).CollectAsync(document, token).ConfigureAwait(false);
        return transfer.VerifiedFiles;
    }

    private static void CheckDestination(string path, string? protectedDirectory)
    {
        if (protectedDirectory is not null &&
            ProjectCopyDestination.TargetsProtectedPath(path, Path.Combine(protectedDirectory, DocumentName), protectedDirectory))
            throw new RecipeCopyException(RecipeCopyError.ProtectedExample);
        for (var parent = Directory.GetParent(path); parent is not null; parent = parent.Parent)
        {
            if (!parent.Exists || (parent.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Choose an existing directory without links.");
        }
    }

    private static void CheckManifest(Manifest? manifest)
    {
        if (manifest is not { Version: 1, Files.Length: > 0 } ||
            manifest.Files[0] is not { Name: DocumentName, Length: > 0 })
            throw new InvalidDataException("Unsupported recipe package.");
        if (manifest.Files.Length > MaxFiles) throw new RecipeCopyException(RecipeCopyError.PackageFileCountExceeded);
        if (manifest.Files[0].Length > MaxDocumentBytes) throw new RecipeCopyException(RecipeCopyError.PackageDocumentTooLarge);
        long remaining = MaxContentBytes;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in manifest.Files)
        {
            if (file is null || string.IsNullOrWhiteSpace(file.Name) || !names.Add(file.Name) ||
                file.Length < 0 || file.Sha256 is not { Length: 64 })
                throw new InvalidDataException("Invalid recipe package file.");
            if (file.Length > remaining) throw new RecipeCopyException(RecipeCopyError.PackageContentTooLarge);
            if (file.Name != DocumentName) ValidateAssetName(file.Name);
            remaining -= file.Length;
        }
    }

    private static void ValidateAssetName(string name)
    {
        if (Path.GetExtension(name).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg" or ".bmp" or ".pgm" or ".ppm" or ".tif"
            or ".tiff" or ".gray8" or ".raw" or ".bin" or ".valid" or ".c3d"))
            throw new RecipeCopyException(RecipeCopyError.UnsupportedPackageFile, Path.GetFileName(name));
        foreach (string segment in name.Split('/'))
        {
            if (segment.Length is 0 or > 255 || segment.EndsWith('.') || segment.EndsWith(' ') ||
                segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || segment.Contains('\\') || segment.Contains(':'))
                throw new InvalidDataException("Invalid package asset path.");
            string stem = segment.Split('.')[0].TrimEnd().ToUpperInvariant();
            if (stem is "CON" or "AUX" or "PRN" or "NUL" or "CONIN$" or "CONOUT$" ||
                stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
                && "0123456789¹²³".Contains(stem[3])) throw new InvalidDataException("Reserved package asset name.");
        }
    }

    private static async Task CopyVerifiedAsync(Stream input, Stream output, PackageFile file, CancellationToken token)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[65536];
        long remaining = file.Length;
        while (remaining > 0)
        {
            int size = (int)Math.Min(remaining, buffer.Length);
            await input.ReadExactlyAsync(buffer.AsMemory(0, size), token).ConfigureAwait(false);
            hash.AppendData(buffer, 0, size);
            await output.WriteAsync(buffer.AsMemory(0, size), token).ConfigureAwait(false);
            remaining -= size;
        }
        if (input.ReadByte() != -1 || !file.Sha256.Equals(Convert.ToHexString(hash.GetHashAndReset()), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The recipe file length or fingerprint changed.");
    }

    private static bool IsFileError(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException or ArgumentException;
}
