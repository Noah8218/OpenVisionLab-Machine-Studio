using System.Globalization;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.Machine.Core.History;

/// <summary>촬영 기록에 이미지 세트 이름과 AI 생성 작업 번호를 붙인다.</summary>
public static class RunCaptureImageSetSource
{
    private const string RequestPrefix = "gen-";

    /// <summary>생성 요청의 번호를 표시용 작업 번호로 바꾼다. 선택 입력 요청의 GUID 접미사는 표시하지 않는다.</summary>
    public static string? GenIdFromRequestId(string? requestId)
    {
        if (requestId is null || !requestId.StartsWith(RequestPrefix, StringComparison.Ordinal)) return null;
        var digits = requestId.AsSpan(RequestPrefix.Length);
        int separator = digits.IndexOf('-');
        if (separator >= 0)
        {
            if (!Guid.TryParseExact(digits[(separator + 1)..], "N", out _)) return null;
            digits = digits[..separator];
        }
        if (digits.IsEmpty || !int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var number)) return null;
        return "G-" + number.ToString("D3", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 세트에서 온 촬영에 세트 이름과 항목의 GenId를 채운다. 항목 번호는 제외 항목을 뺀 목록 기준이다(런타임 카메라 컴파일러와 같은 규칙).
    /// 바뀐 촬영이 없으면 같은 record를 돌려준다. 이미 ImageSetName이 있는 촬영은 덮어쓰지 않는다.
    /// </summary>
    public static MachineRunRecord Attach(MachineRunRecord record, MachineProjectDocument? project)
    {
        if (project?.ImageSets is not { } sets) return record;

        var changed = false;
        var captures = new List<RunCaptureRecord>(record.Captures.Count);
        foreach (var capture in record.Captures)
        {
            var set = capture.ImageSetName is null && capture.ImageSetId is { } setId
                ? sets.FirstOrDefault(candidate => candidate is not null && string.Equals(candidate.Id, setId, StringComparison.Ordinal))
                : null;
            if (set is null)
            {
                captures.Add(capture);
                continue;
            }

            var sourceFile = capture.SourceRelativePath?.Replace('\\', '/');
            var genId = sourceFile is null ? null : set.Items.FirstOrDefault(item => item is not null
                && string.Equals(set.Folder + "/" + item.File, sourceFile, StringComparison.OrdinalIgnoreCase)
                && string.Equals(item.Sha256, capture.RawRaster?.ArchiveSha256 ?? capture.ContentSha256, StringComparison.OrdinalIgnoreCase))?.GenId;
            if (genId is null && set.Generation is null && capture.ImageSetItemIndex is { } index && index >= 0)
            {
                var included = set.GetRunItems(null);
                if (index < included.Count) genId = included[index].GenId;
            }

            captures.Add(capture with { ImageSetName = set.Name, ImageSetGenId = genId });
            changed = true;
        }

        return changed ? record with { Captures = captures } : record;
    }
}
