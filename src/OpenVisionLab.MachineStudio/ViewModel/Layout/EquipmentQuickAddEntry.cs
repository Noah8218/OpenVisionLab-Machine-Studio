namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>왼쪽 [+ 추가] 팝업 한 줄: 표시 글과 추가할 팔레트 카드. 카드가 null이면 이 앱에 없는 종류라 단추를 끈다.</summary>
public sealed record EquipmentQuickAddEntry(string Label, DeviceCardItem? Card)
{
    public bool IsAvailable => Card is not null;
}

/// <summary>팝업을 열 때마다 현재 언어와 장치 목록을 읽고 자동 연결은 장치 팔레트와 같은 세션 값을 쓴다.</summary>
internal sealed class EquipmentQuickAddViewModel(MainViewModel main) : ViewModelBase
{
    public IReadOnlyList<EquipmentQuickAddEntry> Entries { get; } = main.CreateEquipmentQuickAddEntries();
    public System.Windows.Input.ICommand AddCommand => main.AddEquipmentPaletteCardCommand;
    public System.Windows.Input.ICommand OpenLibraryCommand => main.OpenEquipmentComponentLibraryDialogCommand;

    public MachineLayoutViewModel Layout => main.Layout;
}
