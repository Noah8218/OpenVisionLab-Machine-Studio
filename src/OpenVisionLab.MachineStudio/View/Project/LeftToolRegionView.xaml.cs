using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.MachineStudio.View.Startup;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Project;

public partial class LeftToolRegionView : UserControl
{
    private readonly StartupDeferredView _content;

    public LeftToolRegionView() => _content = new StartupDeferredView(this, CreateContent);

    internal ModuleSlot GetStepListHost()
    {
        _content.Ensure();
        return SequenceStepListHost;
    }

    private void CreateContent()
    {
        InitializeComponent();
        // 공개판에는 [스텝] 탭이 없다(시퀀스 편집 모듈). [장치] 탭이 띠 전체를 차지해 빈 칸이 남지 않게 한다.
        if (!ModuleGate.IsLoaded("sequenceediting")) System.Windows.Controls.Grid.SetColumnSpan(OutlineDeviceTab, 2);
        InspectionCameraList.Loaded += (_, _) =>
        {
            InspectionCameraList.ItemContainerGenerator.StatusChanged += OnCameraContainersChanged;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(SynchronizeCameraRow));
        };
        InspectionCameraList.Unloaded += (_, _) => InspectionCameraList.ItemContainerGenerator.StatusChanged -= OnCameraContainersChanged;
        InspectionCameraList.IsVisibleChanged += (_, _) => SynchronizeCameraRow();
    }

    // [+ 추가]가 열린 팝업을 닫은 직후에는(바깥 클릭으로 닫힌 같은 클릭) 다시 열지 않는다. StaysOpen=false 팝업은 단추를 눌러도 먼저 닫히기 때문이다.
    private long _quickAddClosedAt = long.MinValue / 2;

    // 시안 v26 R10: 1단계 [스텝] 모드의 목록 [+ 추가] = 속성 열 [스텝 추가] 탭 = 스텝 종류 전체 보기(2단계 흐름도 막대 단추와 같은 창).
    private void OnAddStepKindsClick(object sender, RoutedEventArgs e) =>
        OpenVisionLab.Machine.Extensibility.MachineModules.Current.Get<ISequenceEditingShellModule>()?.ShowStepTemplateDialog(SequenceStepListHost);

    private void OnQuickAddButtonClick(object sender, RoutedEventArgs e)
    {
        // 시안 v26 R11: 목록 [+ 추가]는 속성 열의 [장치 추가] 탭(라이브러리)을 연다. 장치 추가 입구를 그 탭 하나로 모은다.
        if (Window.GetWindow(this) is Shell.ShellWindow shell)
        {
            shell.OpenDeviceLibrary();
            return;
        }
        if (Environment.TickCount64 - _quickAddClosedAt < 250) return;
        QuickAddPopup.IsOpen = true;
    }

    private void OnQuickAddClosed(object? sender, EventArgs e) => _quickAddClosedAt = Environment.TickCount64;

    private void OnQuickAddOpened(object? sender, EventArgs e) =>
        QuickAddContent.DataContext = DataContext is MainViewModel main ? new EquipmentQuickAddViewModel(main) : null;

    // 장치를 넣거나 [상세 추가…]를 눌렀으면 팝업을 닫는다. 체크박스 클릭은 ButtonBase.Click으로 올라오지만 대상이 아니다.
    private void OnQuickAddItemClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is Button) QuickAddPopup.IsOpen = false;
    }

    private void OnCameraContainersChanged(object? sender, EventArgs args) => SynchronizeCameraRow();

    private void SynchronizeCameraRow()
    {
        var list = InspectionCameraList;
        if (!list.IsLoaded || !list.IsVisible || list.SelectedValue is not string id) return;
        var selected = list.Items.OfType<DeviceDefinition>().FirstOrDefault(camera => camera.Id == id);
        if (selected is null) return;
        list.SetCurrentValue(Selector.SelectedItemProperty, selected);
        if (list.ItemContainerGenerator.ContainerFromItem(selected) is ListBoxItem row)
            row.SetCurrentValue(ListBoxItem.IsSelectedProperty, true);
    }
}
