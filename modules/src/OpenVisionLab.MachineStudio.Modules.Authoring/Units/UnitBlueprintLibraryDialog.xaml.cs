using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenVisionLab.MachineStudio.View.Shell;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

/// <summary>
/// 역할: [장비·공정 → 보관 청사진 스탬프…]가 여는 "보관 청사진 · 스탬프" 창(시안 r43BlueprintLibrary). PC 보관함의 청사진을 이름 · 장치 수 · 스텝 수로 보이고,
/// [배치/외부 참조 검토]를 누르면 이 창을 닫고 그 청사진을 원본으로 한 복제 창을 연다(Selected에 고른 항목). 목록은 읽기만 한다.
/// </summary>
public partial class UnitBlueprintLibraryDialog : Window
{
    public sealed record Row(UnitBlueprintEntry Entry, string Name, string CountText, string ReviewName);

    public UnitBlueprintEntry? Selected { get; private set; }

    public UnitBlueprintLibraryDialog(IReadOnlyList<UnitBlueprintEntry> entries, double scale)
    {
        InitializeComponent();
        ScaleRoot.LayoutTransform = new ScaleTransform(scale, scale);
        BlueprintList.ItemsSource = entries.Select(entry => new Row(entry, entry.Name,
            string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.Tr("{0}장치 · {1}스텝"), entry.DeviceCount, entry.StepCount),
            entry.Name + " · " + OpenVisionLanguageService.Tr("배치/외부 참조 검토"))).ToList();
        EmptyText.Visibility = entries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ListScroll.Visibility = entries.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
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

    private void OnReviewClick(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not UnitBlueprintEntry entry) return;
        Selected = entry;
        Close();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
