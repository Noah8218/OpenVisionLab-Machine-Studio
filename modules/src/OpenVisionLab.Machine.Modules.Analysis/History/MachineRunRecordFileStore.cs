using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Extensibility;

namespace OpenVisionLab.Machine.Persistence.History;

/// <summary>One immutable JSON file per run, including captured bytes; no automatic retention deletion.</summary>
public sealed class MachineRunRecordFileStore : IRunRecordStore, IRunRecordRetentionReader
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
    private readonly string _root;
    private Dictionary<string, (DateTimeOffset StartedAtUtc, byte[] Hash)> _retention = new(StringComparer.Ordinal);

    public MachineRunRecordFileStore(string root) => _root = Path.GetFullPath(root);

    public async Task SaveAsync(MachineRunRecord record, CancellationToken cancellationToken = default)
    {
        Validate(record, record.RecipeId);
        await WriteNewAsync(RecordPath(record.RecipeId, record.Id), JsonSerializer.SerializeToUtf8Bytes(record, Options), cancellationToken)
            .ConfigureAwait(false);
    }

    public Task SaveCylinderResetAsync(string recipeId, string runId, CylinderStopSignals signals,
        CancellationToken cancellationToken = default) =>
        WriteNewAsync(RecordPath(recipeId, runId) + ".reset", JsonSerializer.SerializeToUtf8Bytes(signals, Options), cancellationToken);

    private static async Task WriteNewAsync(string path, byte[] utf8, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path))
        {
            var existing = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            var json = Encoding.UTF8.GetString(utf8);
            if (existing == json || HasSameJson(existing, json)) return;
            throw new IOException("A different record already has this run ID.");
        }
        var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temporaryPath, utf8, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, path);
        }
        finally { if (File.Exists(temporaryPath)) File.Delete(temporaryPath); }
    }

    public async Task<RunRecordReadResult> ReadAsync(string recipeId, CancellationToken cancellationToken = default)
    {
        var directory = RecipeDirectory(recipeId);
        if (!Directory.Exists(directory)) return new([], []);
        var records = new List<MachineRunRecord>();
        var errors = new List<string>();
        foreach (var path in Directory.EnumerateFiles(directory, "*.json").Order(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await using var stream = OpenRecord(path);
                var record = await ReadValidatedRecordAsync(stream, recipeId, cancellationToken).ConfigureAwait(false);
                if (record.CylinderStop is { } stop && File.Exists(path + ".reset"))
                {
                    try
                    {
                        var reset = JsonSerializer.Deserialize<CylinderStopSignals>(
                            await File.ReadAllTextAsync(path + ".reset", cancellationToken).ConfigureAwait(false), Options);
                        record = record with { CylinderStop = stop with { AfterReset = reset } };
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
                    { errors.Add(Path.GetFileName(path + ".reset") + ": " + exception.Message); }
                }
                records.Add(record);
            }
            catch (Exception exception) when (IsRecordReadError(exception))
            { errors.Add(Path.GetFileName(path) + ": " + exception.Message); }
        }
        return new(records.OrderByDescending(record => record.StartedAtUtc).ToArray(), errors);
    }

    async Task<IReadOnlyList<string>> IRunRecordRetentionReader.ReadValidIdsAsync(string recipeId, CancellationToken cancellationToken)
    {
        var directory = RecipeDirectory(recipeId);
        if (!Directory.Exists(directory)) return [];
        var current = new Dictionary<string, (DateTimeOffset StartedAtUtc, byte[] Hash)>(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFiles(directory, "*.json").Order(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                // A file can change without changing its length or timestamp. Hash and validate under the same read handle.
                await using var stream = OpenRecord(path);
                byte[] hash;
                MachineRunRecord record;
                if (_retention.TryGetValue(path, out var previous))
                {
                    hash = await HashRecordAsync(stream, cancellationToken).ConfigureAwait(false);
                    if (hash.AsSpan().SequenceEqual(previous.Hash))
                    {
                        current.Add(path, previous);
                        continue;
                    }
                    stream.Position = 0;
                    record = await ReadValidatedRecordAsync(stream, recipeId, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    // A new file requires validation anyway. Hash the original bytes as the parser consumes them.
                    using var sha = SHA256.Create();
                    record = await ReadValidatedRecordAsync(stream, recipeId, cancellationToken, sha).ConfigureAwait(false);
                    hash = sha.Hash!;
                }
                current.Add(path, (record.StartedAtUtc, hash));
            }
            catch (Exception exception) when (IsRecordReadError(exception)) { continue; }
        }
        _retention = current;
        return current.OrderByDescending(entry => entry.Value.StartedAtUtc).ThenBy(entry => entry.Key, StringComparer.Ordinal)
            .Select(entry => Path.GetFileNameWithoutExtension(entry.Key)).ToArray();
    }

    private static async Task<byte[]> HashRecordAsync(Stream stream, CancellationToken cancellationToken)
    {
        // Avoid an asynchronous file operation for every 4 KiB of an embedded camera frame.
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            int count;
            while ((count = await stream.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) != 0)
                hash.AppendData(buffer, 0, count);
            return hash.GetHashAndReset();
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }

    private static bool IsRecordReadError(Exception exception) => exception is InvalidDataException or IOException
        or UnauthorizedAccessException or JsonException or ArgumentException or ProjectDocumentLoadException;

    private static FileStream OpenRecord(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096,
        FileOptions.Asynchronous | FileOptions.SequentialScan);

    private static async Task<MachineRunRecord> ReadValidatedRecordAsync(FileStream stream, string recipeId,
        CancellationToken cancellationToken, SHA256? sha = null)
    {
        // Probe before wrapping so the encoding marker is hashed exactly once.
        var prefix = new byte[1];
        await stream.ReadAsync(prefix, cancellationToken).ConfigureAwait(false);
        stream.Position = 0;
        using var hashing = sha is null ? null : new CryptoStream(stream, sha, CryptoStreamMode.Read, leaveOpen: true);
        var record = await ReadRecordAsync((Stream?)hashing ?? stream, prefix[0], cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidDataException("Empty run record.");
        Validate(record, recipeId);
        if (Path.GetFileNameWithoutExtension(stream.Name) != record.Id) throw new InvalidDataException("Run ID does not match its file.");
        return record;
    }

    private static async Task<MachineRunRecord?> ReadRecordAsync(Stream stream, byte firstByte, CancellationToken cancellationToken)
    {
        // ReadAllText also accepted UTF-16 and UTF-32 with a BOM. Keep those older records readable.
        if (firstByte is 0xFF or 0xFE or 0x00)
        {
            using var reader = new StreamReader(stream, leaveOpen: true);
            return JsonSerializer.Deserialize<MachineRunRecord>(
                await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false), Options);
        }
        return await JsonSerializer.DeserializeAsync<MachineRunRecord>(stream, Options, cancellationToken).ConfigureAwait(false);
    }

    private static bool HasSameJson(string left, string right)
    {
        try { return JsonNode.DeepEquals(JsonNode.Parse(left), JsonNode.Parse(right)); }
        catch (JsonException) { return false; }
    }

    public void Delete(string recipeId, string runId)
    {
        var path = RecordPath(recipeId, runId);
        File.Delete(path + ".reset");
        File.Delete(path);
    }

    /// <summary>
    /// 한 레시피에 저장된 실행 기록 파일 수. ReadAsync와 같은 파일(*.json)을 세고 내용은 읽지 않는다(시작 화면 목록용).
    /// 폴더가 없으면 0, 폴더를 읽지 못하면 null이다.
    /// </summary>
    public int? CountRecords(string recipeId)
    {
        try
        {
            var directory = RecipeDirectory(recipeId);
            return Directory.Exists(directory) ? Directory.EnumerateFiles(directory, "*.json").Count() : 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private string RecipeDirectory(string recipeId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recipeId);
        return Path.Combine(_root, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(recipeId))));
    }

    private string RecordPath(string recipeId, string runId)
    {
        if (!Guid.TryParseExact(runId, "N", out _)) throw new ArgumentException("Run ID must be a GUID in N format.", nameof(runId));
        return Path.Combine(RecipeDirectory(recipeId), runId + ".json");
    }

    private static void Validate(MachineRunRecord record, string recipeId)
    {
        if (record.SchemaVersion != 1 || record.RecipeId != recipeId || !Guid.TryParseExact(record.Id, "N", out _)
            || record.EndedAtUtc < record.StartedAtUtc || record.Outcome is not ("Completed" or "Stopped" or "Faulted")
            || record.Products is null || record.Captures is null || record.Inspections is null || record.Faults is null)
            throw new InvalidDataException("Invalid or unsupported run record.");
        var project = new ProjectDocumentStore().Load(record.AppliedRecipeJson);
        if (project.Id != recipeId) throw new InvalidDataException("Applied recipe ID does not match the record.");
        foreach (var capture in record.Captures)
        {
            if (capture.Pixels is not null && capture.ContentSha256 is not null
                && !Convert.ToHexString(SHA256.HashData(capture.Pixels)).Equals(capture.ContentSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Captured image hash does not match.");
            if (capture.RawRaster is { } raster &&
                (capture is not { Pixels: not null, ContentSha256: { } sha256, Width: int width and > 0 and <= 4096,
                        Height: int height and > 0 and <= 4096 } || !raster.MatchesSamples(sha256) || !raster.MatchesValidityMask(width * height)))
                throw new InvalidDataException("Captured raw samples or validity mask do not match.");
        }
    }
}
