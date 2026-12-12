using System.Windows.Input;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal sealed record ExampleTemplateRow(string Caption, string AutomationId, bool IsStandard2D = false, string? BundledFileName = null);

internal sealed class ExampleTemplateOpenDialogViewModel
{
    internal ExampleTemplateOpenDialogViewModel()
    {
        var rows = new List<ExampleTemplateRow>
        {
            new(OpenVisionLanguageService.Tr("표준 2D 비전 검사 라인 (기본)"), "ExampleTemplateOpenDialog.Standard2D", IsStandard2D: true)
        };
        // 줄 순서와 파일은 예제 폴더의 목록 파일이 정한다. 코어는 예제 팩의 파일 이름을 모른다.
        var examples = RecipeExampleList.Load();
        for (var index = 0; index < examples.Count; index++)
        {
            var example = examples[index];
            rows.Add(new(example.DisplayCaption, $"ExampleTemplateOpenDialog.Item{index + 1:00}",
                BundledFileName: example.FileName));
        }
        Rows = rows;
        SelectExampleCommand = new RelayCommand(SelectExample, parameter => parameter is ExampleTemplateRow, useCommandManagerRequery: false);
    }

    internal event Action? CloseRequested;

    public IReadOnlyList<ExampleTemplateRow> Rows { get; }

    internal ExampleTemplateRow? SelectedExample { get; private set; }

    public ICommand SelectExampleCommand { get; }

    private void SelectExample(object? parameter)
    {
        if (parameter is not ExampleTemplateRow example) return;

        SelectedExample = example;
        CloseRequested?.Invoke();
    }
}
