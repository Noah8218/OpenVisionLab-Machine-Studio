using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

namespace OpenVisionLab.Machine.Infrastructure.Vision;

public enum ImageSetTruth { OK, NG }

public sealed record ImageSetDefect(string Kind, int X, int Y, int Width, int Height);

public sealed record ImageSetGeneratorInfo(string Name, string Version);

public sealed record ImportedImageSetItem(string File, string Sha256, long Length, int Width, int Height,
    string PixelFormat, ImageSetTruth? Truth, IReadOnlyList<ImageSetDefect> Defects);

/// <summary>Folder is project-relative with '/' separators: "assets/image-sets/&lt;id&gt;".</summary>
public sealed record ImportedImageSet(string Id, string Name, string Folder, ImageSetGeneratorInfo? Generator,
    IReadOnlyList<ImportedImageSetItem> Items);

public enum ImageSetImportNoticeKind { ManifestMissing, ManifestTruthUnreadable, ManifestEntryUnmatched, FileSkipped, ItemLimitReached }

public enum ImageSetSkipReason { UnreadableHeader, UnsupportedPixelFormat, SideTooLarge, FileTooLarge, EmptyFile, DuplicateName }

public sealed record ImageSetImportNotice(ImageSetImportNoticeKind Kind, string? File, ImageSetSkipReason? Reason = null, int Count = 0);

public enum ImageSetImportFailure { None, InvalidSetId, NoUsableImages, ManifestTooLarge, ManifestInvalid, TargetFolderNotEmpty, CopyFailed }

public enum ImageSetReconnectResult { Restored, FingerprintMismatch }

/// <summary>Failure != None means Set is null and no file was left in the project.</summary>
public sealed record ImageSetImportResult(ImportedImageSet? Set, IReadOnlyList<ImageSetImportNotice> Notices,
    ImageSetImportFailure Failure, string? FailureDetail);

/// <summary>
/// 역할: 외부 이미지 폴더·파일과 manifest.json을 읽어 프로젝트 assets/image-sets/&lt;setId&gt;/ 로 복사한다.
/// 흐름: 이름·manifest 검증 → 이미지 머리 읽기(픽셀 디코딩 없음) → 대상 폴더 확인 → tmp 쓰기 후 이동.
/// 상태: 없음(호출 한 번이 수명). 복사 도중 실패·취소하면 이번 호출이 만든 파일과 폴더를 지운다.
/// 연관 클래스: ProjectAssetPathResolver(쓰기 경로 검증), ImageSetIntegrity(가져온 목록과 파일 대조).
/// </summary>
public static class ImageSetImporter
{
    // shortcut: 임시 상한(총괄 D-E7, 실제 카메라 해상도는 결정 대기) — 사용자 값이 정해지면 바꾼다.
    public const int MaxItems = 500;
    public const int MaxSidePixels = 4096;
    public const long MaxFileBytes = 64L * 1024 * 1024;
    public const int MaxManifestBytes = 256 * 1024;

