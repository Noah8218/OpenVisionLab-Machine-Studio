using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Windows.Input;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed record SequenceBulkStepReviewRow(string Step, string Before, string After, string StatusKey)
{
    public string Status => OpenVisionLanguageService.T(StatusKey);
}

public sealed class SequenceBulkStepEditViewModel : ViewModelBase
{
    private sealed record ReviewedChanges(SequenceDefinition Sequence, string Original, SequenceStepDefinition[] Sources,
        SequenceStepEditorItem[] Targets, int[] Indices, int Timeout, string Delay);

    private readonly SequenceEditorViewModel _editor;
    private readonly RelayCommand _openCommand;
    private readonly RelayCommand _reviewCommand;
    private readonly RelayCommand _applyCommand;
    private ReviewedChanges? _review;
    private bool _isOpen;
    private bool _useSearchMatches;
    private bool _editDelay;
    private string _valueText = string.Empty;
    private string _statusKey = string.Empty;
    private IReadOnlyList<SequenceBulkStepReviewRow> _reviewRows = [];

    internal SequenceBulkStepEditViewModel(SequenceEditorViewModel editor)
    {
        _editor = editor;
        _openCommand = new RelayCommand(_ => Open(), _ => _editor.CanEditBulkSteps && !IsOpen);
        _reviewCommand = new RelayCommand(_ => Review(), _ => IsOpen && _editor.CanEditBulkSteps);
        _applyCommand = new RelayCommand(_ => Apply(), _ => IsOpen && _editor.CanEditBulkSteps && _review is { Indices.Length: > 0 });
        CancelCommand = new RelayCommand(_ => Close());
        _editor.PropertyChanged += OnEditorPropertyChanged;
    }

    public bool IsOpen { get => _isOpen; private set => SetProperty(ref _isOpen, value); }

    public bool UseSearchMatches
    {
        get => _useSearchMatches;
        set
        {
            if (!SetProperty(ref _useSearchMatches, value)) return;
            OnPropertyChanged(nameof(ScopeIndex));
            ResetInputStatus();
        }
    }

    public int ScopeIndex { get => UseSearchMatches ? 1 : 0; set { if (value is 0 or 1) UseSearchMatches = value == 1; } }

    public bool EditDelay
    {
        get => _editDelay;
        set
        {
            if (!SetProperty(ref _editDelay, value)) return;
            OnPropertyChanged(nameof(FieldIndex));
            ResetInputStatus();
        }
    }

    public int FieldIndex { get => EditDelay ? 1 : 0; set { if (value is 0 or 1) EditDelay = value == 1; } }

    public string ValueText
    {
        get => _valueText;
        set { if (SetProperty(ref _valueText, value ?? string.Empty)) ResetInputStatus(); }
    }

