using System.Windows;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

public partial class ExampleTemplateOpenDialog : Window
{
    // 시안 창 높이 상한 783.5(CSS px) + 투명 바깥 여백 28. 작업 영역보다 크지 않게 한다.
    private const double MaxCardHeight = 783.5 + 28;
    private readonly ExampleTemplateOpenDialogViewModel _viewModel;

    public ExampleTemplateOpenDialog()
    {
        _viewModel = new ExampleTemplateOpenDialogViewModel();
        DataContext = _viewModel;
        InitializeComponent();
        Height = MaxCardHeight;
        WindowWorkArea.Track(this);
        _viewModel.CloseRequested += OnCloseRequested;
        Closed += (_, _) => _viewModel.CloseRequested -= OnCloseRequested;
    }

    public string SelectedCaption => _viewModel.SelectedExample?.Caption ?? string.Empty;

    public bool IsStandard2DSelected => _viewModel.SelectedExample?.IsStandard2D == true;

    internal string? SelectedBundledFileName => _viewModel.SelectedExample?.BundledFileName;

    /// <summary>창을 모달로 열어 단추를 눌러 닫히면 창(결과 속성을 읽는다)을, 닫기 · Esc면 null을 돌려준다.</summary>
    public static ExampleTemplateOpenDialog? ShowDialog(Window? owner)
    {
        var dialog = new ExampleTemplateOpenDialog();
        if (owner is not null) dialog.Owner = owner;
        // ShellScale scales manual window dimensions and their content together.
        return dialog.ShowDialog() == true ? dialog : null;
    }

    private void OnCloseRequested() => DialogResult = true;
}