    private const string ManifestFileName = "manifest.json";
    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".bmp", ".pgm"];
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private sealed record ManifestEntry(string File, string? Truth, IReadOnlyList<ImageSetDefect> Defects);

    private sealed record Manifest(ImageSetGeneratorInfo? Generator, IReadOnlyList<ManifestEntry> Entries);

    private sealed record Candidate(string Path, string Name, int Width, int Height, string PixelFormat);

    // shortcut: 하위 폴더는 보지 않는다, 필요해지면 재귀 열거로 바꾼다.
    public static async Task<ImageSetImportResult> ImportFolderAsync(string projectRoot, string sourceFolder, string setId, string setName, CancellationToken cancellationToken = default)
    {
        var files = Directory.EnumerateFiles(sourceFolder).ToList();
        return await ImportFilesAsync(projectRoot, files, setId, setName, cancellationToken);
    }

    public static async Task<string> ArchiveGenerationSourceAsync(string projectRoot, string folder, ReadOnlyMemory<byte> pixels,
        string sha256, CancellationToken cancellationToken = default, bool gray8 = true)
    {
        var file = gray8 ? "generation-input.gray8" : "generation-input.raw";
        if (pixels.IsEmpty || pixels.Length > MaxFileBytes)
            throw new InvalidDataException("The generation source size is invalid.");
        var snapshot = pixels.ToArray();
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(snapshot)), sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The generation source no longer matches its submitted fingerprint.");

        var destination = new ProjectAssetPathResolver(projectRoot).ResolveFileForWrite($"{folder}/{file}").FullPath;
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(temporary, snapshot, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, destination);
            return file;
        }
        finally
        {
            CleanUp([temporary], null);
        }
    }

    /// <summary>Restore the same project asset without changing the recorded identity or discarding modified bytes.</summary>
    public static async Task<ImageSetReconnectResult> ReconnectAsync(string projectRoot, string folder, string file, string sha256,
        long length, string replacementFile, CancellationToken cancellationToken = default)
    {
        if (length is <= 0 or > MaxFileBytes || new FileInfo(replacementFile).Length != length)
            return ImageSetReconnectResult.FingerprintMismatch;

        var destination = new ProjectAssetPathResolver(projectRoot).ResolveFileForWrite($"{folder}/{file}").FullPath;
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var staging = new List<string>();
        try
        {
            var copied = await CopyWithHashAsync(replacementFile, temporary, staging, cancellationToken);
            if (copied.Length != length || !string.Equals(copied.Sha256, sha256, StringComparison.OrdinalIgnoreCase))
                return ImageSetReconnectResult.FingerprintMismatch;

            cancellationToken.ThrowIfCancellationRequested();
            if (string.Equals(Path.GetFullPath(replacementFile), destination, StringComparison.OrdinalIgnoreCase))
                return ImageSetReconnectResult.Restored;
            if (File.Exists(destination))
                File.Replace(temporary, destination, temporary + ".bak");
            else
                File.Move(temporary, destination);
            return ImageSetReconnectResult.Restored;
        }
        finally
        {
            CleanUp(staging, null);
        }
    }

    /// <summary>Reads one image that is already in the project: header size/format and SHA-256. Null if missing, unreadable or unsupported. Truth and defects are not read.</summary>
    public static async Task<ImportedImageSetItem?> ReadProjectImageAsync(string projectRoot, string folder, string file, CancellationToken cancellationToken = default)
    {
        try
        {
            var asset = new ProjectAssetPathResolver(projectRoot).ResolveExistingFile($"{folder}/{file}");
            if (TryReadHeader(asset.FullPath, out var width, out var height, out var pixelFormat) is not null)
            {
                return null;
            }

            await using var stream = new FileStream(asset.FullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            var sha256 = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
            return new ImportedImageSetItem(file, sha256, stream.Length, (int)width, (int)height, pixelFormat, null, []);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    public static async Task<ImageSetImportResult> ImportFilesAsync(string projectRoot, IReadOnlyList<string> sourceFiles, string setId, string setName, CancellationToken cancellationToken = default)
    {
        var notices = new List<ImageSetImportNotice>();
        var name = setName?.Trim();
        if (!IsValidSetId(setId) || string.IsNullOrEmpty(name) || name.Length > 80)
        {
            return Fail(ImageSetImportFailure.InvalidSetId, null, notices);
        }

        var manifestPath = sourceFiles.FirstOrDefault(static file => string.Equals(Path.GetFileName(file), ManifestFileName, StringComparison.OrdinalIgnoreCase));
        Manifest? manifest = null;
        if (manifestPath is null)
        {
            notices.Add(new ImageSetImportNotice(ImageSetImportNoticeKind.ManifestMissing, null));
        }
        else
        {
            if (new FileInfo(manifestPath).Length > MaxManifestBytes)
            {
                return Fail(ImageSetImportFailure.ManifestTooLarge, manifestPath, notices);
            }

            try
            {
                manifest = ParseManifest(await File.ReadAllBytesAsync(manifestPath, cancellationToken));
            }
            catch (Exception exception) when (exception is JsonException or FormatException)
            {
                return Fail(ImageSetImportFailure.ManifestInvalid, exception.Message, notices);
            }
        }

        var candidates = ReadCandidates(sourceFiles, notices, cancellationToken);
        if (candidates.Count == 0)
        {
            return Fail(ImageSetImportFailure.NoUsableImages, null, notices);
        }

        var usableNames = candidates.Select(static candidate => candidate.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (candidates.Count > MaxItems)
        {
            notices.Add(new ImageSetImportNotice(ImageSetImportNoticeKind.ItemLimitReached, null, Count: candidates.Count - MaxItems));
            candidates.RemoveRange(MaxItems, candidates.Count - MaxItems);
        }

        var entriesByName = new Dictionary<string, ManifestEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in manifest?.Entries ?? [])
        {
            var key = ManifestKey(entry.File);
            entriesByName[key] = entry;
            if (!usableNames.Contains(key))
            {
                notices.Add(new ImageSetImportNotice(ImageSetImportNoticeKind.ManifestEntryUnmatched, entry.File));
            }
        }

        var resolver = new ProjectAssetPathResolver(projectRoot);
        var folder = $"assets/image-sets/{setId}";
        var targetDirectory = Path.GetDirectoryName(resolver.ResolveFileForWrite($"{folder}/{candidates[0].Name}").FullPath)!;
        var createdDirectory = !Directory.Exists(targetDirectory);
        if (!createdDirectory && Directory.EnumerateFileSystemEntries(targetDirectory).Any())
        {
            return Fail(ImageSetImportFailure.TargetFolderNotEmpty, folder, notices);
        }

        var items = new List<ImportedImageSetItem>();
        var createdFiles = new List<string>();
        try
        {
            Directory.CreateDirectory(targetDirectory);
            foreach (var candidate in candidates)
            {
                var destination = resolver.ResolveFileForWrite($"{folder}/{candidate.Name}").FullPath;
                var tempPath = destination + ".tmp";
                var (sha256, length) = await CopyWithHashAsync(candidate.Path, tempPath, createdFiles, cancellationToken);
                File.Move(tempPath, destination);
                createdFiles.Add(destination);

                entriesByName.TryGetValue(candidate.Name, out var entry);
                var truth = ToTruth(entry?.Truth);
                if (entry?.Truth is not null && truth is null)
                {
                    notices.Add(new ImageSetImportNotice(ImageSetImportNoticeKind.ManifestTruthUnreadable, candidate.Name));
                }

                items.Add(new ImportedImageSetItem(candidate.Name, sha256, length, candidate.Width, candidate.Height,
                    candidate.PixelFormat, truth, entry?.Defects ?? []));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            CleanUp(createdFiles, createdDirectory ? targetDirectory : null);
            return Fail(ImageSetImportFailure.CopyFailed, exception.Message, notices);
        }
        catch (OperationCanceledException)
        {
            CleanUp(createdFiles, createdDirectory ? targetDirectory : null);
            throw;
        }

        var set = new ImportedImageSet(setId, name, folder, manifest?.Generator, items);
        return new ImageSetImportResult(set, notices, ImageSetImportFailure.None, null);
    }

    private static bool IsValidSetId(string? setId)
    {
        return !string.IsNullOrEmpty(setId) && setId.Length <= 64 && setId.All(static c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
    }

    private static ImageSetImportResult Fail(ImageSetImportFailure failure, string? detail, List<ImageSetImportNotice> notices)
    {
        return new ImageSetImportResult(null, notices, failure, detail);
    }

    private static ImageSetTruth? ToTruth(string? truth)
    {
        return truth switch
        {
            "OK" => ImageSetTruth.OK,
            "NG" => ImageSetTruth.NG,
            _ => null,
        };
    }

    // 이름 충돌을 거르고 머리를 읽어 쓸 수 있는 이미지만 자연 순서로 돌려준다.
    private static List<Candidate> ReadCandidates(IReadOnlyList<string> sourceFiles, List<ImageSetImportNotice> notices, CancellationToken cancellationToken)
    {
        var candidates = new List<Candidate>();
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in sourceFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = Path.GetFileName(path);
            if (!ImageExtensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!seenNames.Add(name))
            {
                notices.Add(Skipped(name, ImageSetSkipReason.DuplicateName));
                continue;
            }

            var reason = TryReadHeader(path, out var width, out var height, out var pixelFormat);
            if (reason is null)
            {
                candidates.Add(new Candidate(path, name, (int)width, (int)height, pixelFormat));
            }
            else
            {
                notices.Add(Skipped(name, reason.Value));
            }
        }

        candidates.Sort(static (left, right) => CompareNatural(left.Name, right.Name));
        return candidates;
    }

    private static ImageSetImportNotice Skipped(string name, ImageSetSkipReason reason)
    {
        return new ImageSetImportNotice(ImageSetImportNoticeKind.FileSkipped, name, reason);
    }

    // 숫자 덩어리는 수 값으로, 나머지는 OrdinalIgnoreCase로 비교하고 같으면 Ordinal로 마무리한다.
    private static int CompareNatural(string left, string right)
    {
        int i = 0, j = 0;
        while (i < left.Length && j < right.Length)
        {
            var leftIsDigit = char.IsAsciiDigit(left[i]);
            var rightIsDigit = char.IsAsciiDigit(right[j]);
            var leftEnd = RunEnd(left, i, leftIsDigit);
            var rightEnd = RunEnd(right, j, rightIsDigit);
            var leftRun = left.AsSpan(i, leftEnd - i);
            var rightRun = right.AsSpan(j, rightEnd - j);

            int result;
            if (leftIsDigit && rightIsDigit)
            {
                leftRun = leftRun.TrimStart('0');
                rightRun = rightRun.TrimStart('0');
                result = leftRun.Length != rightRun.Length
                    ? leftRun.Length.CompareTo(rightRun.Length)
                    : leftRun.CompareTo(rightRun, StringComparison.Ordinal);
            }
            else
            {
                result = leftRun.CompareTo(rightRun, StringComparison.OrdinalIgnoreCase);
            }

            if (result != 0)
            {
                return result;
            }

            i = leftEnd;
            j = rightEnd;
        }

        var remaining = (left.Length - i).CompareTo(right.Length - j);
        return remaining != 0 ? remaining : string.CompareOrdinal(left, right);
    }

    private static int RunEnd(string text, int start, bool isDigit)
    {
        var end = start;
        while (end < text.Length && char.IsAsciiDigit(text[end]) == isDigit)
        {
            end++;
        }

        return end;
    }

    #region Header

    private static ImageSetSkipReason? TryReadHeader(string path, out long width, out long height, out string pixelFormat)
    {
        width = height = 0;
        pixelFormat = "";
        try
        {
            var length = new FileInfo(path).Length;
            if (length == 0)
            {
                return ImageSetSkipReason.EmptyFile;
            }

            if (length > MaxFileBytes)
            {
                return ImageSetSkipReason.FileTooLarge;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var reason = Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".png" => ReadPng(stream, out width, out height, out pixelFormat),
                ".jpg" or ".jpeg" => ReadJpeg(stream, out width, out height, out pixelFormat),
                ".bmp" => ReadBmp(stream, out width, out height, out pixelFormat),
                _ => ReadPgm(stream, out width, out height, out pixelFormat),
            };
            if (reason is not null)
            {
                return reason;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return ImageSetSkipReason.UnreadableHeader;
        }

        if (width < 1 || height < 1)
        {
            return ImageSetSkipReason.UnreadableHeader;
        }

        return width > MaxSidePixels || height > MaxSidePixels ? ImageSetSkipReason.SideTooLarge : null;
    }

    private static ImageSetSkipReason? ReadPng(Stream stream, out long width, out long height, out string pixelFormat)
    {
        width = height = 0;
        pixelFormat = "";
        Span<byte> head = stackalloc byte[26];
        if (stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) < head.Length
            || !head[..8].SequenceEqual(PngSignature)
            || !head.Slice(12, 4).SequenceEqual("IHDR"u8))
        {
            return ImageSetSkipReason.UnreadableHeader;
        }

        width = BinaryPrimitives.ReadUInt32BigEndian(head[16..]);
        height = BinaryPrimitives.ReadUInt32BigEndian(head[20..]);
        var format = head[24] != 8 ? null : head[25] switch
        {
            0 => "Gray8",
            2 => "Rgb24",
            3 => "Indexed8",
            4 => "GrayAlpha16",
            6 => "Rgba32",
            _ => null,
        };
        pixelFormat = format ?? "";
        return format is null ? ImageSetSkipReason.UnsupportedPixelFormat : null;
    }

    private static ImageSetSkipReason? ReadJpeg(Stream stream, out long width, out long height, out string pixelFormat)
    {
        width = height = 0;
        pixelFormat = "";
        Span<byte> buffer = stackalloc byte[6];
        if (stream.ReadAtLeast(buffer[..2], 2, throwOnEndOfStream: false) < 2 || buffer[0] != 0xFF || buffer[1] != 0xD8)
        {
            return ImageSetSkipReason.UnreadableHeader;
        }

        while (true)
        {
            if (stream.ReadByte() != 0xFF)
            {
                return ImageSetSkipReason.UnreadableHeader;
            }

            int marker;
            do
            {
                marker = stream.ReadByte();
            }
            while (marker == 0xFF);

            if (marker is 0x01 or (>= 0xD0 and <= 0xD7))
            {
                continue;
            }

            // 마커 없음(EOF · 0x00), EOI, SOS까지 SOF가 없으면 읽을 수 없다.
            if (marker is < 0 or 0x00 or 0xD8 or 0xD9 or 0xDA
                || stream.ReadAtLeast(buffer[..2], 2, throwOnEndOfStream: false) < 2)
            {
                return ImageSetSkipReason.UnreadableHeader;
            }

            var segmentLength = BinaryPrimitives.ReadUInt16BigEndian(buffer);
            if (segmentLength < 2)
            {
                return ImageSetSkipReason.UnreadableHeader;
            }

            if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
            {
                if (segmentLength < 8 || stream.ReadAtLeast(buffer, 6, throwOnEndOfStream: false) < 6)
                {
                    return ImageSetSkipReason.UnreadableHeader;
                }

                height = BinaryPrimitives.ReadUInt16BigEndian(buffer[1..]);
                width = BinaryPrimitives.ReadUInt16BigEndian(buffer[3..]);
                var format = buffer[0] != 8 ? null : buffer[5] switch
                {
                    1 => "Gray8",
                    3 => "Rgb24",
                    _ => null,
                };
                pixelFormat = format ?? "";
                return format is null ? ImageSetSkipReason.UnsupportedPixelFormat : null;
            }

            var next = stream.Position + segmentLength - 2;
            if (next > stream.Length)
            {
                return ImageSetSkipReason.UnreadableHeader;
            }

            stream.Position = next;
        }
    }

    private static ImageSetSkipReason? ReadBmp(Stream stream, out long width, out long height, out string pixelFormat)
    {
        width = height = 0;
        pixelFormat = "";
        Span<byte> head = stackalloc byte[30];
        if (stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) < head.Length || head[0] != 'B' || head[1] != 'M')
        {
            return ImageSetSkipReason.UnreadableHeader;
        }

        width = BinaryPrimitives.ReadInt32LittleEndian(head[18..]);
        height = Math.Abs((long)BinaryPrimitives.ReadInt32LittleEndian(head[22..]));
        var format = BinaryPrimitives.ReadUInt16LittleEndian(head[28..]) switch
        {
            8 => "Indexed8",
            24 => "Bgr24",
            32 => "Bgra32",
            _ => null,
        };
        pixelFormat = format ?? "";
        return format is null ? ImageSetSkipReason.UnsupportedPixelFormat : null;
    }

    private static ImageSetSkipReason? ReadPgm(Stream stream, out long width, out long height, out string pixelFormat)
    {
        width = height = 0;
        pixelFormat = "";
        var first = stream.ReadByte();
        var digit = stream.ReadByte();
        if (first != 'P' || digit < '1' || digit > '6')
        {
            return ImageSetSkipReason.UnreadableHeader;
        }

        if (digit != '5')
        {
            return ImageSetSkipReason.UnsupportedPixelFormat;
        }

        width = ReadPgmNumber(stream);
        height = ReadPgmNumber(stream);
        var maxValue = ReadPgmNumber(stream);
        if (width < 0 || height < 0 || maxValue < 0)
        {
            return ImageSetSkipReason.UnreadableHeader;
        }

        if (maxValue != 255)
        {
            return ImageSetSkipReason.UnsupportedPixelFormat;
        }

        pixelFormat = "Gray8";
        return null;
    }

    /// <summary>Reads a P5 8-bit PGM header and leaves the stream at the first raster byte. False if the header is not P5 with max value 255.</summary>
    public static bool TryReadPgmHeader(Stream stream, out int width, out int height)
    {
        width = height = 0;
        if (ReadPgm(stream, out var w, out var h, out _) is not null || w < 1 || h < 1 || w > MaxSidePixels || h > MaxSidePixels)
        {
            return false;
        }

        width = (int)w;
        height = (int)h;
        return true;
    }

    // 공백과 # 주석 줄을 건너뛰고 10진수 하나를 읽는다. 숫자가 아니면 -1.
    private static long ReadPgmNumber(Stream stream)
    {
        var current = stream.ReadByte();
        while (true)
        {
            if (current == '#')
            {
                while (current != '\n' && current != -1)
                {
                    current = stream.ReadByte();
                }
            }
            else if (current is ' ' or '\t' or '\r' or '\n' or '\f' or '\v')
            {
                current = stream.ReadByte();
            }
            else
            {
                break;
            }
        }

        long value = 0;
        var digits = 0;
        while (current >= '0' && current <= '9')
        {
            if (++digits > 9)
            {
                return -1;
            }

            value = value * 10 + (current - '0');
            current = stream.ReadByte();
        }

        return digits == 0 ? -1 : value;
    }

    #endregion

    #region Manifest

    // file의 \ 를 /로 바꾸고 앞 ./ 를 떼어 마지막 경로 조각만 남긴다.
    private static string ManifestKey(string file)
    {
        var normalized = file.Replace('\\', '/');
        if (normalized.StartsWith("./", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }

        return normalized[(normalized.LastIndexOf('/') + 1)..];
    }

    // JsonDocument.Parse는 맨 앞 UTF-8 BOM을 거부하므로 메모장·PowerShell 5가 저장한 파일을 위해 건너뛴다.
    public static ReadOnlyMemory<byte> SkipUtf8Bom(byte[] bytes) => bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }) ? bytes.AsMemory(3) : bytes;

    private static Manifest ParseManifest(byte[] bytes)
    {
        using var document = JsonDocument.Parse(SkipUtf8Bom(bytes));
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException("$ must be an object.");
        }

        ImageSetGeneratorInfo? generator = null;
        if (TryGetOptional(root, "generator", out var generatorElement))
        {
            generator = new ImageSetGeneratorInfo(
                RequireString(generatorElement, "name", "$.generator.name"),
                RequireString(generatorElement, "version", "$.generator.version"));
        }

        if (!TryGetOptional(root, "items", out var itemsElement) || itemsElement.ValueKind != JsonValueKind.Array)
        {
            throw new FormatException("$.items must be an array.");
        }

        var entries = new List<ManifestEntry>();
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var index = 0;
        foreach (var item in itemsElement.EnumerateArray())
        {
            var path = $"$.items[{index++}]";
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw new FormatException($"{path} must be an object.");
            }

            var file = RequireString(item, "file", $"{path}.file");
            if (!keys.Add(ManifestKey(file)))
            {
                throw new FormatException($"{path}.file points to an image that another item already describes.");
            }

            string? truth = null;
            if (TryGetOptional(item, "truth", out var truthElement))
            {
                truth = truthElement.ValueKind == JsonValueKind.String
                    ? truthElement.GetString()
                    : throw new FormatException($"{path}.truth must be a string or null.");
            }

            entries.Add(new ManifestEntry(file, truth, ParseDefects(item, path)));
        }

        return new Manifest(generator, entries);
    }

    private static List<ImageSetDefect> ParseDefects(JsonElement item, string path)
    {
        var defects = new List<ImageSetDefect>();
        if (!TryGetOptional(item, "defects", out var defectsElement))
        {
            return defects;
        }

        if (defectsElement.ValueKind != JsonValueKind.Array)
        {
            throw new FormatException($"{path}.defects must be an array.");
        }

        var index = 0;
        foreach (var defect in defectsElement.EnumerateArray())
        {
            var defectPath = $"{path}.defects[{index++}]";
            if (defect.ValueKind != JsonValueKind.Object)
            {
                throw new FormatException($"{defectPath} must be an object.");
            }

            var kind = RequireString(defect, "kind", $"{defectPath}.kind");
            if (!TryGetOptional(defect, "box", out var box) || box.ValueKind != JsonValueKind.Array || box.GetArrayLength() != 4)
            {
                throw new FormatException($"{defectPath}.box must be an array of 4 integers.");
            }

            var values = new int[4];
            var position = 0;
            foreach (var value in box.EnumerateArray())
            {
                if (!value.TryGetInt32(out values[position++]))
                {
                    throw new FormatException($"{defectPath}.box must be an array of 4 integers.");
                }
            }

            if (values[2] < 0 || values[3] < 0)
            {
                throw new FormatException($"{defectPath}.box width and height must not be negative.");
            }

            defects.Add(new ImageSetDefect(kind, values[0], values[1], values[2], values[3]));
        }

        return defects;
    }

    // 없거나 null이면 false. 선택 키는 null을 없는 것과 같게 본다.
    private static bool TryGetOptional(JsonElement parent, string name, out JsonElement value)
    {
        return parent.TryGetProperty(name, out value) && value.ValueKind != JsonValueKind.Null;
    }

    private static string RequireString(JsonElement parent, string name, string path)
    {
        if (parent.ValueKind == JsonValueKind.Object
            && parent.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String)
        {
            return value.GetString()!;
        }

        throw new FormatException($"{path} must be a string.");
    }

    #endregion

    #region Copy

    // 원본을 읽으며 SHA-256을 계산하고 tmp에 쓴다. 만든 tmp는 실패 시 정리할 수 있게 createdFiles에 남긴다.
    private static async Task<(string Sha256, long Length)> CopyWithHashAsync(string sourcePath, string tempPath, List<string> createdFiles, CancellationToken cancellationToken)
    {
        await using var input = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        await using var output = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        createdFiles.Add(tempPath);

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long length = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, cancellationToken)) > 0)
        {
            hash.AppendData(buffer, 0, read);
            await output.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
            length += read;
        }

        await output.FlushAsync(cancellationToken);
        return (Convert.ToHexString(hash.GetHashAndReset()), length);
    }

    private static void CleanUp(List<string> createdFiles, string? createdDirectory)
    {
        // 정리는 최선 노력이다: 지우지 못해도 원래 실패(CopyFailed·취소)를 가리지 않는다.
        foreach (var file in createdFiles)
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }

        if (createdDirectory is null)
        {
            return;
        }

        try
        {
            Directory.Delete(createdDirectory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    #endregion
}
