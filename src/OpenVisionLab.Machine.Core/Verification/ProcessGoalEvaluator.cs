using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.Machine.Core.Verification;

public enum ProcessGoalState { Pass, Fail, Unverified }

public sealed record ProcessGoalResult(ProcessGoalState State, string Text)
{
    public int MissingVerdictCount { get; init; }
    public RunProductCoverage? ProductCoverage { get; init; }
}

/// <summary>Eject shape of a unit sequence: no eject step, exits without OK/NG routes, or exits with OK/NG routes.</summary>
public enum ProcessGoalShape { NoEject, SingleEject, OkNgRoutes }

/// <summary>Judges a unit's stored verification goal against a run record (spec5 R5D0, R5D0b). UI text is Korean literals because Core cannot reference Localization.</summary>
public static class ProcessGoalEvaluator
{
    private const string Exited = "Exited";

    public static ProcessGoalResult Evaluate(MachineRunRecord record, MachineUnitDefinition unit,
        IReadOnlyList<double>? axisCompletedPositions = null, int unitCycles = 0, ProcessGoalShape? shape = null, bool inspectionExpected = true)
    {
        if (unit.Goal is not { } goal)
            return new(ProcessGoalState.Unverified, "검증 목표 미설정 — 정상 완료만으로 공정 합격을 뜻하지 않습니다.");
        if (record.Outcome != "Completed")
            return new(ProcessGoalState.Unverified, "실행이 정상 완료되지 않아 목표를 확인하지 않았습니다.");

        if (goal.Kind == "axis")
        {
            var target = goal.Positions ?? [];
            var done = axisCompletedPositions ?? [];
            // shortcut: 실행 기록에 축 완료 위치가 없어 호출부가 넘겨야 함, 결과 창 연결 단계에서 기록 추가
            var ok = unitCycles > 0 && target.Count > 0 && done.Count == unitCycles * target.Count
                && done.Select((value, index) => Math.Abs(value - target[index % target.Count]) <= 0.01).All(match => match);
            var doneText = done.Count == 0 ? "기록 없음" : string.Join(" → ", done.Select(F1));
            var targetText = string.Join(" → ", target.Select(value => value.ToString("R", CultureInfo.InvariantCulture)));
            return new(ok ? ProcessGoalState.Pass : ProcessGoalState.Fail, $"완료 위치 {doneText} mm / 목표 {targetText} mm");
        }

        var products = UnitProducts(record, unit.Id);
        var result = EvaluateProducts(record, goal, products, shape, inspectionExpected);
        if (result.State == ProcessGoalState.Fail || unit.FixedJigEnabled == true
            || RunProductCoverage.From(record) is not { IsIncomplete: true } coverage)
            return result;

        var text = $"실행 전체 제품 기록 확인 필요 · 실제 투입 {coverage.ActualFeedCount}개 · 고유 제품 기록 {coverage.RecordedProductCount}개";
        if (coverage.LedgerProductCount is int ledgerCount) text += $" · 장부 {ledgerCount}개";
        if (coverage.DuplicateProductRecordCount > 0 || coverage.DuplicateLedgerIdCount > 0)
            text += $" · 제품 기록 중복 {coverage.DuplicateProductRecordCount}건 · 장부 중복 {coverage.DuplicateLedgerIdCount}건";
        return new(ProcessGoalState.Unverified, text) { ProductCoverage = coverage };
    }

