using System.ComponentModel;
using OpenVisionLab.Machine.Core.Channels;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Snapshots;
using OpenVisionLab.MachineStudio.Model;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 역할: 시뮬레이션 화면 목록 카드의 장치 한 줄(이름 · 화면 태그 · 상태 글 · 상태 색)의 표시값을 담는다.
/// 흐름: MainViewModel이 장치 구성이 바뀔 때만 줄을 만들고, 틱마다 Update로 값만 바꿔 바뀐 속성만 알린다.
/// 상태: LayoutItem 하나에 묶여 수명을 같이하며, 값은 스냅샷에서 만든 읽기 전용 투영이라 장비 상태를 소유하지 않는다.
/// 연관 클래스:
/// - EquipmentStatusPresentation: 상태 글 · 활성 · 고장 값의 원천.
/// - MainViewModel: 줄 목록을 소유하고 UI 스레드에서 Update를 호출한다. 화면 태그는 장비 목록과 같은 MachineLayoutViewModel.SceneChannelCodeResolver 값을 넘긴다.
/// </summary>
public sealed class SimulationDeviceRow : INotifyPropertyChanged
{
    private string _channelCode = string.Empty;
    private string _displayTag = string.Empty;
    private string _stateText = string.Empty;
    private bool _isActive;
    private bool _isFaulted;

    public SimulationDeviceRow(LayoutItem item) => Item = item;

