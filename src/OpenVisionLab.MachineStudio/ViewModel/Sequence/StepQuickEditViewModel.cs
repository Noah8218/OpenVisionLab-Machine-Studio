using System.ComponentModel;
using System.Globalization;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Sequences;
using OpenVisionLab.Machine.Simulation.Readiness;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>Edits the dock's target step value without changing the editor's selected step or its draft.</summary>
public sealed class StepQuickEditViewModel : ViewModelBase
{
    private readonly SequenceEditorViewModel _editor;
    private bool _isOpen;
    private bool _applying;
    private SequenceStepEditorItem? _target;
    private SequenceStepEditorItem? _selectionAtOpen;
    private SequenceStepEditorItem? _draft;
    private string _originalDefinition = string.Empty;
    private string _draftError = string.Empty;
    private string _value = string.Empty;
    private RunStepValueHint? _hint;
    private CancellationTokenSource? _hintCancellation;

    public StepQuickEditViewModel(SequenceEditorViewModel editor)
    {
        _editor = editor;
        ApplyCommand = new RelayCommand(_ => Apply(), _ => IsOpen && IsCurrentTarget() && (!HasChange || !HasError));
        CancelCommand = new RelayCommand(_ => IsOpen = false);
        FillHintCommand = new RelayCommand(_ =>
        {
            if (CanFillHint && _hint is { } hint) Value = SequenceEditorViewModel.FormatHintNumber(hint.Suggested);
        }, _ => CanFillHint);
        _editor.PropertyChanged += OnEditorPropertyChanged;
    }

    public RelayCommand ApplyCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand FillHintCommand { get; }

    public bool IsOpen
    {
        get => _isOpen;
        set
        {
            if (_isOpen == value) return;
            _isOpen = value;
            if (!value) ClearDraft();
            OnPropertyChanged();
            RaiseDraftProperties();
        }
    }

    public string Title => OpenVisionLanguageService.T("R5G9b.Title");
    public string ApplyText => OpenVisionLanguageService.T("R5G9b.Apply");
    public string CancelText => OpenVisionLanguageService.T("R5G9b.Cancel");
    public string GuideText => OpenVisionLanguageService.T("R5G9b.Guide");
    public string KeysText => OpenVisionLanguageService.T("R5G9b.Keys");
    public string FieldLabel => _target switch
    {
        { Action: SequenceStepAction.Delay } => OpenVisionLanguageService.T("Sequence.Action.Delay"),
        { } step when SequenceStepEditorItem.RequiresPositiveTimeout(step.Action) => OpenVisionLanguageService.T("Sequence.StepTimeout"),
        { } step => step.DisplayName,
        _ => string.Empty
    };
    public string UnitText => _target switch
    {
        { Action: SequenceStepAction.MoveAxis } step => step.AxisDefinitions.FirstOrDefault(axis => axis.Id == step.TargetId)?.Unit ?? string.Empty,
        not null => "s",
        _ => string.Empty
    };

    internal static bool SupportsAction(SequenceStepAction action) =>
        action is SequenceStepAction.MoveAxis or SequenceStepAction.Delay || SequenceStepEditorItem.RequiresPositiveTimeout(action);

    private static string ReadValue(SequenceStepEditorItem step) => SequenceStepEditorItem.RequiresPositiveTimeout(step.Action)
        ? SequenceEditorViewModel.FormatStepTimeout(step.TimeoutMs) : step.Parameter;

    public string Value
    {
        get => _value;
        set
        {
            if (_draft is not { } draft || _target is not { } target || _value == value) return;
            _value = value;
            if (draft.Action == SequenceStepAction.MoveAxis)
                draft.Parameter = value;
            else if (value == ReadValue(target))
            {
                // Restore the legacy value without exercising the new authoring limits.
                _draft = target.CreateDraft();
                _draftError = string.Empty;
                RaiseDraftProperties();
                return;
            }
            else if (!SequenceEditorViewModel.TryParseStepTimeout(value, out int milliseconds))
            {
                _draftError = OpenVisionLanguageService.T("R24.Inspector.InvalidTimeout");
                RaiseDraftProperties();
                return;
            }
            else if (draft.Action == SequenceStepAction.Delay)
                draft.Parameter = SequenceEditorViewModel.FormatStepTimeout(milliseconds);
            else
                draft.TimeoutMs = milliseconds;

            _draftError = draft.HasInputError || HasChange ? _editor.QuickEditDraftError(draft) : string.Empty;
            RaiseDraftProperties();
        }
    }

    private bool HasChange => _target is { } step && ReadValue(step) != Value;
    public bool HasRange => _hint is not null;
    public bool IsOutOfRange => _hint is { } hint && double.TryParse(Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
        && double.IsFinite(value) && (value < hint.Min || value > hint.Max);
    public bool CanFillHint => IsOpen && IsCurrentTarget() && IsOutOfRange;
    public string HintButtonText => _hint is { } hint ? SequenceEditorViewModel.FormatStepValueHintButton(hint) : string.Empty;

    public string RangeText
    {
        get
        {
            if (_hint is not { } hint || _editor.SelectedSequence is not { } sequence) return string.Empty;
            string text = SequenceEditorViewModel.FormatStepValueRange(hint);
            if (_editor.StepValueHintCaptureName(sequence, hint) is { Length: > 0 } camera)
                text += " (" + string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5G9b.NextCapture"), camera) + ")";
            return IsOutOfRange ? text + " · " + OpenVisionLanguageService.T("R5B0.OutOfRange") : text;
        }
    }

