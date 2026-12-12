using System.Security.Cryptography;

namespace OpenVisionLab.Machine.Infrastructure.Vision;

public enum ImageSetIntegrityProblemKind { Missing, PathInvalid, LengthChanged, ContentChanged }

public sealed record ImageSetIntegrityProblem(string File, ImageSetIntegrityProblemKind Kind);

/// <summary>
/// 역할: 레시피에 적힌 이미지 목록(파일·해시·길이)과 프로젝트 안 실제 파일을 대조해 문제 목록을 돌려준다.
/// 흐름: 경로 확인 → 길이 비교 → 길이가 같을 때만 SHA-256 비교.
/// 상태: 없음(호출 한 번이 수명), 파일을 바꾸지 않는다.
/// 연관 클래스: ProjectAssetPathResolver(경로 검증), ImageSetImporter(목록의 출처).
/// </summary>
public static class ImageSetIntegrity
{
    public static async Task<IReadOnlyList<ImageSetIntegrityProblem>> CheckAsync(string projectRoot, string folder,
        IEnumerable<(string File, string Sha256, long Length)> items, CancellationToken cancellationToken = default)
    {
        var resolver = new ProjectAssetPathResolver(projectRoot);
        var problems = new List<ImageSetIntegrityProblem>();
        foreach (var (file, sha256, length) in items)
        {
            cancellationToken.ThrowIfCancellationRequested();

            ProjectAssetPath asset;
            try
            {
                asset = resolver.ResolveExistingFile(folder + "/" + file);
            }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
                problems.Add(new ImageSetIntegrityProblem(file, ImageSetIntegrityProblemKind.Missing));
                continue;
            }
            catch (Exception exception) when (exception is ArgumentException or UnauthorizedAccessException)
            {
                problems.Add(new ImageSetIntegrityProblem(file, ImageSetIntegrityProblemKind.PathInvalid));
                continue;
            }

            if (new FileInfo(asset.FullPath).Length != length)
            {
                problems.Add(new ImageSetIntegrityProblem(file, ImageSetIntegrityProblemKind.LengthChanged));
                continue;
            }

            await using var stream = new FileStream(asset.FullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
            var actualHash = Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken));
            if (!string.Equals(actualHash, sha256, StringComparison.OrdinalIgnoreCase))
            {
                problems.Add(new ImageSetIntegrityProblem(file, ImageSetIntegrityProblemKind.ContentChanged));
            }
        }

        return problems;
    }
}