    /// <summary>언어를 바꾼 뒤 줄의 모든 바인딩(채널 코드 도움말 등 읽을 때 현재 언어로 만드는 글)을 다시 읽게 한다.</summary>
    internal void RaiseAllPropertiesChanged() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));

    public event PropertyChangedEventHandler? PropertyChanged;

    public LayoutItem Item { get; }
    /// <summary>0부터 세는 채널 코드(DO-00 · SYS-00 …). 목록 줄에는 보이지 않고 진단용 도움말(ToolTip)에만 남는다.</summary>
    public string ChannelCode => _channelCode;
    public bool HasChannelCode => _channelCode.Length > 0;
    /// <summary>목록 줄 코드 칸의 도움말 "채널 코드 DO-00". 채널 코드가 없으면 null(도움말 없음).</summary>
    public string? ChannelCodeToolTip => _channelCode.Length > 0
        ? string.Format(System.Globalization.CultureInfo.CurrentCulture, OpenVisionLanguageService.T("SimView.DeviceChannelCodeTip"), _channelCode)
        : null;
    /// <summary>
    /// 목록 줄 코드 칸에 보이는 화면 태그(CV-01 · FD-01 · SEN-01 · AX-01 · CAM-01 · EX-01 …). 장비 목록 · 속성 열 · 장면 이름표와 같은 값이다
    /// (사용자 결정 2026-12-05 D4 b). 태그가 없는 종류(프레임 · 조명 · 제품 등)는 빈 글.
    /// </summary>
    public string DisplayTag => _displayTag;

    public string StateText => _stateText;
    public bool IsActive => _isActive;
    public bool IsFaulted => _isFaulted;

    /// <param name="displayTag">장비 목록과 같은 화면 태그. MainViewModel이 MachineLayoutViewModel.SceneChannelCodeResolver로 구해 넘긴다.</param>
    /// <param name="runCompleted">마지막 실행이 정상 완료되어 멈춘 뒤인지. 켜지지도 고장 나지도 않은 장치 줄을 "대기" 대신 "완료"로 적는다.</param>
    /// <param name="channelCodes">목록 전체를 <see cref="ResolveChannelCodes"/>로 한 번에 센 채널 코드. 없으면 이 줄만 <see cref="ResolveChannelCode"/>로 센다.</param>
    public void Update(SimulationSnapshot snapshot, MachineProjectDocument project, string displayTag, bool runCompleted = false,
        IReadOnlyDictionary<LayoutComponentDefinition, string>? channelCodes = null)
    {
        var status = EquipmentStatusPresentation.Create(Item, snapshot, project);
        var code = channelCodes is null ? ResolveChannelCode(Item, project)
            : Item.Component is { Kind: not (LayoutComponentKind.MachineFrame or LayoutComponentKind.Workpiece) } component
                ? channelCodes.GetValueOrDefault(component, string.Empty)
                : string.Empty;
        if (_channelCode != code)
        {
            _channelCode = code;
            Raise(nameof(ChannelCode));
            Raise(nameof(HasChannelCode));
            Raise(nameof(ChannelCodeToolTip));
        }

        if (_displayTag != displayTag)
        {
            _displayTag = displayTag;
            Raise(nameof(DisplayTag));
        }

        // 시안 목록 줄은 켜지지도 고장 나지도 않은 장치를 모두 "대기"로 적는다. 선택 장치 카드는 자세한 상태 글(정지 · 후진 완료 등)을 그대로 쓴다.
        var stateText = !status.IsActive && !status.IsFaulted ? OpenVisionLanguageService.T(runCompleted ? "Equipment.State.Completed" : "Equipment.State.Idle") : status.StateText;
        if (_stateText != stateText)
        {
            _stateText = stateText;
            Raise(nameof(StateText));
        }

        if (_isActive != status.IsActive)
        {
            _isActive = status.IsActive;
            Raise(nameof(IsActive));
        }

        if (_isFaulted != status.IsFaulted)
        {
            _isFaulted = status.IsFaulted;
            Raise(nameof(IsFaulted));
        }
    }

    // 예전 시안 시뮬레이션 장치 탭 규칙. 2026-12-05부터 목록 줄에는 DisplayTag가 보이고 이 코드는 줄 도움말에만 남는다. 번호는 장치(부품)마다 1개이고, 접두어(AX · CAM · DI · DO · SYS)별로 같은 레이아웃 정의의 구성 요소 문서 순서(저장 순서, 시안 장치 목록의 추가 순서)대로 0부터 센다. 장치 목록 줄 순서(ZIndex · Id)와는 별개다.
    // 채널이 없는 장치는 SYS-nn이다. 프레임 · 제품과 옛 형식 항목(Component 없음)은 빈 글이다. 저장 데이터의 실제 채널 번호와는 무관한 표시 코드다.
    public static string ResolveChannelCode(LayoutItem item, MachineProjectDocument project)
    {
        var target = item.Component;
        if (target is null || target.Kind is LayoutComponentKind.MachineFrame or LayoutComponentKind.Workpiece)
        {
            return string.Empty;
        }

        var layout = project.Layouts.FirstOrDefault(candidate => candidate.Components.Any(component => ReferenceEquals(component, target)));
        if (layout is null)
        {
            return string.Empty;
        }

        // Update가 틱마다 줄마다 부르므로, 문서 순서로 대상 앞까지만 한 번 훑어 같은 접두어 장치를 센다.
        var prefix = PrefixOf(target, project);
        var number = 0;
        foreach (var other in layout.Components)
        {
            if (ReferenceEquals(other, target))
            {
                break;
            }

            if (other.Kind is not (LayoutComponentKind.MachineFrame or LayoutComponentKind.Workpiece)
                && CanSharePrefix(other.Kind, prefix)
                && PrefixOf(other, project) == prefix)
            {
                number++;
            }
        }

        return Format(prefix, number);
    }

    /// <summary>
    /// <see cref="ResolveChannelCode"/>와 같은 규칙으로 모든 배치 부품의 채널 코드를 한 번에 센다. 줄마다 따로 세면 틱마다 (부품 수)²번 접두어를 다시 찾는다.
    /// 배치마다 문서 순서로 한 번 훑으며 접두어별 앞선 부품 수를 센다. 같은 부품이 여러 배치 · 여러 자리에 있으면 처음 나온 배치 · 자리의 번호를 쓴다.
    /// 프레임 · 제품은 넣지 않는다(빈 글).
    /// </summary>
    internal static Dictionary<LayoutComponentDefinition, string> ResolveChannelCodes(MachineProjectDocument project)
    {
        var codes = new Dictionary<LayoutComponentDefinition, string>(ReferenceEqualityComparer.Instance);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var layout in project.Layouts)
        {
            counts.Clear();
            foreach (var component in layout.Components)
            {
                if (component.Kind is LayoutComponentKind.MachineFrame or LayoutComponentKind.Workpiece)
                {
                    continue;
                }

                // PrefixOf가 AX · CAM · DI · DO를 돌려주는 종류는 CanSharePrefix가 허용하는 종류와 같으므로 접두어만 비교하면 된다.
                var prefix = PrefixOf(component, project);
                var number = counts.GetValueOrDefault(prefix);
                counts[prefix] = number + 1;
                codes.TryAdd(component, Format(prefix, number));
            }
        }

        return codes;
    }

    private static bool CanSharePrefix(LayoutComponentKind kind, string prefix) => prefix switch
    {
        "AX" => kind is LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage,
        "CAM" => kind == LayoutComponentKind.Camera,
        "DI" or "DO" => kind is LayoutComponentKind.DigitalSensor or LayoutComponentKind.PneumaticCylinder
            or LayoutComponentKind.Conveyor or LayoutComponentKind.DigitalIo,
        _ => true,
    };

    private static string PrefixOf(LayoutComponentDefinition component, MachineProjectDocument project)
    {
        var bindingId = component.BehaviorBindingId;
        switch (component.Kind)
        {
            case LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage:
            {
                var signals = project.Axes.FirstOrDefault(axis => axis.Id == bindingId)?.DriveSignals;
                var hasChannel = signals is not null && new[] { signals.ServoOnChannelId, signals.InPositionChannelId, signals.AlarmChannelId, signals.HomedChannelId }
                    .Any(id => !string.IsNullOrWhiteSpace(id) && project.Channels.Any(channel => channel.Id == id));
                return hasChannel ? "AX" : "SYS";
            }
            case LayoutComponentKind.Camera:
                // 트리거 · 조명 채널이 없어도 카메라는 CAM이다.
                return project.Devices.Any(device => device.Id == bindingId && device.Camera is not null) ? "CAM" : "SYS";
        }

        var device = project.Devices.FirstOrDefault(candidate => candidate.Id == bindingId);
        var id = component.Kind switch
        {
            LayoutComponentKind.DigitalSensor => device?.Sensor?.OutputChannelId,
            LayoutComponentKind.PneumaticCylinder => device?.Cylinder?.ExtendCommandChannelId,
            LayoutComponentKind.Conveyor => device?.Conveyor?.RunCommandChannelId,
            // 경광등 같은 I/O 블록: 장치의 첫 DI/DO 채널. IoBlock이 아니면 BehaviorBindingId가 직접 채널 id인 옛 형식이다.
            LayoutComponentKind.DigitalIo => device is { Kind: DeviceKind.IoBlock }
                ? device.ChannelIds.FirstOrDefault(channelId => project.Channels.Any(channel => channel.Id == channelId && channel.Kind is ChannelKind.DigitalInput or ChannelKind.DigitalOutput))
                : bindingId,
            _ => null
        };
        if (string.IsNullOrWhiteSpace(id))
        {
            return "SYS";
        }

        return project.Channels.FirstOrDefault(channel => channel.Id == id)?.Kind switch
        {
            ChannelKind.DigitalInput => "DI",
            ChannelKind.DigitalOutput => "DO",
            _ => "SYS"
        };
    }

    private static string Format(string prefix, int number) => $"{prefix}-{number:00}";

    private void Raise(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
