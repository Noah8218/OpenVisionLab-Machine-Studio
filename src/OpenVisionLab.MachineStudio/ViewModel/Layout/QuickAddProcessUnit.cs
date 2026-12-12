using System.Globalization;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 공정 라인 막대 [+ 유닛 추가](spec5 338행, 8차 카드 810행)의 순수 계산: 새 유닛의 격자 자리 · ID.
/// 모델 변경과 편집 이력은 MainViewModel이 맡는다.
/// </summary>
internal static class QuickAddProcessUnit
{
    /// <summary>그룹이 하나도 없을 때 만드는 스테이션 ID(이름은 RecipeStart.BasicUnit.GroupName).</summary>
    internal const string DefaultStationId = "ST-01";

    /// <summary>시안 격자: 2열(X 간격 1150 mm), 행 간격 320 mm. 기존 유닛 수가 i면 열 = i mod 2, 행 = i / 2.</summary>
    internal static (double X, double Y) GridOrigin(int existingUnitCount)
    {
        var index = Math.Max(0, existingUnitCount);
        return (index % 2 * 1150d, index / 2 * 320d);
    }

    /// <summary>"U-nn"(2자리 이상). 기존 "U-숫자" 중 최대 + 1이며, 이미 쓰는 ID면 계속 1씩 올린다. Guid 같은 다른 형식은 무시한다.</summary>
    internal static string NextUnitId(IEnumerable<string> existingIds)
    {
        var ids = new HashSet<string>(existingIds, StringComparer.Ordinal);
        var next = 1;
        foreach (var id in ids)
        {
            if (id.StartsWith("U-", StringComparison.Ordinal)
                && int.TryParse(id.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                && number >= next)
            {
                next = number + 1;
            }
        }

        string Format(int number) => "U-" + number.ToString("00", CultureInfo.InvariantCulture);
        while (ids.Contains(Format(next))) next++;
        return Format(next);
    }
}
