using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenVisionLab.Machine.Core.History;

using OpenVisionLab.Machine.Persistence.History;

namespace OpenVisionLab.Machine.Modules.Analysis.History;

public static class RunPairReportFile
{
    private const string LegacySchema = "openvisionlab.machine.run-pair-report/1";
    private const string Schema = "openvisionlab.machine.run-pair-report/2";
    private const string Manifest = "manifest.json";
    private const string ManifestHash = "manifest.sha256";
    private const string ComparedBytes = "compared.bin";
    private const string SelectedBytes = "selected.bin";
    private const int MaxManifestBytes = 256 * 1024;
    private const long MaxPackageBytes = 129L * 1024 * 1024;
    private static readonly JsonDocumentOptions DocumentOptions = new() { MaxDepth = 32 };
    private static readonly JsonSerializerOptions SerializerOptions = new() { MaxDepth = 32 };

    public static RunPairReport Create(MachineRunRecord comparedRun, RunCaptureRecord comparedCapture,
        MachineRunRecord selectedRun, RunCaptureRecord selectedCapture)
    {
        ValidatePair(comparedRun.Id, comparedRun.RecipeId, selectedRun.Id, selectedRun.RecipeId);
        var compared = CreateSide(comparedRun, comparedCapture, "compared");
        var selected = CreateSide(selectedRun, selectedCapture, "selected");
        return new(compared, selected);
    }

