using System.Globalization;
using System.Windows.Input;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal sealed class UnitBlueprintLibraryViewModel : ViewModelBase
{
    internal sealed record Row(UnitBlueprintEntry Entry, string Detail, string ReviewName);
    private readonly Row[] _all;
    private string _query = string.Empty;

    internal UnitBlueprintLibraryViewModel(IReadOnlyList<UnitBlueprintEntry> entries)
    {
        _all = entries.OrderByDescending(entry => entry.SavedAt).Select(entry => new Row(entry,
            string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("ProcessLibrary.Detail"),
                entry.SourceRecipeName, entry.DeviceCount, entry.StepCount, entry.SavedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)),
            entry.Name + " · " + OpenVisionLanguageService.T("ProcessLibrary.Review"))).ToArray();
        Rows = _all;
        ReviewCommand = new RelayCommand(value =>
        {
            if (value is not Row row || !Rows.Contains(row)) return;
            Selected = row.Entry;
            CloseRequested?.Invoke();
        });
    }

    internal event Action? CloseRequested;
    internal UnitBlueprintEntry? Selected { get; private set; }
    public ICommand ReviewCommand { get; }
    public bool HasEntries => _all.Length != 0;
    public IReadOnlyList<Row> Rows { get; private set; }
    public string EmptyMessage => Rows.Count > 0 ? string.Empty :
        OpenVisionLanguageService.T(HasEntries ? "ProcessLibrary.NoResults" : "ProcessLibrary.Empty");

    public string Query
    {
        get => _query;
        set
        {
            if (!SetProperty(ref _query, value)) return;
            var term = value.Trim();
            Rows = term.Length == 0 ? _all : _all.Where(row =>
                row.Entry.Name.Contains(term, StringComparison.CurrentCultureIgnoreCase) ||
                row.Entry.SourceRecipeName.Contains(term, StringComparison.CurrentCultureIgnoreCase)).ToArray();
            OnPropertyChanged(nameof(Rows));
            OnPropertyChanged(nameof(EmptyMessage));
        }
    }
}
