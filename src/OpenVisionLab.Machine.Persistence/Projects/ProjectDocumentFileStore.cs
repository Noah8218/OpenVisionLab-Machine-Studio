using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.Machine.Persistence.Projects;

/// <summary>
/// Owns file-system persistence for a machine project document.
/// JSON serialization and schema normalization stay with the Core document store;
/// this adapter adds paths, atomic replacement, backup recovery, and cancellation.
/// </summary>
public sealed class ProjectDocumentFileStore
{
    private static readonly object CommittedBeforeCleanup = new();

    /// <summary>True when the document is already visible and only temporary-file cleanup failed.</summary>
    public static bool WasSavedBeforeCleanupFailure(Exception error) => error.Data[CommittedBeforeCleanup] is true;

    internal const string TemporaryCleanupPathDataKey =
        "OpenVisionLab.Machine.Persistence.ProjectDocumentFileStore.TemporaryCleanupPath";
    internal const string TemporaryCleanupFailureDataKey =
        "OpenVisionLab.Machine.Persistence.ProjectDocumentFileStore.TemporaryCleanupFailure";

    private readonly ProjectDocumentStore _documentStore;
    private readonly Action<string>? _afterTemporaryFileWritten;
    private readonly Action<string>? _beforeCommit;
    private readonly Action<string>? _deleteTemporaryFile;

    public ProjectDocumentFileStore(ProjectDocumentStore? documentStore = null)
        : this(
            documentStore,
            afterTemporaryFileWritten: null,
            beforeCommit: null,
            deleteTemporaryFile: null)
    {
    }

    internal ProjectDocumentFileStore(
        ProjectDocumentStore? documentStore,
        Action<string>? afterTemporaryFileWritten,
        Action<string>? beforeCommit,
        Action<string>? deleteTemporaryFile = null)
    {
        _documentStore = documentStore ?? new ProjectDocumentStore();
        _afterTemporaryFileWritten = afterTemporaryFileWritten;
        _beforeCommit = beforeCommit;
        _deleteTemporaryFile = deleteTemporaryFile;
    }

    public Task SaveAsync(MachineProjectDocument document, string path, CancellationToken cancellationToken = default) =>
        SaveCoreAsync(document, path, copyDestination: null, protectedSource: null, protectedDirectories: null, cancellationToken);

    public Task SaveCopyAsync(MachineProjectDocument document, ProjectCopyDestination destination, string protectedSource,
        string protectedDirectory, CancellationToken cancellationToken = default)
        => SaveCopyAsync(document, destination, protectedSource, [protectedDirectory], cancellationToken);

    public Task SaveCopyAsync(MachineProjectDocument document, ProjectCopyDestination destination, string protectedSource,
        IReadOnlyList<string> protectedDirectories, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(protectedDirectories);
        if (protectedDirectories.Count == 0)
            throw new ArgumentException("At least one protected directory is required.", nameof(protectedDirectories));
        return SaveCoreAsync(document, destination.Path, destination, protectedSource, protectedDirectories, cancellationToken);
    }

