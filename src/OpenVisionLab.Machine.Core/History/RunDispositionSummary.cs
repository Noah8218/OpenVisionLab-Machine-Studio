namespace OpenVisionLab.Machine.Core.History;

/// <summary>
/// 역할: 한 배출 위치에서 나온 제품의 OK · NG · 판정 없음 수를 담는다.
/// 흐름: RunDispositionSummary.From이 Exited 제품을 ExitRoute로 묶어 만든다.
/// 상태: 불변 값이며 소유 상태가 없다.
/// 연관 클래스: RunDispositionSummary(Exits 항목), RunProductRecord(집계 원본).
/// </summary>
public sealed record RunExitDisposition(string Route, int Ok, int Ng, int WithoutVerdict, string? PositionId = null);

/// <summary>
/// 역할: 실행 기록의 제품 판정 · 배출 위치별 수 · 장비 잔류 제품을 요약한다.
/// 흐름: MachineRunRecord.Products에서 Instance만 골라 판정, 배출 위치, 잔류 순으로 센다. 배출 위치 id가 있으면 이름이 같아도 따로 센다.
/// 상태: 불변 값이며 기록을 고치지 않고 소유 상태가 없다.
/// 연관 클래스: MachineRunRecord(입력), RunProductRecord(제품 한 건), RunExitDisposition(배출 위치별 수).
/// </summary>
public sealed record RunDispositionSummary(int Products, int Ok, int Ng, int WithoutVerdict,
    IReadOnlyList<RunExitDisposition> Exits, int Remaining, IReadOnlyList<string> RemainingUnitIds, int Components)
{
    public static RunDispositionSummary From(MachineRunRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var instances = record.Products.Where(product => product.IdentityKind == "Instance").ToList();
        var exits = instances.Where(product => product.State == "Exited")
            .GroupBy(product => (Route: product.ExitRoute ?? "", PositionId: product.ExitPositionId))
            .OrderBy(group => group.Key.Route, StringComparer.Ordinal).ThenBy(group => group.Key.PositionId, StringComparer.Ordinal)
            .Select(group => new RunExitDisposition(group.Key.Route, group.Count(product => product.Verdict == "OK"),
                group.Count(product => product.Verdict == "NG"), group.Count(product => product.Verdict is not ("OK" or "NG")), group.Key.PositionId))
            .ToList();
        var remaining = instances.Where(product => product.State != "Exited").ToList();
        var remainingUnitIds = remaining.Select(product => product.UnitId).OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        int instanceOk = instances.Count(product => product.Verdict == "OK"), instanceNg = instances.Count(product => product.Verdict == "NG");
        // 흐름이 꺼진 고정 지그의 사이클 판정은 제품 기록이 없어 별도 합계로 더한다(판정 없음에는 영향 없음).
        int fixedOk = record.FixedCycleOk ?? 0, fixedNg = record.FixedCycleNg ?? 0;
        return new RunDispositionSummary(instances.Count + fixedOk + fixedNg, instanceOk + fixedOk, instanceNg + fixedNg, instances.Count - instanceOk - instanceNg, exits, remaining.Count, remainingUnitIds, record.Products.Count - instances.Count);
    }
}
