using System.Globalization;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed record RunOutcomeProductLink(string Label, IReadOnlyList<string> ProductIds)
{
    public string AccessibleName => string.Format(CultureInfo.CurrentCulture,
        OpenVisionLanguageService.T("RunOutcome.OpenProducts"), Label);
}

/// <summary>Localized summary and its product filters, shared by recent results and archived results.</summary>
public sealed class RunOutcomePresentation
{
    private readonly RunOutcomeEvidence _evidence;
    private readonly MachineRunRecord _record;
    private readonly MachineProjectDocument? _appliedRecipe;

    public RunOutcomePresentation(MachineRunRecord record, MachineProjectDocument? appliedRecipe)
    {
        _record = record;
        _appliedRecipe = appliedRecipe;
        _evidence = RunOutcomeEvidence.From(record, appliedRecipe);
    }

    public bool IsInspectionNotApplicable => _evidence.InspectionConfigured == false;
    internal bool HasArchivedOkWithoutEvidence => _evidence.HasArchivedOkWithoutEvidence;
    internal (int Ok, int Ng) InspectionVerdictCounts => (_evidence.Ok, _evidence.Ng);

    public string InspectionText => _evidence.InspectionConfigured switch
    {
        false when HasArchivedOkWithoutEvidence => T("RunOutcome.ArchivedOkWithoutEvidence"),
        false => T("RunOutcome.InspectionNotApplicable"),
        null => T("RunOutcome.InspectionUnknown"),
        _ when _evidence.InspectionTargets > 0 => Format("RunOutcome.InspectionCounts", _evidence.InspectionTargets, _evidence.Ok, _evidence.Ng),
        _ => T("RunOutcome.InspectionNoProducts"),
    };

    public bool HasUnknownVerdicts =>
        _evidence.InspectionTargets > _evidence.Ok + _evidence.Ng + _evidence.MissingVerdicts.Count;

    public bool HasAxisPositions => _record.ConditionSteps?.Any(step => step.AxisPosition is not null) == true;

    public IReadOnlyList<string> AxisPositions => (_record.ConditionSteps ?? [])
        .Where(step => step is { AxisPosition: not null, EndTime: not null }).OrderBy(step => step.EndTime)
        .Select(FormatAxisPosition).ToArray();

    public RunOutcomeProductLink? MissingVerdicts => _evidence.MissingVerdicts.Count > 0
        ? new(Format("RunOutcome.MissingVerdicts", _evidence.MissingVerdicts.Count), _evidence.MissingVerdicts) : null;

    public string DispositionText
    {
        get
        {
            if (!_evidence.LedgerObserved)
                return _evidence.Exited > 0 ? Format("RunOutcome.ExitsRecorded", _evidence.Exited) : T("RunOutcome.LocationUnknown");
            var total = _record.TargetFeedCount ?? _record.ActualFeedCount;
            var exited = total is { } target && target >= _evidence.Exited
                ? Format("RunOutcome.ExitedOfTarget", _evidence.Exited, target)
                : Format("RunOutcome.Exited", _evidence.Exited);
            return exited + " · " + (_evidence.Unlocated.Count == 0
                ? Format("RunOutcome.Remaining", _evidence.Remaining.Count)
                : Format("RunOutcome.RemainingObserved", _evidence.Remaining.Count));
        }
    }

    public IReadOnlyList<RunOutcomeProductLink> DispositionLinks
    {
        get
        {
            var links = _evidence.Exits.Select(exit => new RunOutcomeProductLink(
                Format("RunOutcome.ExitCount", ExitName(exit), exit.ProductIds.Count), exit.ProductIds)).ToList();
            if (_evidence.Remaining.Count > 0)
                links.Add(new(Format("RunOutcome.Remaining", _evidence.Remaining.Count), _evidence.Remaining));
            if (_evidence.LedgerObserved && _evidence.Unlocated.Count > 0)
                links.Add(new(Format("RunOutcome.Unlocated", _evidence.Unlocated.Count), _evidence.Unlocated));
            return links;
        }
    }

    public string ProductDisposition(string productId, MachineProjectDocument? recipe)
    {
        if (_evidence.Exits.FirstOrDefault(exit => exit.ProductIds.Contains(productId)) is { } exit)
            return Format("RunOutcome.FinalLocation", ExitName(exit));
        if (_record.FinalProductLedger is { IsObserved: true } ledger)
        {
            var locations = ledger.Locations.Where(location => location.ProductIds.Contains(productId)).Select(location => location.IsUnit
                ? recipe?.Stations.SelectMany(station => station.Units).FirstOrDefault(unit => unit.Id == location.Id)?.Name
                : recipe?.Layouts.SelectMany(layout => layout.Components).FirstOrDefault(component => component.Id == location.Id)?.Name);
            var name = string.Join(" · ", locations.OfType<string>().Where(name => name.Length > 0));
            if (name.Length > 0) return Format("RunOutcome.FinalLocation", name);
        }
        return T("RunOutcome.ProductLocationUnknown");
    }

    internal static string ExitName(RunExitEvidence exit) => exit.Name switch
    {
        null => T("RunOutcome.ExitUnknown"),
        "COMMON" => T("RunHistory.ExitCommon"),
        "OK" or "NG" => Format("RunOutcome.ExitCode", exit.Name),
        _ => exit.Name,
    };

    private string FormatAxisPosition(RunConditionStepRecord step)
    {
        var position = step.AxisPosition!;
        var axis = _appliedRecipe?.Axes.FirstOrDefault(axis => axis.Id == position.AxisId);
        var name = string.IsNullOrWhiteSpace(axis?.Name) ? T("RunOutcome.AxisNameUnknown") : axis.Name;
        var unit = axis is null ? string.Empty : string.IsNullOrWhiteSpace(axis.Unit) ? "mm" : axis.Unit;
        var seconds = step.EndTime!.Value.TotalSeconds;
        var targetText = position.Target is { } target
            ? Format("RunOutcome.AxisTargetPosition", target, unit) : T("RunOutcome.AxisTargetUnknown");
        var key = step.End switch
        {
            RunConditionStepEnd.TimedOut => "RunOutcome.AxisWaitTimedOut",
            RunConditionStepEnd.Faulted => "RunOutcome.AxisWaitFaulted",
            _ when position.Target is { } destination && Math.Abs(position.Observed - destination) <= 0.01 => "RunOutcome.AxisReached",
            _ => "RunOutcome.AxisWaitCompleted",
        };
        return Format(key, name, seconds, targetText, position.Observed, unit);
    }

    private static string Format(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, T(key), args);
    private static string T(string key) => OpenVisionLanguageService.T(key);
}