    private async Task SaveCoreAsync(MachineProjectDocument document, string path, ProjectCopyDestination? copyDestination,
        string? protectedSource, IReadOnlyList<string>? protectedDirectories, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath)
            ?? throw new ArgumentException("The project path must include a directory.", nameof(path));
        var temporaryPath = Path.Combine(
            directory,
            $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        var modifiedAt = DateTimeOffset.UtcNow;
        var json = _documentStore.SerializeForSave(document, modifiedAt);
        Exception? saveException = null;

        try
        {
            await File.WriteAllTextAsync(temporaryPath, json, cancellationToken).ConfigureAwait(false);
            _afterTemporaryFileWritten?.Invoke(temporaryPath);
            cancellationToken.ThrowIfCancellationRequested();
            // Commit begins after this observation; File.Replace/File.Move is synchronous,
            // and caller cancellation cannot undo a replacement that has started.
            _beforeCommit?.Invoke(fullPath);
            if (copyDestination is not null)
            {
                if (protectedDirectories!.Any(directory => ProjectCopyDestination.TargetsProtectedPath(fullPath, protectedSource!, directory)
                    || (copyDestination.ExistingFileObserved
                        && ProjectCopyDestination.TargetsProtectedPath(fullPath + ".bak", protectedSource!, directory))))
                    throw new IOException("The copy destination or its backup refers to a protected source file.");

                if (copyDestination.ExistingFileObserved)
                {
                    using var approved = copyDestination.OpenExpectedDestination();
                    File.Replace(temporaryPath, fullPath, fullPath + ".bak", ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(temporaryPath, fullPath, overwrite: false);
                }
            }
            else if (File.Exists(fullPath))
            {
                File.Replace(temporaryPath, fullPath, fullPath + ".bak", ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(temporaryPath, fullPath);
            }

            document.Schema = MachineProjectDocument.CurrentSchema;
            document.ModifiedAt = modifiedAt;
        }
        catch (Exception exception)
        {
            saveException = exception;
            throw;
        }
        finally
        {
            try
            {
                (_deleteTemporaryFile ?? File.Delete)(temporaryPath);
            }
            catch (Exception cleanupException)
            {
                AttachTemporaryCleanupDiagnostic(
                    saveException ?? cleanupException,
                    temporaryPath,
                    cleanupException);
                if (saveException is null)
                {
                    cleanupException.Data[CommittedBeforeCleanup] = true;
                    throw;
                }
            }
        }
    }

    public async Task<MachineProjectDocument> LoadAsync(
        string path,
        CancellationToken cancellationToken = default)
        => (await LoadWithProvenanceAsync(path, cancellationToken).ConfigureAwait(false)).Document;

    public async Task<ProjectDocumentLoadResult> LoadWithProvenanceAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        try
        {
            var document = await LoadFileAsync(fullPath, cancellationToken).ConfigureAwait(false);
            return new(
                document,
                fullPath,
                fullPath,
                ProjectDocumentLoadSource.Primary);
        }
        catch (Exception primaryException) when (ShouldTryBackup(primaryException))
        {
            try
            {
                var backupPath = fullPath + ".bak";
                var document = await LoadFileAsync(backupPath, cancellationToken).ConfigureAwait(false);
                return new(
                    document,
                    fullPath,
                    backupPath,
                    ProjectDocumentLoadSource.Backup,
                    GetRecoveryReason(primaryException));
            }
            catch (Exception backupException) when (IsExpectedLoadFailure(backupException))
            {
                if (backupException is ProjectDocumentLoadException
                    {
                        ErrorCode: ProjectDocumentLoadErrorCode.UnsupportedSchema
                    })
                {
                    ExceptionDispatchInfo.Capture(backupException).Throw();
                }

                ExceptionDispatchInfo.Capture(primaryException).Throw();
                throw;
            }
        }
    }

    /// <summary>현재 파일이 있으면 사용자의 로컬 저장 시각을 반환한다. 최근 목록에서 사라진 경로는 null이다.</summary>
    public static DateTime? GetLastSavedTime(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var file = new FileInfo(path);
            return file.Exists ? file.LastWriteTime : null;
        }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public MachineProjectDocument Load(string path) => LoadWithProvenance(path).Document;

    /// <summary>
    /// 시작 화면 목록처럼 레시피 ID만 필요할 때 쓴다. 저장 형식은 최상위 schema 다음이 id라서 파일 앞 8 KB만 읽는다.
    /// 문서를 검증하거나 파일 전체를 읽지 않는다. 읽기 실패 · JSON이 아님 · 앞부분에 최상위 id가 없으면 null이다.
    /// </summary>
    public static string? TryReadProjectId(string path)
    {
        const int ProbeBytes = 8 * 1024;
        try
        {
            var buffer = new byte[ProbeBytes];
            var length = 0;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                int read;
                while (length < buffer.Length && (read = stream.Read(buffer, length, buffer.Length - length)) > 0) length += read;
            }

            var start = length >= 3 && buffer[0] == 0xEF && buffer[1] == 0xBB && buffer[2] == 0xBF ? 3 : 0;
            var reader = new Utf8JsonReader(buffer.AsSpan(start, length - start), isFinalBlock: length < ProbeBytes, state: default);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return null;
            while (reader.Read())
            {
                if (reader.CurrentDepth == 0) return null;
                if (reader.CurrentDepth == 1 && reader.TokenType == JsonTokenType.PropertyName && reader.ValueTextEquals("id"u8))
                    return reader.Read() && reader.TokenType == JsonTokenType.String && reader.GetString() is { Length: > 0 } id ? id : null;
            }

            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Reads the explicit camera inspection settings from a small primary document for the recent list.</summary>
    public static IReadOnlyList<CameraInspectionProvider>? TryReadCameraInspectionProviders(string path)
    {
        // ponytail: bound synchronous startup I/O. Larger recipes keep the existing ID and run count.
        const int MaxMetadataBytes = 256 * 1024;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long length = stream.Length;
            if (length > MaxMetadataBytes) return null;

            var bytes = new byte[(int)length];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1) return null;

            int start = bytes.AsSpan().StartsWith("\uFEFF"u8) ? 3 : 0;
            using var json = JsonDocument.Parse(bytes.AsMemory(start));
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("devices", out var devices) || devices.ValueKind != JsonValueKind.Array)
                return null;

            if (root.TryGetProperty("schema", out var schema) &&
                (schema.ValueKind != JsonValueKind.String || !Version.TryParse(schema.GetString(), out var version) ||
                 version > Version.Parse(MachineProjectDocument.CurrentSchema)))
                return null;

            var providers = new SortedSet<CameraInspectionProvider>();
            foreach (var device in devices.EnumerateArray())
            {
                if (device.ValueKind != JsonValueKind.Object) return null;
                if (!device.TryGetProperty("camera", out var camera) || camera.ValueKind == JsonValueKind.Null) continue;

                // A legacy camera without explicit settings can follow the separate integration settings.
                if (camera.ValueKind != JsonValueKind.Object ||
                    !camera.TryGetProperty("inspection", out var inspection) || inspection.ValueKind != JsonValueKind.Object ||
                    !inspection.TryGetProperty("provider", out var saved))
                    return null;

                var provider = saved.Deserialize<CameraInspectionProvider>();
                if (!Enum.IsDefined(provider)) return null;
                providers.Add(provider);
            }

            return providers.Count > 0 ? providers.ToArray() : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public ProjectDocumentLoadResult LoadWithProvenance(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        try
        {
            var document = LoadFile(fullPath);
            return new(
                document,
                fullPath,
                fullPath,
                ProjectDocumentLoadSource.Primary);
        }
        catch (Exception primaryException) when (ShouldTryBackup(primaryException))
        {
            try
            {
                var backupPath = fullPath + ".bak";
                var document = LoadFile(backupPath);
                return new(
                    document,
                    fullPath,
                    backupPath,
                    ProjectDocumentLoadSource.Backup,
                    GetRecoveryReason(primaryException));
            }
            catch (Exception backupException) when (IsExpectedLoadFailure(backupException))
            {
                if (backupException is ProjectDocumentLoadException
                    {
                        ErrorCode: ProjectDocumentLoadErrorCode.UnsupportedSchema
                    })
                {
                    ExceptionDispatchInfo.Capture(backupException).Throw();
                }

                ExceptionDispatchInfo.Capture(primaryException).Throw();
                throw;
            }
        }
    }

    public async Task<string> RestoreBackupAsync(
        ProjectDocumentRecoveryPreview preview,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preview);
        var fullPath = Path.GetFullPath(preview.ProjectPath);
        var backupPath = Path.GetFullPath(preview.SourcePath);
        var expectedBackupPath = fullPath + ".bak";
        if (!string.Equals(backupPath, expectedBackupPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("The recovery source must be the project's .bak file.", nameof(preview));
        }

        var directory = Path.GetDirectoryName(fullPath)
            ?? throw new ArgumentException("The project path must include a directory.", nameof(preview));
        var temporaryPath = Path.Combine(
            directory,
            $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.recovery.tmp");
        var bytes = await File.ReadAllBytesAsync(backupPath, cancellationToken).ConfigureAwait(false);
        var actualHash = Convert.ToHexString(SHA256.HashData(bytes));
        if (!string.Equals(actualHash, preview.SourceHash, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The recovery source changed after the preview was created.");
        }

        _ = _documentStore.Load(Encoding.UTF8.GetString(bytes));
        try
        {
            await File.WriteAllBytesAsync(temporaryPath, bytes, cancellationToken).ConfigureAwait(false);
            if (File.Exists(fullPath))
            {
                File.Replace(temporaryPath, fullPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(temporaryPath, fullPath);
            }

            return fullPath;
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private async Task<MachineProjectDocument> LoadFileAsync(
        string path,
        CancellationToken cancellationToken)
    {
        var json = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        return _documentStore.Load(json);
    }

    private MachineProjectDocument LoadFile(string path) =>
        _documentStore.Load(File.ReadAllText(path));

    private static void AttachTemporaryCleanupDiagnostic(
        Exception target,
        string temporaryPath,
        Exception cleanupException)
    {
        target.Data[TemporaryCleanupPathDataKey] = temporaryPath;
        target.Data[TemporaryCleanupFailureDataKey] = cleanupException.ToString();
    }

    private static bool ShouldTryBackup(Exception exception) => exception switch
    {
        ProjectDocumentLoadException
        {
            ErrorCode: ProjectDocumentLoadErrorCode.UnsupportedSchema
        } => false,
        _ => IsExpectedLoadFailure(exception)
    };

    private static ProjectDocumentRecoveryReason GetRecoveryReason(Exception exception) => exception switch
    {
        FileNotFoundException or DirectoryNotFoundException => ProjectDocumentRecoveryReason.PrimaryMissing,
        UnauthorizedAccessException or IOException => ProjectDocumentRecoveryReason.PrimaryUnreadable,
        _ => ProjectDocumentRecoveryReason.PrimaryInvalid
    };

    private static bool IsExpectedLoadFailure(Exception exception) => exception switch
    {
        ProjectDocumentLoadException => true,
        JsonException => true,
        IOException => true,
        UnauthorizedAccessException => true,
        ArgumentOutOfRangeException => true,
        _ => false
    };
}