    private string RangeError
    {
        get
        {
            if (!HasChange || _target is not { Action: SequenceStepAction.MoveAxis } step ||
                step.AxisDefinitions.FirstOrDefault(axis => axis.Id == step.TargetId) is not { SoftLimitMin: { } min, SoftLimitMax: { } max } axis)
                return string.Empty;
            if (double.TryParse(Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value) && value >= min && value <= max)
                return string.Empty;
            return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("R5G9b.RangeError"), OpenVisionLanguageService.T("R24.AxisTargetPosition"),
                min.ToString("0.###", CultureInfo.InvariantCulture), max.ToString("0.###", CultureInfo.InvariantCulture), axis.Unit);
        }
    }

    public string ErrorText => RangeError is { Length: > 0 } error ? error : _draftError;
    public bool HasError => ErrorText.Length > 0;

    public void Open(string stepId)
    {
        if (_editor.BlockIfEditLocked() || _editor.Steps.FirstOrDefault(step => step.Id == stepId) is not { } target
            || !_editor.CanQuickEditStep(target) || !_editor.ResolvePendingStepDraft() || !_editor.CanQuickEditStep(target)) return;
        IsOpen = false;
        _target = target;
        _selectionAtOpen = _editor.SelectedStep;
        _originalDefinition = target.DefinitionSnapshot;
        _draft = target.CreateDraft();
        _value = ReadValue(target);
        if (target.Action == SequenceStepAction.MoveAxis) _hint = _editor.CachedHintForStep(target);
        IsOpen = true;
        if (target.Action == SequenceStepAction.MoveAxis) _ = RefreshHintAsync(target);
    }

    private bool IsCurrentTarget() => _target is { } target && _editor.CanQuickEditStep(target)
        && ReferenceEquals(_editor.SelectedStep, _selectionAtOpen) && target.DefinitionSnapshot == _originalDefinition;

    private async Task RefreshHintAsync(SequenceStepEditorItem target)
    {
        if (_editor.SelectedSequence is not { } sequence) return;
        using var request = new CancellationTokenSource();
        _hintCancellation = request;
        try
        {
            var result = await _editor.ReadStepValueHintAsync(sequence, target.Id, request.Token);
            if (request.IsCancellationRequested || !ReferenceEquals(_hintCancellation, request) || !IsOpen || !IsCurrentTarget()) return;
            _hint = result;
            RaiseDraftProperties();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_hintCancellation, request)) _hintCancellation = null;
        }
    }

    private void Apply()
    {
        if (_editor.BlockIfEditLocked() || !IsOpen || !IsCurrentTarget() || _target is not { } target || _draft is not { } draft) return;
        if (!HasChange) { IsOpen = false; return; }
        if (HasError) return;
        if (target.Parameter == draft.Parameter && target.TimeoutMs == draft.TimeoutMs) { IsOpen = false; return; }
        _draftError = _editor.QuickEditDraftError(draft);
        if (HasError) { RaiseDraftProperties(); return; }

        _applying = true;
        bool applied;
        try { applied = _editor.TryApplyQuickEditDraft(target, _originalDefinition, draft); }
        finally { _applying = false; }
        if (!applied)
        {
            if (!IsCurrentTarget()) IsOpen = false;
            else RaiseDraftProperties();
            return;
        }
        IsOpen = false;
        _editor.StepValueHintApplied?.Invoke(OpenVisionLanguageService.T("R5G9b.Toast"));
    }

    private void ClearDraft()
    {
        _hintCancellation?.Cancel();
        _hintCancellation = null;
        _target = null;
        _selectionAtOpen = null;
        _draft = null;
        _value = string.Empty;
        _hint = null;
        _draftError = string.Empty;
    }

    private void OnEditorPropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (IsOpen && !_applying && !IsCurrentTarget()) IsOpen = false;
    }

    private void RaiseDraftProperties()
    {
        OnPropertyChanged(nameof(FieldLabel));
        OnPropertyChanged(nameof(UnitText));
        OnPropertyChanged(nameof(Value));
        OnPropertyChanged(nameof(HasRange));
        OnPropertyChanged(nameof(RangeText));
        OnPropertyChanged(nameof(IsOutOfRange));
        OnPropertyChanged(nameof(CanFillHint));
        OnPropertyChanged(nameof(HintButtonText));
        OnPropertyChanged(nameof(ErrorText));
        OnPropertyChanged(nameof(HasError));
        ApplyCommand.RaiseCanExecuteChanged();
        FillHintCommand.RaiseCanExecuteChanged();
    }

    internal void Dispose()
    {
        _editor.PropertyChanged -= OnEditorPropertyChanged;
        IsOpen = false;
    }
}