    public string Unit => "s";
    public string Status => _review is { } review
        ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Seq.Bulk.ReviewCount"), review.Indices.Length,
            review.Targets.Length - review.Indices.Length)
        : _statusKey.Length == 0 ? string.Empty : OpenVisionLanguageService.T(_statusKey);
    public IReadOnlyList<SequenceBulkStepReviewRow> ReviewRows { get => _reviewRows; private set => SetProperty(ref _reviewRows, value); }
    public ICommand OpenCommand => _openCommand;
    public ICommand ReviewCommand => _reviewCommand;
    public ICommand ApplyCommand => _applyCommand;
    public ICommand CancelCommand { get; }

    internal void InvalidateReview()
    {
        if (ReviewRows.Count != 0) InvalidateFromSource();
    }

    internal void RefreshLocalization()
    {
        if (_review is { } review)
        {
            if (!IsCurrentReview(review))
            {
                InvalidateFromSource();
                return;
            }
            ReviewRows = ReviewRows.Select((row, index) => row with { Step = RowLabel(review.Targets[index]) }).ToArray();
        }
        OnPropertyChanged(nameof(Status));
    }

    private void ResetInputStatus()
    {
        if (ReviewRows.Count != 0) InvalidateFromSource();
        else SetStatus(string.Empty);
    }

    internal void RefreshAvailability()
    {
        if (!_editor.CanEditBulkSteps) InvalidateReview();
        _openCommand.RaiseCanExecuteChanged();
        _reviewCommand.RaiseCanExecuteChanged();
        _applyCommand.RaiseCanExecuteChanged();
    }

    internal void Dispose()
    {
        _editor.PropertyChanged -= OnEditorPropertyChanged;
        Close();
    }

    private void OnEditorPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(SequenceEditorViewModel.SelectedSequence) or nameof(SequenceEditorViewModel.SelectedStep)
            or nameof(SequenceEditorViewModel.StepSearchText) or nameof(SequenceEditorViewModel.ProcessViewIndex)
            or nameof(SequenceEditorViewModel.IsProcessAllUnits) or nameof(SequenceEditorViewModel.IsEditable)
            or nameof(SequenceEditorViewModel.IsStepTestBusy))
        {
            if (args.PropertyName != nameof(SequenceEditorViewModel.SelectedSequence)
                || !ReferenceEquals(_editor.SelectedSequence, _review?.Sequence)) InvalidateReview();
            RefreshAvailability();
        }
        else if (args.PropertyName == nameof(SequenceEditorViewModel.HasPendingStepDraft) && _review is not null && _editor.HasPendingStepDraft)
            InvalidateReview();
    }

    private void Open()
    {
        if (!_openCommand.CanExecute(null)) return;
        UseSearchMatches = !_editor.HasMultiSelection && !string.IsNullOrWhiteSpace(_editor.StepSearchText);
        EditDelay = false;
        ValueText = string.Empty;
        ClearReview();
        IsOpen = true;
        RefreshAvailability();
    }

    private void Close()
    {
        IsOpen = false;
        ClearReview();
        RefreshAvailability();
    }

    private void ClearReview(string statusKey = "")
    {
        _review = null;
        ReviewRows = [];
        SetStatus(statusKey);
        _applyCommand.RaiseCanExecuteChanged();
    }

    private void SetStatus(string key)
    {
        _statusKey = key;
        OnPropertyChanged(nameof(Status));
    }

    private void Review()
    {
        if (!_reviewCommand.CanExecute(null) || _editor.SelectedSequence is not { } sequence) return;
        ClearReview();
        if (_editor.HasPendingStepDraft)
        {
            SetStatus("Seq.Bulk.PendingDraft");
            return;
        }
        if (UseSearchMatches && string.IsNullOrWhiteSpace(_editor.StepSearchText))
        {
            SetStatus("Seq.Bulk.EnterSearch");
            return;
        }
        var targets = _editor.BulkStepTargets(UseSearchMatches);
        if (targets.Length == 0)
        {
            SetStatus(UseSearchMatches ? "Sequence.SearchNoMatches" : "Seq.SelectStepFirst");
            return;
        }

        string number = ValueText.Trim();
        if (CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator == ",") number = number.Replace(',', '.');
        int timeout = 0;
        if (EditDelay ? !SequenceStepEditorItem.IsAuthoringDelayValid(number)
            : !SequenceEditorViewModel.TryParseStepTimeout(number, out timeout)
                || !SequenceStepEditorItem.IsAuthoringTimeoutValid(SequenceStepAction.Wait, timeout))
        {
            SetStatus(EditDelay ? "Sequence.InputError.Delay" : "Sequence.InputError.Timeout");
            return;
        }

        string original = JsonSerializer.Serialize(sequence);
        var candidate = JsonSerializer.Deserialize<SequenceDefinition>(original)!;
        var changedRows = new List<int>();
        var rows = new SequenceBulkStepReviewRow[targets.Length];
        double delaySeconds = EditDelay ? double.Parse(number, NumberStyles.Float, CultureInfo.InvariantCulture) : 0;
        string after = WithUnit(EditDelay ? number : SequenceEditorViewModel.FormatStepTimeout(timeout));
        for (int row = 0; row < targets.Length; row++)
        {
            var step = targets[row];
            int index = step.Order - 1;
            if (index < 0 || index >= candidate.Steps.Count || candidate.Steps[index].Id != step.Id
                || JsonSerializer.Serialize(sequence.Steps[index]) != step.DefinitionSnapshot)
            {
                InvalidateFromSource();
                return;
            }
            string label = RowLabel(step);
            bool supported = EditDelay ? step.Action == SequenceStepAction.Delay : SequenceStepEditorItem.RequiresPositiveTimeout(step.Action);
            if (!supported)
            {
                rows[row] = new(label, "—", "—", "Seq.Bulk.Unsupported");
                continue;
            }
            string before = WithUnit(step.TableNumber);
            bool unchanged = EditDelay
                ? double.TryParse(step.Parameter, NumberStyles.Float, CultureInfo.InvariantCulture, out double previous)
                    && previous == delaySeconds
                : step.TimeoutMs == timeout;
            if (unchanged)
            {
                rows[row] = new(label, before, before, "Seq.Bulk.Unchanged");
                continue;
            }

            SetValue(candidate.Steps[index], EditDelay, timeout, number);
            rows[row] = new(label, before, after, "Seq.Bulk.WillChange");
            changedRows.Add(row);
        }

        var accepted = new List<int>();
        if (changedRows.Count != 0)
        {
            var invalidIds = _editor.CompileStepChanges(candidate).Select(error => error.StepId).ToHashSet();
            foreach (int row in changedRows)
            {
                int index = targets[row].Order - 1;
                if (invalidIds.Contains(candidate.Steps[index].Id))
                    rows[row] = rows[row] with { After = rows[row].Before, StatusKey = "Seq.Bulk.StepInvalid" };
                else accepted.Add(index);
            }
        }

        _review = new(sequence, original, sequence.Steps.ToArray(), targets, accepted.ToArray(), timeout, number);
        ReviewRows = rows;
        OnPropertyChanged(nameof(Status));
        _applyCommand.RaiseCanExecuteChanged();
    }

    private void Apply()
    {
        if (!IsOpen || _review is not { Indices.Length: > 0 } review) return;
        bool editDelay = EditDelay;
        bool applied = false;
        if (_editor.CanEditBulkSteps && !_editor.HasPendingStepDraft)
        {
            _editor.RunCommitted(() =>
            {
                if (!IsCurrentReview(review)) return;

                _review = null;
                foreach (int index in review.Indices) SetValue(review.Sequence.Steps[index], editDelay, review.Timeout, review.Delay);
                applied = true;
                _editor.RefreshAfterBulkStepChange();
            });
        }
        if (!applied)
        {
            InvalidateFromSource();
            return;
        }
        Close();
        _editor.NotifyBulkStepChangeApplied(review.Indices.Length);
    }

    private bool IsCurrentReview(ReviewedChanges review) => ReferenceEquals(_review, review) && _editor.CanEditBulkSteps && !_editor.HasPendingStepDraft
        && ReferenceEquals(_editor.SelectedSequence, review.Sequence)
        && _editor.BulkStepTargets(UseSearchMatches).SequenceEqual(review.Targets)
        && review.Sequence.Steps.SequenceEqual(review.Sources)
        && JsonSerializer.Serialize(review.Sequence) == review.Original;

    private static string RowLabel(SequenceStepEditorItem step) => $"{step.Order}. {step.DisplayName}";

    private string WithUnit(string value) => $"{value} {Unit}";

    private void InvalidateFromSource() => ClearReview("Seq.Bulk.Stale");

    private static void SetValue(SequenceStepDefinition step, bool editDelay, int timeout, string delay)
    {
        if (editDelay) step.Parameter = delay;
        else step.TimeoutMs = timeout;
    }
}