    public static void Write(string path, RunPairReport report, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ValidatePair(report.Compared.RunId, report.Compared.ProjectId, report.Selected.RunId, report.Selected.ProjectId);
        // Both versions keep their own fact keys when reopened. A present count key can hold null.
        bool hasFeedCounts = RunPairFacts.HasFeedCounts(report.Compared.Facts) || RunPairFacts.HasFeedCounts(report.Selected.Facts);
        ValidateSide(report.Compared, "compared", hasFeedCounts);
        ValidateSide(report.Selected, "selected", hasFeedCounts);
        var destination = ReportPath(path);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = hasFeedCounts ? Schema : LegacySchema,
            compared = ToManifest(report.Compared),
            selected = ToManifest(report.Selected)
        }, SerializerOptions);
        if (bytes.Length > MaxManifestBytes) throw Error("invalidPackage");

        var temporary = Path.Combine(Path.GetDirectoryName(destination)!, $".{Guid.NewGuid():N}.ovrunpair.tmp");
        bool ownsTemporary = false;
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemporary = true;
                using (var archive = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
                {
                    WriteEntry(archive, Manifest, bytes, cancellationToken);
                    WriteEntry(archive, ManifestHash, Encoding.ASCII.GetBytes(Sha(bytes)), cancellationToken);
                    WriteEntry(archive, ComparedBytes, report.Compared.Original.Bytes.Span, cancellationToken);
                    WriteEntry(archive, SelectedBytes, report.Selected.Original.Bytes.Span, cancellationToken);
                }

                if (file.Length > MaxPackageBytes) throw Error("invalidPackage");
                file.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: true);
            ownsTemporary = false;
        }
        finally
        {
            if (ownsTemporary)
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    public static RunPairReport Read(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var file = new FileStream(ReportPath(path), FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length <= 0 || file.Length > MaxPackageBytes) throw Error("invalidPackage");
        try
        {
            ValidateDirectoryCount(file);
            using var archive = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
            var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
            if (archive.Entries.Count != 4) throw Error("invalidPackage");
            foreach (var entry in archive.Entries)
            {
                if (entry.FullName is not (Manifest or ManifestHash or ComparedBytes or SelectedBytes)
                    || !entries.TryAdd(entry.FullName, entry))
                    throw Error("invalidPackage");
            }

            var manifest = ReadEntry(entries[Manifest], MaxManifestBytes, null, cancellationToken);
            var digest = Encoding.ASCII.GetString(ReadEntry(entries[ManifestHash], 64, null, cancellationToken));
            if (!IsSha(digest) || !string.Equals(Sha(manifest), digest, StringComparison.OrdinalIgnoreCase))
                throw Error("hashMismatch");

            using var document = JsonDocument.Parse(manifest, DocumentOptions);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("schema", out _))
                throw Error("invalidPackage");
            string schema = Text(root, "schema", null);
            if (schema is not (LegacySchema or Schema)) throw Error("unsupportedVersion");
            bool hasFeedCounts = schema == Schema;
            RequireFields(root, null, "schema", "compared", "selected");

            var comparedManifest = root.GetProperty("compared");
            var selectedManifest = root.GetProperty("selected");
            RequireSideFields(comparedManifest, "compared");
            RequireSideFields(selectedManifest, "selected");
            ValidatePair(Text(comparedManifest, "runId", "compared"), Text(comparedManifest, "projectId", "compared"),
                Text(selectedManifest, "runId", "selected"), Text(selectedManifest, "projectId", "selected"));

            var compared = ReadSide(comparedManifest, entries[ComparedBytes], "compared", hasFeedCounts, cancellationToken);
            var selected = ReadSide(selectedManifest, entries[SelectedBytes], "selected", hasFeedCounts, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return new(compared, selected);
        }
        catch (InvalidDataException exception) when (!exception.Data.Contains("reason"))
        {
            throw Error("invalidPackage", inner: exception);
        }
        catch (JsonException exception)
        {
            throw Error("invalidPackage", inner: exception);
        }
    }

    private static RunPairSide CreateSide(MachineRunRecord run, RunCaptureRecord capture, string role)
    {
        int captureIndex = -1;
        for (int i = 0; i < run.Captures.Count; i++)
        {
            if (!ReferenceEquals(run.Captures[i], capture)) continue;
            if (captureIndex >= 0) throw Error("invalidPackage", role);
            captureIndex = i;
        }

        if (captureIndex < 0) throw Error("invalidPackage", role);
        if (capture.Pixels is not { Length: > 0 } pixels) throw Error("missingOriginal", role);
        if (pixels.Length > RunPairOriginalValidation.MaxOriginalBytes ||
            capture.ContentLength is long recordedLength && recordedLength != pixels.Length)
            throw Error("invalidPackage", role);
        if (capture.Width is not { } width || capture.Height is not { } height ||
            !RunPairOriginalValidation.ValidDimensions(width, height))
            throw Error("invalidPackage", role);
        if (string.IsNullOrWhiteSpace(capture.PixelFormat)) throw Error("unsupportedEncoding", role);
        if (!IsSha(capture.ContentSha256)) throw Error("hashMismatch", role);

        string encoding = RunPairOriginalValidation.Identify(capture, pixels, role);
        var original = new RunPairOriginal(encoding, capture.PixelFormat, width, height, capture.ContentSha256!, pixels);
        var side = new RunPairSide(run.Id, run.RecipeId, capture.CameraId, capture.AcquisitionId,
            string.IsNullOrWhiteSpace(capture.FrameId) ? null : capture.FrameId,
            captureIndex, original, RunPairFacts.Create(run, capture));
        ValidateSide(side, role, hasFeedCounts: true);
        return side;
    }

    private static RunPairSide ReadSide(JsonElement value, ZipArchiveEntry entry, string role, bool hasFeedCounts, CancellationToken token)
    {
        var original = value.GetProperty("original");
        RequireFields(original, role, "encoding", "pixelFormat", "width", "height", "byteLength", "sha256");
        int length = Number(original, "byteLength", role);
        int width = Number(original, "width", role);
        int height = Number(original, "height", role);
        if (length != entry.Length || !RunPairOriginalValidation.ValidDimensions(width, height)) throw Error("invalidPackage", role);
        string encoding = Text(original, "encoding", role);
        string pixelFormat = Text(original, "pixelFormat", role);
        string hash = Text(original, "sha256", role);
        var payload = ReadEntry(entry, RunPairOriginalValidation.MaxOriginalBytes, role, token);

        var facts = value.GetProperty("facts");
        if (facts.ValueKind != JsonValueKind.Object) throw Error("invalidPackage", role);
        var groups = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in facts.EnumerateObject())
        {
            if (!groups.TryAdd(property.Name, property.Value)) throw Error("invalidPackage", role);
        }

        var frame = value.GetProperty("frameId");
        var side = new RunPairSide(Text(value, "runId", role), Text(value, "projectId", role),
            Text(value, "cameraId", role), Text(value, "acquisitionId", role),
            frame.ValueKind == JsonValueKind.Null ? null : Text(value, "frameId", role),
            Number(value, "captureIndex", role), new RunPairOriginal(encoding, pixelFormat, width, height, hash, payload), groups);
        ValidateSide(side, role, hasFeedCounts);
        return side;
    }

    private static void ValidatePair(string comparedRun, string comparedProject, string selectedRun, string selectedProject)
    {
        if (!Guid.TryParseExact(comparedRun, "N", out var compared) || compared == Guid.Empty ||
            string.IsNullOrWhiteSpace(comparedProject)) throw Error("invalidPackage", "compared");
        if (!Guid.TryParseExact(selectedRun, "N", out var selected) || selected == Guid.Empty ||
            compared == selected || !string.Equals(comparedProject, selectedProject, StringComparison.Ordinal))
            throw Error("invalidPackage", "selected");
    }

    private static void ValidateSide(RunPairSide side, string role, bool hasFeedCounts)
    {
        if (string.IsNullOrWhiteSpace(side.CameraId) || string.IsNullOrWhiteSpace(side.AcquisitionId)
            || side.FrameId is not null && string.IsNullOrWhiteSpace(side.FrameId) || side.CaptureIndex < 0)
            throw Error("invalidPackage", role);
        var original = side.Original;
        if (original.Bytes.IsEmpty) throw Error("missingOriginal", role);
        if (original.Bytes.Length > RunPairOriginalValidation.MaxOriginalBytes
            || !RunPairOriginalValidation.ValidDimensions(original.Width, original.Height)) throw Error("invalidPackage", role);
        if (!IsSha(original.Sha256) || !string.Equals(Sha(original.Bytes.Span), original.Sha256, StringComparison.OrdinalIgnoreCase))
            throw Error("hashMismatch", role);
        RunPairOriginalValidation.Validate(original, role);
        RunPairFacts.Validate(side.Facts, original, role, hasFeedCounts);
    }

    private static string ReportPath(string path)
    {
        if (!string.Equals(Path.GetExtension(path), ".ovrunpair", StringComparison.OrdinalIgnoreCase))
            throw Error("invalidPackage");
        return Path.GetFullPath(path);
    }

    private static void RequireSideFields(JsonElement value, string role) =>
        RequireFields(value, role, "runId", "projectId", "cameraId", "acquisitionId", "frameId", "captureIndex", "original", "facts");

    private static void RequireFields(JsonElement value, string? role, params string[] keys)
    {
        if (value.ValueKind != JsonValueKind.Object) throw Error("invalidPackage", role);
        var remaining = new HashSet<string>(keys, StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
        {
            if (!remaining.Remove(property.Name)) throw Error("invalidPackage", role);
        }

        if (remaining.Count != 0) throw Error("invalidPackage", role);
    }

    private static string Text(JsonElement parent, string name, string? role)
    {
        var value = parent.GetProperty(name);
        if (value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
            throw Error("invalidPackage", role);
        return value.GetString()!;
    }

    private static int Number(JsonElement parent, string name, string role)
    {
        var value = parent.GetProperty(name);
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out int number)) throw Error("invalidPackage", role);
        return number;
    }

    private static object ToManifest(RunPairSide side) => new
    {
        runId = side.RunId,
        projectId = side.ProjectId,
        cameraId = side.CameraId,
        acquisitionId = side.AcquisitionId,
        frameId = side.FrameId,
        captureIndex = side.CaptureIndex,
        original = new
        {
            encoding = side.Original.Encoding,
            pixelFormat = side.Original.PixelFormat,
            width = side.Original.Width,
            height = side.Original.Height,
            byteLength = side.Original.Bytes.Length,
            sha256 = side.Original.Sha256
        },
        facts = side.Facts
    };

    private static void WriteEntry(ZipArchive archive, string name, ReadOnlySpan<byte> bytes, CancellationToken token)
    {
        using var stream = archive.CreateEntry(name, CompressionLevel.NoCompression).Open();
        while (!bytes.IsEmpty)
        {
            token.ThrowIfCancellationRequested();
            int count = Math.Min(bytes.Length, 64 * 1024);
            stream.Write(bytes[..count]);
            bytes = bytes[count..];
        }
    }

    // Bound the number of entries before ZipArchive builds its directory in memory.
    // The package's length and four entries do not require ZIP64.
    private static void ValidateDirectoryCount(FileStream stream)
    {
        const int recordSize = 22;
        if (stream.Length < recordSize) throw Error("invalidPackage");
        int length = (int)Math.Min(stream.Length, ushort.MaxValue + recordSize);
        byte[] tail = new byte[length];
        long tailStart = stream.Length - length;
        stream.Position = tailStart;
        try { stream.ReadExactly(tail); }
        catch (EndOfStreamException exception) { throw Error("invalidPackage", inner: exception); }
        for (int index = length - recordSize; index >= 0; index--)
        {
            var record = tail.AsSpan(index);
            if (BinaryPrimitives.ReadUInt32LittleEndian(record) != 0x06054b50 ||
                BinaryPrimitives.ReadUInt16LittleEndian(record[20..]) != length - index - recordSize) continue;
            uint directoryLength = BinaryPrimitives.ReadUInt32LittleEndian(record[12..]);
            uint directoryOffset = BinaryPrimitives.ReadUInt32LittleEndian(record[16..]);
            if (BinaryPrimitives.ReadUInt32LittleEndian(record[4..]) != 0 ||
                BinaryPrimitives.ReadUInt16LittleEndian(record[8..]) != 4 ||
                BinaryPrimitives.ReadUInt16LittleEndian(record[10..]) != 4 ||
                directoryLength < 4 * 46 || directoryLength > 4 * (46 + 3 * ushort.MaxValue) ||
                (long)directoryOffset + directoryLength != tailStart + index)
                throw Error("invalidPackage");
            stream.Position = 0;
            return;
        }

        throw Error("invalidPackage");
    }

    private static byte[] ReadEntry(ZipArchiveEntry entry, int maxBytes, string? role, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (entry.Length <= 0 || entry.Length > maxBytes) throw Error("invalidPackage", role);
        byte[] bytes = new byte[(int)entry.Length];
        try
        {
            using var stream = entry.Open();
            int position = 0;
            while (position < bytes.Length)
            {
                token.ThrowIfCancellationRequested();
                int read = stream.Read(bytes.AsSpan(position, Math.Min(bytes.Length - position, 64 * 1024)));
                if (read == 0) throw Error("invalidPackage", role);
                position += read;
            }

            if (stream.ReadByte() != -1) throw Error("invalidPackage", role);
            return bytes;
        }
        catch (InvalidDataException exception) when (!exception.Data.Contains("reason"))
        {
            throw Error("invalidPackage", role, exception);
        }
    }

    internal static string Sha(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    internal static bool IsSha(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    internal static Exception Error(string reason, string? role = null, Exception? inner = null)
    {
        Exception exception = reason is "unsupportedVersion" or "unsupportedEncoding"
            ? new NotSupportedException("Unsupported run pair report representation.", inner)
            : new InvalidDataException("Invalid run pair report data.", inner);
        exception.Data["reason"] = reason;
        if (role is not null) exception.Data["role"] = role;
        return exception;
    }
}
