using System.Globalization;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.MachineStudio.ViewModel;

public partial class RunHistoryViewModel
{
    internal HashSet<string>? _traceProductIds;
    internal string? _traceProductId;
    internal RelayCommand? _clearProductTraceCommand;
    private RelayCommand? _openSelectedProductTraceCommand;
    private RelayCommand? _openProductExitCommand;
    private RelayCommand? _openOutcomeProductTraceCommand;
    internal Action? ProductTraceFocusRequested { get; set; }
    internal Func<string, string, bool>? OpenProductExitStep { get; set; }

    public RunOutcomePresentation? OutcomeSummary { get; private set; }
    public bool IsProductTraceFiltered => _traceProductIds is not null;
    public IReadOnlyList<RunProductDisplay> TraceProducts =>
        _traceProductIds is null ? [] : _productRows.Where(row => _traceProductIds.Contains(row.Record.Id)).ToArray();
    public bool HasMultipleTraceProducts => TraceProducts.Count > 1;

    public RunProductDisplay? SelectedTraceProduct
    {
        get => _productRows.FirstOrDefault(row => row.Record.Id == (_traceProductId ?? SelectedCapture?.ProductId));
        set
        {
            if (value is null || _traceProductIds?.Contains(value.Record.Id) != true || value.Record.Id == _traceProductId) return;
            SelectTraceProduct(value);
        }
    }

    public IReadOnlyList<RunCaptureDisplay> VisibleCaptureThumbnails => !IsProductTraceFiltered ? CaptureThumbnails
        : CaptureThumbnails.Where(capture => capture.Record.ProductId == _traceProductId).ToArray();

    public bool HasSelectedTraceProduct => SelectedTraceProduct is not null;

    public string TraceLocationText
    {
        get
        {
            if (SelectedTraceProduct?.Record is not { } product || OutcomeSummary is null) return string.Empty;
            var final = OutcomeSummary.ProductDisposition(product.Id, _appliedRecipe);
            if (product.DestinationRow is { } destinationRow && product.DestinationColumn is { } destinationColumn)
                final = Format("RunOutcome.LocationCell", final, destinationRow, destinationColumn);
            return product.SourceRow is { } row && product.SourceColumn is { } column
                ? Format("RunOutcome.TraceCells", row, column, final) : final;
        }
    }

    public string? CaptureReadingText => SelectedCapture?.TextReading is { } reading
        ? Format("Camera.Pixel.Result." + reading.Outcome, reading.ExpectedText, reading.ReadText ?? T("Camera.Pixel.NotRead"))
        : null;

    public RelayCommand ClearProductTraceCommand => _clearProductTraceCommand ??= new(_ => ClearProductTrace());

    public RelayCommand OpenSelectedProductTraceCommand => _openSelectedProductTraceCommand ??= new(_ =>
    {
        if (SelectedProductRow is { } row) OpenProductTraceAndFocus([row.Record.Id]);
    });

    public bool HasProductExitStep => RecordedExit() is not null;
    public RelayCommand OpenProductExitCommand => _openProductExitCommand ??= new(_ =>
    {
        if (IsBusy || !_canApply() || RecordedExit() is not { } exit || Selected?.AppliedRecipe is not { } applied) return;
        // 같은 ID를 다시 쓴 다른 레시피나 변경된 스텝에는 이전 실행을 연결하지 않는다.
        var store = new ProjectDocumentStore();
        if (store.SerializeForEvidence(applied) != store.SerializeForEvidence(_project())
            || OpenProductExitStep?.Invoke(exit.SequenceId, exit.StepId) != true)
            StatusText = T("Revision.TargetUnavailable");
    }, _ => !_disposed && !IsBusy && _canApply() && HasProductExitStep);

    private RunStepRecord? RecordedExit()
    {
        if (_disposed || OpenProductExitStep is null || Selected is not { } entry || !ReferenceEquals(entry, SessionRun)
            || entry.AppliedRecipe is not { } recipe || recipe.Id != entry.Record.RecipeId || recipe.Id != _project().Id
            || SelectedProductRow?.Record is not { State: "Exited", UnitId: { Length: > 0 } unit,
                ExitPositionId: { Length: > 0 } position, ExitedSimulationSeconds: double time } product
            || entry.Record.Steps is not { Count: > 0 } steps
            || !double.IsFinite(time) || entry.Record.Products.Count(item => item.Id == product.Id) != 1) return null;

        RunStepRecord? match = null;
        foreach (var row in steps)
        {
            if (row.EndSeconds != time || recipe.Sequences.Where(s => s.Id == row.SequenceId).Take(2).ToArray() is not [var sequence]
                || sequence.UnitId != unit || sequence.Steps.Where(item => item.Id == row.StepId).Take(2).ToArray()
                    is not [{ Action: SequenceStepAction.EjectUnitWorkpiece } step] || step.TargetId != position) continue;
            if (match is not null) return null;
            match = row;
        }
        return match;
    }

    public RelayCommand OpenOutcomeProductTraceCommand => _openOutcomeProductTraceCommand ??= new(item =>
    {
        if (item is RunOutcomeProductLink link) OpenProductTraceAndFocus(link.ProductIds);
    });

    private void OpenProductTraceAndFocus(IReadOnlyList<string> productIds)
    {
        if (OpenProductTrace(productIds)) ProductTraceFocusRequested?.Invoke();
    }

    internal bool OpenProductTrace(IReadOnlyList<string> productIds)
    {
        var ids = productIds.ToHashSet(StringComparer.Ordinal);
        if (IsBusy || _productRows.FirstOrDefault(row => ids.Contains(row.Record.Id)) is not { } first) return false;
        var keep = SelectedTraceProduct;
        var product = ids.SetEquals(_traceProductIds ?? []) && keep is not null && ids.Contains(keep.Record.Id) ? keep : first;
        _traceProductIds = ids;
        SelectTraceProduct(product);
        SelectedEvidenceTabIndex = ImagesTabIndex;
        return true;
    }

    internal void ClearProductTrace()
    {
        if (!IsProductTraceFiltered) return;
        _traceProductIds = null;
        _traceProductId = null;
        if (SelectedCapture is null) SelectedCapture = CaptureThumbnails.FirstOrDefault()?.Record;
        NotifyProductTrace();
    }

    internal void SelectTraceProduct(RunProductDisplay product)
    {
        _traceProductId = product.Record.Id;
        SelectedProductRow = product;
        SelectedCapture = VisibleCaptureThumbnails.FirstOrDefault()?.Record;
        NotifyProductTrace();
    }

    internal void NotifyProductTrace()
    {
        foreach (var name in new[] { nameof(IsProductTraceFiltered), nameof(TraceProducts), nameof(HasMultipleTraceProducts),
                     nameof(SelectedTraceProduct), nameof(HasSelectedTraceProduct), nameof(TraceLocationText),
                     nameof(VisibleCaptureThumbnails), nameof(SelectedCaptureThumbnail), nameof(CaptureImageStatusText) })
            OnPropertyChanged(name);
    }

    internal static string Format(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, T(key), args);
}
