using System.Buffers;
using System.Security.Cryptography;
using OpenVisionLab.Machine.Core.History;

namespace OpenVisionLab.Machine.Persistence.History;

/// <summary>촬영 기록이 가리키는 레시피 폴더의 원본 이미지를 지문과 대조해 읽는다.</summary>
public static class RunCaptureSources
{
    public static async Task<MachineRunRecord> PreserveAsync(MachineRunRecord record, CancellationToken cancellationToken = default)
    {
        var captures = new List<RunCaptureRecord>();
        foreach (var capture in record.Captures)
        {
            captures.Add(await ReadAsync(record.ProjectPath, capture, cancellationToken).ConfigureAwait(false));
        }
        return record with { Captures = captures.ToArray() };
    }

    // 화면 쪽이 "파일이 바뀜"을 다른 읽기 오류와 구별해 안내할 수 있게 문구를 고정한다.
    public const string SourceChangedMessage = "The source no longer matches the captured frame hash.";

    public static bool IsSourceMissing(string? projectPath, string relativePath)
    {
        if (projectPath is null) return false;
        try
        {
            return !File.Exists(ResolveCaptureSource(projectPath, relativePath));
        }
        catch (Exception error) when (error is IOException or ArgumentException or NotSupportedException)
        {
            // 경로를 해석할 수 없으면 파일 누락으로 단정하지 않는다.
            return false;
        }
    }

    public static async Task<RunCaptureRecord> ReadAsync(string? projectPath, RunCaptureRecord capture, CancellationToken cancellationToken = default)
    {
        if (capture.Pixels is not null || capture.SourceRelativePath is null) return capture;
        try
        {
            var source = ResolveCaptureSource(projectPath, capture.SourceRelativePath);
            var bytes = await File.ReadAllBytesAsync(source, cancellationToken).ConfigureAwait(false);
            if (!MatchesCaptureHash(capture, SHA256.HashData(bytes)))
                throw new IOException(SourceChangedMessage);
            return capture with { Pixels = bytes };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        { return capture with { ImageError = exception.Message }; }
    }

    /// <summary>Projects a stored capture from a verified read-only stream without materializing the original bytes.</summary>
    public static async Task<T?> ProjectAsync<T>(string? projectPath, RunCaptureRecord capture,
        Func<Stream, CancellationToken, T?> project, CancellationToken token) where T : class
    {
        if (capture.SourceRelativePath is not { } relative || capture.ContentSha256 is null) return null;
        try
        {
            var source = ResolveCaptureSource(projectPath, relative);
            using var stream = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, useAsync: true);
            if (!MatchesCaptureHash(capture, await HashCaptureStreamAsync(stream, token).ConfigureAwait(false))) return null;
            token.ThrowIfCancellationRequested();
            stream.Position = 0;
            return project(stream, token);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static bool MatchesCaptureHash(RunCaptureRecord capture, byte[] hash) =>
        Convert.ToHexString(hash).Equals(capture.ContentSha256, StringComparison.OrdinalIgnoreCase);

    private static async Task<byte[]> HashCaptureStreamAsync(Stream source, CancellationToken token)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        // Hash in large blocks while keeping the file stream's buffer small for the later row reads.
        var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            int read;
            while ((read = await source.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) != 0)
                sha.AppendData(buffer.AsSpan(0, read));
            return sha.GetHashAndReset();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static string ResolveCaptureSource(string? projectPath, string relative)
    {
        if (projectPath is null) throw new IOException("Source project path was not recorded.");
        var directory = Path.GetDirectoryName(Path.GetFullPath(projectPath))!;
        var source = Path.GetFullPath(Path.Combine(directory, relative));
        if (!source.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("The frame source is outside the recipe directory.");
        return source;
    }
}
