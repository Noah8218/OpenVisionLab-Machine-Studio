using System.Globalization;

namespace OpenVisionLab.MachineStudio.ViewModel;

public sealed class LayoutArrayPlacementViewModel : ViewModelBase
{
    private readonly LayoutAuthoringHistoryViewModel _history;
    private readonly Func<bool> _canEdit;
    private readonly Func<bool> _hasPendingDraft;
    private bool _isExpanded;
    private string _copiesText = "1";
    private string _pitchText = "100";
    private Func<string>? _summary;
    private Action? _apply;

    internal LayoutArrayPlacementViewModel(LayoutAuthoringHistoryViewModel history, Func<bool> canEdit, Func<bool> hasPendingDraft)
    {
        _history = history;
        _canEdit = canEdit;
        _hasPendingDraft = hasPendingDraft;
        ReviewCommand = new RelayCommand(_ => Review(), _ => IsExpanded && _canEdit());
        ApplyCommand = new RelayCommand(_ => Apply(), _ => CanApply);
        CancelCommand = new RelayCommand(_ => IsExpanded = false);
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (!SetProperty(ref _isExpanded, value)) return;
            if (!value)
            {
                CopiesText = "1";
                PitchText = "100";
                ClearReview();
            }
            ReviewCommand.RaiseCanExecuteChanged();
        }
    }

    public string CopiesText
    {
        get => _copiesText;
        set { if (SetProperty(ref _copiesText, value)) ClearReview(); }
    }

    public string PitchText
    {
        get => _pitchText;
        set { if (SetProperty(ref _pitchText, value)) ClearReview(); }
    }

    public string Summary => _summary?.Invoke() ?? string.Empty;
    internal void RefreshLocalization() => OnPropertyChanged(nameof(Summary));
    private bool CanApply => IsExpanded && _apply is not null && _canEdit() && !_hasPendingDraft();
    public RelayCommand ReviewCommand { get; }
    public RelayCommand ApplyCommand { get; }
    public RelayCommand CancelCommand { get; }

    internal void Refresh()
    {
        if (!IsExpanded) return;
        if (!_canEdit()) IsExpanded = false;
        else ApplyCommand.RaiseCanExecuteChanged();
    }

    private void ClearReview()
    {
        _apply = null;
        _summary = null;
        OnPropertyChanged(nameof(Summary));
        ApplyCommand.RaiseCanExecuteChanged();
    }

    private void Review()
    {
        if (!IsExpanded || !_canEdit()) return;
        if (!int.TryParse(CopiesText, out var copies) || copies is < 1 or > 20
            || !(double.TryParse(PitchText, NumberStyles.Float, CultureInfo.CurrentCulture, out var pitch)
                || double.TryParse(PitchText, NumberStyles.Float, CultureInfo.InvariantCulture, out pitch))
            || !double.IsFinite(pitch) || pitch == 0)
        {
            _apply = null;
            _summary = static () => OpenVisionLanguageService.T("Layout.Array.Invalid");
        }
        else (_summary, _apply) = _history.ReviewArray(copies, pitch);
        OnPropertyChanged(nameof(Summary));
        ApplyCommand.RaiseCanExecuteChanged();
    }

    private void Apply()
    {
        if (!CanApply || _apply is not { } apply) return;
        IsExpanded = false;
        apply();
    }
}