    private static ProcessGoalResult EvaluateProducts(MachineRunRecord record, UnitProcessGoalDefinition goal,
        List<RunProductRecord> products, ProcessGoalShape? shape, bool inspectionExpected)
    {
        if (products.Count == 0)
            return new(ProcessGoalState.Unverified, "이 유닛의 제품 기록이 없습니다.");
        var exitRoutes = products.Any(product => product.ExitPositionId is not null) ? ExitRoutes(record) : NoExitRoutes;

        var kind = !inspectionExpected && !goal.UserSet ? "transfer" : goal.Kind;
        if (inspectionExpected && shape == ProcessGoalShape.NoEject && !goal.UserSet && kind is "common" or "transfer")
        {
            // 새로 지은 문구: 시안에 문구가 없어 공통 배출 문구 형식에서 배출 조건만 뺐다. 제품은 그 자리에 남으므로 배출 여부는 보지 않는다.
            var unjudged = products.Count(product => product.Verdict is not ("OK" or "NG"));
            return unjudged == 0
                ? new(ProcessGoalState.Pass, $"{products.Count}개 모두 검사 · 양불 분리 검증 대상 아님")
                : new(ProcessGoalState.Fail, $"검사 조건 미충족 — 판정 없음 {unjudged}개 (전체 {products.Count}개)") { MissingVerdictCount = unjudged };
        }
        var autoSort = shape is { } s0
            ? s0 == ProcessGoalShape.OkNgRoutes
            : products.Any(product => product.State == Exited && ExitKind(product, exitRoutes) is "OK" or "NG");
        if (kind == "common" && !goal.UserSet && autoSort)
            kind = "sort";

        var n = products.Count;
        var exited = products.Count(product => product.State == Exited);
        if (kind == "common")
        {
            var notExited = n - exited;
            var noVerdict = products.Count(product => product.Verdict is not ("OK" or "NG"));
            var notCommon = products.Count(product => ExitKind(product, exitRoutes) != "COMMON");
            return notExited == 0 && noVerdict == 0 && notCommon == 0
                ? new(ProcessGoalState.Pass, $"{n}개 검사 후 공통 배출 · 양불 분리 검증 대상 아님")
                : new(ProcessGoalState.Fail, $"공통 배출 조건 미충족 — 배출 안 됨 {notExited}개 · 판정 없음 {noVerdict}개 · 공통 배출구로 나가지 않음 {notCommon}개 (전체 {n}개)") { MissingVerdictCount = noVerdict };
        }
        if (kind == "sort")
        {
            // OK 제품이 공통 배출구로 나가면 일치로 센다. 기록에 NG 경로 유무가 없어 COMMON으로 나간 NG는 불일치로 센다.
            var mismatch = products.Count(product => product.Verdict is not ("OK" or "NG")
                || (ExitKind(product, exitRoutes) is var route && route != product.Verdict && !(route == "COMMON" && product.Verdict == "OK")));
            var text = $"검사/배출 경로 불일치 {mismatch}개 · 배출 {exited}/{n}";
            if (!goal.UserSet && goal.Kind == "common") text = "자동 목표 — OK/NG로 나뉘는 라인이라 '검사 결과와 OK/NG 배출 경로 일치'로 확인: " + text;
            return new(exited == n && mismatch == 0 ? ProcessGoalState.Pass : ProcessGoalState.Fail, text)
            {
                MissingVerdictCount = products.Count(product => product.Verdict is not ("OK" or "NG")),
            };
        }
        return new(exited == n ? ProcessGoalState.Pass : ProcessGoalState.Fail, $"배출 {exited}/{n}개 · 검사 판정은 목표에 포함하지 않음");
    }

    /// <summary>Automatic goal name by eject shape (spec5 R5D0).</summary>
    public static string AutomaticLabel(ProcessGoalShape shape) => shape switch
    {
        ProcessGoalShape.NoEject => "모든 제품 검사 (배출 위치 없음)",
        ProcessGoalShape.OkNgRoutes => "검사 결과와 OK/NG 배출 경로 일치",
        _ => "검사 후 한 배출 위치로 모두 나감",
    };

    /// <summary>
    /// Shape from the unit's eject steps. exitRoutes maps this unit's exit position ids to MaterialRoute (OK, NG, COMMON, auto or null).
    /// A step has OK/NG routes when its Parameter is OK/NG, its target exit position has an OK/NG route, or it targets the unit and any of the unit's exits does.
    /// </summary>
    public static ProcessGoalShape Shape(IEnumerable<SequenceStepDefinition> unitSteps, IReadOnlyDictionary<string, string?> exitRoutes)
    {
        var ejects = unitSteps.Where(step => step.Action is SequenceStepAction.EjectUnitWorkpiece or SequenceStepAction.EjectWorkpiece).ToList();
        if (ejects.Count == 0) return ProcessGoalShape.NoEject;
        var anyOkNg = exitRoutes.Values.Any(route => route is "OK" or "NG");
        var okNg = ejects.Any(step => step.Parameter is "OK" or "NG"
            || (exitRoutes.TryGetValue(step.TargetId, out var route) ? route is "OK" or "NG" : anyOkNg));
        return okNg ? ProcessGoalShape.OkNgRoutes : ProcessGoalShape.SingleEject;
    }

