using System.Windows;
using System.Windows.Media;
using OpenVisionLab.MachineStudio.View.Shell;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

/// <summary>
/// 역할: [장비·공정 → 장치 확장 도감 · 읽기 전용]이 여는 "확장 도감 · 미지원 장치" 창(시안 r43Catalog). 분류별 참고 장치를 보이기만 하며 레시피를 바꾸지 않는다.
/// 목록 내용은 DeviceExtensionCatalog가 정한다.
/// </summary>
public partial class DeviceExtensionCatalogDialog : Window
{
    public DeviceExtensionCatalogDialog(double scale)
    {
        InitializeComponent();
        ScaleRoot.LayoutTransform = new ScaleTransform(scale, scale);
        WindowWorkArea.Track(this);
        CategoryList.ItemsSource = DeviceExtensionCatalog.Categories();
    }

    /// <summary>창을 띄운다. modal이 false면 비모달(화면 캡처용)이다.</summary>
    public static DeviceExtensionCatalogDialog Open(Window? owner, bool modal = true)
    {
        var scale = owner is { ActualWidth: > 0, ActualHeight: > 0 } ? ShellScale.GetScale(owner.ActualWidth, owner.ActualHeight) : 1.0;
        var dialog = new DeviceExtensionCatalogDialog(scale)
        {
            Owner = owner,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
        };
        if (modal) dialog.ShowDialog(); else dialog.Show();
        return dialog;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
