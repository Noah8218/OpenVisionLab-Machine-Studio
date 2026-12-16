using System.Windows;
using System.Windows.Media;
using OpenVisionLab.MachineStudio.View.Shell;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

public partial class UnitBlueprintLibraryDialog : Window
{
    private readonly UnitBlueprintLibraryViewModel _model;
    public UnitBlueprintEntry? Selected => _model.Selected;

    public UnitBlueprintLibraryDialog(IReadOnlyList<UnitBlueprintEntry> entries, double scale)
    {
        InitializeComponent();
        ScaleRoot.LayoutTransform = new ScaleTransform(scale, scale);
        _model = new UnitBlueprintLibraryViewModel(entries);
        DataContext = _model;
        _model.CloseRequested += Close;
        Closed += (_, _) => _model.CloseRequested -= Close;
    }

    /// <summary>창을 띄우고 고른 청사진을 돌려준다(닫기 · Esc면 null). modal이 false면 비모달(화면 캡처용)이다.</summary>
    public static UnitBlueprintLibraryDialog Open(Window? owner, IReadOnlyList<UnitBlueprintEntry> entries, bool modal = true)
    {
        var scale = owner is { ActualWidth: > 0, ActualHeight: > 0 } ? ShellScale.GetScale(owner.ActualWidth, owner.ActualHeight) : 1.0;
        var dialog = new UnitBlueprintLibraryDialog(entries, scale)
        {
            Owner = owner,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
        };
        if (modal) dialog.ShowDialog(); else dialog.Show();
        return dialog;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