    /// <param name="translate">이 줄에 들어가는 한국어 낱말("미달" · "확인 필요" · "목표" · 자동 목표 안내)과 고정 결과 문장을 현재 언어로 바꾸는 함수. 코어는 언어 모듈을 모르므로 화면 쪽이 넘기며, 비우면 한국어 그대로다. 유닛 이름과 목표 문구는 이미 만든 글이라 바꾸지 않으며, 숫자가 들어간 결과 문장은 사전에 없으면 한국어로 남는다.</param>
    public static string WhyLine(IEnumerable<(string UnitName, string GoalLabel, bool UserSet, ProcessGoalResult Result)> items, Func<string, string>? translate = null)
    {
        var list = items.ToList();
        translate ??= static text => text;
        var parts = list.Where(item => item.Result.State != ProcessGoalState.Pass)
            .Select(item => $"{translate(item.Result.State == ProcessGoalState.Fail ? "미달" : "확인 필요")} {item.UnitName}({translate("목표")}: {item.GoalLabel}): {translate(item.Result.Text)}");
        var line = " — " + string.Join(" / ", parts);
        return list.Any(item => !item.UserSet) ? line + " (" + translate("목표는 레시피를 만들 때 자동으로 정해집니다") + ")" : line;
    }

    private static string F1(double value) => value.ToString("F1", CultureInfo.InvariantCulture);

    private static readonly IReadOnlyDictionary<string, string?> NoExitRoutes = new Dictionary<string, string?>();

    // 결과 화면 막대 글처럼 같은 기록을 자주 다시 판정하므로, 실행 당시 레시피는 기록 인스턴스마다 한 번만 읽는다.
    private static readonly ConditionalWeakTable<MachineRunRecord, IReadOnlyDictionary<string, string?>> ExitRouteCache = new();

    // 그 유닛을 거친 제품: 마지막 유닛이 그 유닛인 제품과, 그 유닛 시퀀스가 촬영한 제품. 제품 기록의 유닛 칸은 마지막 유닛뿐이라
    // 앞 유닛이 넘긴 제품은 촬영 기록(SequenceLocation)으로 찾는다. 촬영 없이 넘기기만 하는 유닛은 넘긴 제품을 찾지 못한다.
    private static List<RunProductRecord> UnitProducts(MachineRunRecord record, string unitId)
    {
        var inspected = record.Captures.Where(capture => capture.SequenceLocation?.UnitId == unitId && capture.ProductId is not null)
            .Select(capture => capture.ProductId!).ToHashSet(StringComparer.Ordinal);
        return record.Products.Where(product => product.UnitId == unitId
            || product.IdentityKind == "Instance" && inspected.Contains(product.Id)).ToList();
    }

    // 배출 위치의 종류(OK · NG · COMMON). 기록의 ExitRoute에는 배출 위치 이름("OK 배출")이 들어가므로, 배출 위치 id가 있으면 실행 당시 레시피의
    // 그 배출 위치 경로로 판정한다. 경로 "auto"는 화면에서 공통 배출과 같은 선택지라 COMMON으로 읽는다.
    // id가 없거나(배출 위치 없이 배출) 레시피에서 찾지 못하면 예전처럼 ExitRoute 문자열을 그대로 쓴다.
    private static string? ExitKind(RunProductRecord product, IReadOnlyDictionary<string, string?> exitRoutes) =>
        product.ExitPositionId is { } id && exitRoutes.TryGetValue(id, out var route) && route is not null
            ? route == "auto" ? "COMMON" : route
            : product.ExitRoute;

    private static IReadOnlyDictionary<string, string?> ExitRoutes(MachineRunRecord record) => ExitRouteCache.GetValue(record, static run =>
    {
        if (string.IsNullOrWhiteSpace(run.AppliedRecipeJson)) return NoExitRoutes;
        MachineProjectDocument recipe;
        try { recipe = new ProjectDocumentStore().Load(run.AppliedRecipeJson); }
        catch (Exception exception) when (exception is JsonException or ProjectDocumentLoadException or NotSupportedException) { return NoExitRoutes; }
        var routes = new Dictionary<string, string?>(StringComparer.Ordinal);
        // 같은 id가 여러 배치에 있으면 앞 배치 값을 쓴다.
        foreach (var part in recipe.Layouts.SelectMany(layout => layout.Components ?? []).Where(part => part.Kind == LayoutComponentKind.ExitPosition))
            routes.TryAdd(part.Id, part.MaterialRoute);
        return routes;
    });
}
