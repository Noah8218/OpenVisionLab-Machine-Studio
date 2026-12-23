using System.Windows.Input;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal sealed record ExampleTemplateRow(string Caption, string AutomationId, bool IsStandard2D = false, string? BundledFileName = null);

internal sealed class ExampleTemplateOpenDialogViewModel : ViewModelBase
{
    private readonly IReadOnlyList<ExampleTemplateRow> _examples;
    private string _query = string.Empty;
    private IReadOnlyList<ExampleTemplateRow> _rows;
    internal ExampleTemplateOpenDialogViewModel()
    {
        var rows = new List<ExampleTemplateRow>
        {
            new(OpenVisionLanguageService.T("Shell.Menu.Template2D"), "ExampleTemplateOpenDialog.Standard2D", IsStandard2D: true)
        };
        // 줄 순서와 파일은 예제 폴더의 목록 파일이 정한다. 코어는 예제 팩의 파일 이름을 모른다.
        var examples = RecipeExampleList.Load();
        for (var index = 0; index < examples.Count; index++)
        {
            var example = examples[index];
            rows.Add(new(example.DisplayCaption, $"ExampleTemplateOpenDialog.Item{index + 1:00}",
                BundledFileName: example.FileName));
        }
        _examples = _rows = rows;
        SelectExampleCommand = new RelayCommand(SelectExample, parameter => parameter is ExampleTemplateRow row && Rows.Contains(row), useCommandManagerRequery: false);
        OpenMatchCommand = new RelayCommand(_ => SelectExample(Rows.Single()), _ => CanOpenMatch, useCommandManagerRequery: false);
    }

    internal event Action? CloseRequested;

    public IReadOnlyList<ExampleTemplateRow> Rows => _rows;
    public bool IsEmpty => Rows.Count == 0;
    public bool CanOpenMatch => Rows.Count == 1 && !string.IsNullOrWhiteSpace(Query);
    public RelayCommand OpenMatchCommand { get; }

    public string Query
    {
        get => _query;
        set
        {
            if (!SetProperty(ref _query, value ?? string.Empty)) return;
            var terms = Query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            _rows = terms.Length == 0 ? _examples : _examples.Where(row =>
                terms.All(term => row.Caption.Contains(term, StringComparison.CurrentCultureIgnoreCase))).ToArray();
            OnPropertyChanged(nameof(Rows));
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(CanOpenMatch));
            OpenMatchCommand.RaiseCanExecuteChanged();
        }
    }

    internal ExampleTemplateRow? SelectedExample { get; private set; }

    public ICommand SelectExampleCommand { get; }

    private void SelectExample(object? parameter)
    {
        if (parameter is not ExampleTemplateRow example || !Rows.Contains(example)) return;

        SelectedExample = example;
        CloseRequested?.Invoke();
    }
}
