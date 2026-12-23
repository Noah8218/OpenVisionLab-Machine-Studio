using System.Globalization;
using System.Text.RegularExpressions;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Core.Sequences;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 사용자 화면에 보일 이름 · 번호를 한 곳에서 만든다(AGENTS.md "사용자 화면에 내부 식별자를 그대로 쓰지 않는다", 2026-12-03).
/// 실행 기록 GUID, 제품 경로 키("…/unit-run0001/WP001"), 장치 · 시퀀스 · 스텝 · 촬영 ID를 화면 글에 그대로 넣지 않고
/// 실행 #N, R〈실행 번호〉-WP〈순번〉 · FIX-〈유닛〉, "이름 · 화면 태그", 유닛 이름, "#번호 스텝 이름", "촬영 N"으로 바꾼다.
/// 원래 키는 도움말(<see cref="IdTip"/>) · 복사 · 내보내기에만 쓰며, 저장 형식과 기록 값은 바꾸지 않는다.
/// 이름을 찾지 못하면 키 대신 "레시피에 없는 …" 문구를 쓴다(지워진 장치 · 다른 레시피의 기록).
/// </summary>
public static class ScreenNames
{
    internal static string ExampleLabel(MachineProjectDocument project, string kind, string id, string name) =>
        OpenVisionLanguageService.DefaultLabel($"Example.{kind}.{OpenVisionLab.Machine.Recipes.RecipeCopyService.ExampleSourceId(project)}.{id}", name);

    public static IReadOnlyDictionary<string, string> LayoutPartLabels(MachineProjectDocument project)
    {
        var layout = ActiveLayout(project);
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);
        if (layout is null) return labels;
        var tags = DeviceDisplayTag.ForLayout(project, layout);
        foreach (var part in layout.Components)
        {
            var name = string.IsNullOrWhiteSpace(part.Name) || part.Name == part.Id || part.Name == part.BehaviorBindingId
                ? OpenVisionLanguageService.T("ScreenName.UnnamedDevice")
                : ExampleLabel(project, "Part", part.Id, part.Name);
            labels[part.Id] = tags.TryGetValue(part.Id, out var tag) && tag.Length > 0 ? $"{name} · {tag}" : name;
        }
        return labels;
    }

    internal static string MountLabel(MachineProjectDocument project, MachineLayoutDefinition layout, string axisId)
    {
        var stage = layout.Components.FirstOrDefault(item => item.BehaviorBindingId == axisId &&
            item.Kind is LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage);
        var name = AxisName(project, axisId);
        return stage is null ? name : ExampleLabel(project, "Part", stage.Id, name);
    }

    private static readonly Regex WorkpieceOrdinal = new(@"/WP(\d+)$", RegexOptions.CultureInvariant);
    private static readonly Regex FrameOrdinal = new(@"/frame/(\d+)$", RegexOptions.CultureInvariant);

    /// <summary>
    /// 제품 이름 칸에 보일 글. 레시피에 저장된 기본 제품 이름("시험 작업물", MaterialFlowDefinition 기본값)만 현재 언어로 바꾸고,
    /// 사용자가 직접 정한 이름은 번역하지 않고 그대로 둔다.
    /// </summary>
    public static string WorkpieceName(string? name) => name == "시험 작업물" ? OpenVisionLanguageService.Tr(name) : name ?? string.Empty;

    /// <summary>"실행 #3". 번호가 없으면(세션 밖 · 기록 밖) "실행".</summary>
    public static string Run(int? number) => number is > 0
        ? string.Format(CultureInfo.CurrentCulture, T("SimView.RunNo"), number.Value)
        : T("ScreenName.Run");

    /// <summary>"실행 #3 · 2026-12-03 16:57:46"(시작 시각, 현지 시간).</summary>
    public static string RunAt(int? number, DateTimeOffset startedAtUtc) =>
        Run(number) + " · " + startedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture);

    /// <summary>도움말 한 줄 "원래 ID: …". 지원 · 진단에 원래 키가 필요할 때만 ToolTip에 쓴다.</summary>
    public static string? IdTip(string? id) => string.IsNullOrWhiteSpace(id) ? null
        : string.Format(CultureInfo.CurrentCulture, T("ScreenName.IdTip"), id);

    /// <summary>
    /// 기록 제품의 화면 번호. 투입 제품은 R〈실행 번호〉-WP〈순번〉(시안 H:6145, 순번은 키 끝 WP 번호), 고정 자리 제품(Component)은 FIX-〈유닛〉(H:6120).
    /// 한 기록에 같은 WP 번호가 둘 이상 있으면(유닛 실행이 여러 번) 기록 안 투입 순서를 순번으로 쓴다. 실행 번호가 없으면 R 머리를 붙이지 않는다.
    /// </summary>
    public static string Product(MachineRunRecord record, string? productId, int? runNumber, MachineProjectDocument? recipe = null)
    {
        if (string.IsNullOrEmpty(productId)) return T("RunHistory.Missing");
        var product = record.Products.FirstOrDefault(item => item.Id == productId);
        if (product is not null && product.IdentityKind != "Instance")
        {
            var unitId = product.UnitId ?? recipe?.Layouts.SelectMany(layout => layout.Components).FirstOrDefault(part => part.Id == productId)?.UnitId;
            if (!string.IsNullOrEmpty(unitId)) return "FIX-" + unitId;
            return string.IsNullOrWhiteSpace(product.Name) ? Ordinal(record, product) : product.Name;
        }

        int? sequence = WorkpieceOrdinal.Match(productId) is { Success: true } match
            && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
        if (sequence is { } value && record.Products.Count(item => item.IdentityKind == "Instance" && OrdinalOf(item.Id) == value) > 1 && product is not null)
            sequence = record.Products.Where(item => item.IdentityKind == "Instance").ToList().IndexOf(product) + 1;
        if (sequence is null) return product is null ? T("RunResult.ColProduct") : Ordinal(record, product);
        var number = sequence.Value.ToString("000", CultureInfo.InvariantCulture);
        return runNumber is > 0 ? $"R{runNumber.Value.ToString(CultureInfo.InvariantCulture)}-WP{number}" : "WP" + number;
    }

    private static int? OrdinalOf(string id) => WorkpieceOrdinal.Match(id) is { Success: true } match
        && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static string Ordinal(MachineRunRecord record, RunProductRecord product) =>
        string.Format(CultureInfo.CurrentCulture, T("ScreenName.Product"), record.Products.ToList().IndexOf(product) + 1);

    /// <summary>장치 "이름 · 화면 태그"(예: 상면 카메라 · CAM-01, 시안 H:4611 · 선택 이름표 "검사 컨베이어 · CV-01"). 태그가 없으면 이름, 장치가 없으면 "레시피에 없는 장치".</summary>
    public static string Device(IEnumerable<DeviceDefinition> devices, string? deviceId)
    {
        if (string.IsNullOrEmpty(deviceId)) return T("RunHistory.Missing");
        var list = devices as IReadOnlyList<DeviceDefinition> ?? devices.ToArray();
        var device = list.FirstOrDefault(item => item.Id == deviceId);
        if (device is null) return T("ScreenName.UnknownDevice");
        var tag = DeviceDisplayTag.ForDevices(list).GetValueOrDefault(device.Id, string.Empty);
        if (string.IsNullOrWhiteSpace(device.Name)) return tag.Length > 0 ? tag : T("ScreenName.UnnamedDevice");
        return tag.Length > 0 ? device.Name + " · " + tag : device.Name;
    }

    /// <summary>
    /// 화면 이름 규칙에서 쓰는 활성 배치. <c>ActiveLayoutId</c>가 있으면 그 배치(문서에 없으면 null), 비어 있으면 배치가 하나일 때만 그 배치.
    /// 배치가 둘 이상인데 활성 배치가 정해지지 않으면 어느 부품 이름을 쓸지 모르므로 null이고, 호출한 쪽은 정의 이름을 쓴다.
    /// </summary>
    internal static MachineLayoutDefinition? ActiveLayout(MachineProjectDocument? project) =>
        project is null ? null
        : project.Simulation.ActiveLayoutId is { Length: > 0 } activeLayoutId
            ? project.Layouts.FirstOrDefault(candidate => string.Equals(candidate.Id, activeLayoutId, StringComparison.Ordinal))
            : project.Layouts.Count == 1 ? project.Layouts[0] : null;

    /// <summary>
    /// 장치 · 축에 묶인 배치 부품의 이름. <paramref name="bindingId"/>에 묶인 부품(종류 필터를 통과한 것)이 배치에 정확히 하나이고 이름이 비지 않을 때만 그 이름,
    /// 아니면 null. 같은 장치를 부품 둘이 함께 쓰면 어느 이름도 대표하지 않으므로 정의 이름을 쓰게 한다.
    /// </summary>
    internal static string? BoundPartName(MachineLayoutDefinition? layout, string? bindingId, Func<LayoutComponentKind, bool>? kindFilter = null, MachineProjectDocument? project = null)
    {
        if (layout is null || string.IsNullOrEmpty(bindingId)) return null;
        var parts = layout.Components
            .Where(component => string.Equals(component.BehaviorBindingId, bindingId, StringComparison.Ordinal)
                && (kindFilter is null || kindFilter(component.Kind)))
            .Take(2).ToArray();
        if (parts.Length != 1 || string.IsNullOrWhiteSpace(parts[0].Name)) return null;
        return project is null ? parts[0].Name : ExampleLabel(project, "Part", parts[0].Id, parts[0].Name);
    }

    /// <summary>
    /// 문장 안에 넣는 장치 이름(태그 없이). 활성 배치에서 그 장치에 묶인 부품이 하나이고 이름이 있으면 부품 이름(사용자가 장비 배치에서 바꾼 이름),
    /// 아니면 장치 정의 이름. 장치가 레시피에 없으면 "레시피에 없는 장치".
    /// </summary>
    public static string DeviceName(MachineProjectDocument? project, string? deviceId) =>
        BoundDeviceName(project, deviceId) ?? DeviceName(project?.Devices ?? [], deviceId);

    /// <summary>장치 "이름 · 화면 태그". 이름은 <see cref="DeviceName(MachineProjectDocument?, string?)"/>와 같은 규칙이고, 이름이 비면 태그만 보인다.</summary>
    public static string Device(MachineProjectDocument? project, string? deviceId)
    {
        if (BoundDeviceName(project, deviceId) is not { } name) return Device(project?.Devices ?? [], deviceId);
        var tag = DeviceDisplayTag.ForDevices(project!.Devices).GetValueOrDefault(deviceId!, string.Empty);
        return tag.Length > 0 ? name + " · " + tag : name;
    }

    private static readonly Regex AxisFactoryNamePattern = new(@"^(Transfer|Rotation) Axis (\d+)$", RegexOptions.CultureInvariant);

    /// <summary>
    /// 장비 배치가 새 축에 붙이는 영어 기본 이름("Transfer Axis 1" · "Rotation Axis 2")을 현재 언어의 이름("이송 축 1" · "회전 축 2")으로 바꾼다.
    /// 그 모양이 아니면 null이다. 표시 글자만 바꾸며 축 정의 이름은 건드리지 않는다.
    /// </summary>
    public static string? AxisFactoryName(string? name)
    {
        if (name is null || AxisFactoryNamePattern.Match(name) is not { Success: true } match) return null;
        return string.Format(CultureInfo.CurrentCulture, T(match.Groups[1].Value == "Rotation" ? "ScreenName.RotationAxis" : "ScreenName.TransferAxis"), match.Groups[2].Value);
    }

    private static readonly Regex NumberedChannelTail = new(@"^(Move To P|Output |Input )(\d+)$", RegexOptions.CultureInvariant);

    // 장치를 넣을 때 채널 이름 뒤에 붙는 영어 말 → 카탈로그 키. 목록은 LayoutComponentAuthoringFactory(컨베이어 · 실린더 · 축 구동 신호 · 회전 테이블 · 로봇),
    // 축 프리셋 신호 이름(LayoutComponentPresetCatalog "Driver On" · "Driver Alarm"), I/O 점 블록 프리셋의 점 이름, 집기 도구 변경(LayoutComponentEditorViewModel.ApplyRobotTool)에서 뽑았다.
    // 번호가 붙는 말("Move To P4" · "Output 1" · "Input 2")은 NumberedChannelTail이 맡는다.
    private static readonly Dictionary<string, string> FactoryChannelTails = new(StringComparer.Ordinal)
    {
        ["Run"] = "ScreenName.ChannelTail.Run",
        ["Reverse"] = "Equipment.Direction.Reverse",
        ["Extend Command"] = "Seq.SignalLabel.CylinderExtend",
        ["Extended"] = "Seq.SignalLabel.Extended",
        ["Retracted"] = "Seq.SignalLabel.Retracted",
        ["In Position"] = "Equipment.CustomType.Signal.InPosition",
        ["Servo On"] = "Equipment.CustomType.Signal.Servo",
        ["Servo Alarm"] = "Equipment.CustomType.Signal.Alarm",
        ["Homed"] = "Equipment.CustomType.Signal.Homed",
        ["Driver On"] = "ScreenName.ChannelTail.DriverOn",
        ["Driver Alarm"] = "ScreenName.ChannelTail.DriverAlarm",
        ["Index Command"] = "ScreenName.ChannelTail.IndexCommand",
        ["Home"] = "ScreenName.ChannelTail.Home",
        ["Gripper Close"] = "ScreenName.ChannelTail.GripperClose",
        ["Gripper Open"] = "ScreenName.ChannelTail.GripperOpen",
        ["Gripper Detected"] = "ScreenName.ChannelTail.GripperDetected",
        ["Vacuum On"] = "S1J.RobotVacuumOn",
        ["Vacuum Detected"] = "S1J.RobotVacuumConfirm",
        ["Output"] = "Seq.SignalLabel.Output",
        ["Input"] = "Seq.SignalLabel.Input",
        ["Light On"] = "ScreenName.ChannelTail.LightOn",
        ["Trigger"] = "ScreenName.ChannelTail.Trigger",
        ["Red"] = "ScreenName.ChannelTail.Red",
        ["Yellow"] = "ScreenName.ChannelTail.Yellow",
        ["Green"] = "ScreenName.ChannelTail.Green",
        ["Buzzer On"] = "ScreenName.ChannelTail.BuzzerOn",
        ["Valve On"] = "ScreenName.ChannelTail.ValveOn",
        ["Contact On"] = "ScreenName.ChannelTail.ContactOn",
        ["Contact"] = "ScreenName.ChannelTail.Contact",
        ["Pressure Reached"] = "ScreenName.ChannelTail.PressureReached",
        ["Pressure"] = "ScreenName.ChannelTail.Pressure",
    };

    /// <summary>장치를 넣을 때 채널 이름 뒤에 붙은 영어 말("Move To P4" · "In Position" · "Run")의 현재 언어 글. 목록에 없는 말이면 null.</summary>
    public static string? ChannelTail(string? tail)
    {
        if (string.IsNullOrEmpty(tail)) return null;
        if (FactoryChannelTails.TryGetValue(tail, out var key)) return T(key);
        if (NumberedChannelTail.Match(tail) is not { Success: true } match) return null;
        var format = match.Groups[1].Value switch
        {
            "Move To P" => "ScreenName.ChannelTail.MoveToPoint",
            "Output " => "ScreenName.ChannelTail.OutputNumber",
            _ => "ScreenName.ChannelTail.InputNumber",
        };
        return string.Format(CultureInfo.CurrentCulture, T(format), match.Groups[2].Value);
    }

    /// <summary>
    /// 채널 이름의 화면 글. 저장 이름이 소유 장치(축)의 저장 이름 + " " + 알려진 영어 말이면 "장치 화면 이름 · 현재 언어 말"(신호 이름과 같은 꼴)이다.
    /// 뒤쪽 말을 모르면 앞부분만 장치 화면 이름으로 바꾸고, 소유 이름으로 시작하지 않으면 저장 이름 그대로다. 저장 이름은 바꾸지 않는다.
    /// </summary>
    public static string ChannelName(string channelName, string ownerName, string shownOwnerName)
    {
        if (string.IsNullOrEmpty(ownerName) || !channelName.StartsWith(ownerName, StringComparison.Ordinal)) return channelName;
        var rest = channelName[ownerName.Length..];
        return rest.Length > 1 && rest[0] == ' ' && ChannelTail(rest[1..]) is { } tail ? shownOwnerName + " · " + tail : shownOwnerName + rest;
    }

    /// <summary>
    /// 레시피 채널의 화면 이름(<see cref="ChannelName(string, string, string)"/>). 소유는 그 채널을 가진 장치, 없으면 그 채널을 구동 신호로 쓰는 축이다.
    /// 장치 화면 이름은 <see cref="DeviceName(MachineProjectDocument?, string?)"/>, 축은 <see cref="AxisName"/>(영어 기본 축 이름은 현재 언어)이다. 채널이 없거나 이름이 비면 빈 글.
    /// </summary>
    public static string ChannelName(MachineProjectDocument project, string? channelId)
    {
        var name = string.IsNullOrEmpty(channelId) ? null : project.Channels.FirstOrDefault(channel => channel.Id == channelId)?.Name;
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        if (project.Devices.FirstOrDefault(device => device.ChannelIds.Contains(channelId!)) is { } device)
            return string.IsNullOrWhiteSpace(device.Name) ? name : ChannelName(name, device.Name, DeviceName(project, device.Id));
        var axis = project.Axes.FirstOrDefault(item => item.DriveSignals is { } signals
            && (signals.ServoOnChannelId == channelId || signals.InPositionChannelId == channelId || signals.AlarmChannelId == channelId || signals.HomedChannelId == channelId));
        if (axis is null || string.IsNullOrWhiteSpace(axis.Name)) return name;
        var axisName = AxisName(project, axis.Id);
        return ChannelName(name, axis.Name, AxisFactoryName(axisName) ?? axisName);
    }

    /// <summary>
    /// 문장 안에 넣는 신호 이름 "장치 화면 이름 · 신호 말"(예: 그리퍼 로봇 B · 진공 확인). 스텝 표 대상 칸 · 장치별 신호와 같은 이름이다:
    /// 진공 로봇 집기 신호(RobotSignalDisplayName) → 장치 신호 이름(실행 · 전진 완료 · 감지 …, SequenceAuthoringTargetCatalog.SignalNames) → 채널 화면 이름(<see cref="ChannelName(MachineProjectDocument, string?)"/>).
    /// 채널 이름이 비어 있으면 <see cref="Target"/>(장치 이름 · 화면 태그)다.
    /// </summary>
    public static string Signal(MachineProjectDocument project, string? channelId)
    {
        if (string.IsNullOrEmpty(channelId)) return Target(project, channelId);
        var name = RobotSignalDisplayName.TryGet(project, channelId)
            ?? SequenceAuthoringTargetCatalog.SignalNames(project, channelId).GetValueOrDefault(channelId)
            ?? ChannelName(project, channelId);
        return string.IsNullOrWhiteSpace(name) ? Target(project, channelId) : name;
    }

    /// <summary>축의 화면 이름. 활성 배치에서 그 축에 묶인 스테이지 부품이 하나이고 이름이 있으면 부품 이름, 아니면 축 정의 이름. 축이 없거나 이름이 비면 빈 글.</summary>
    public static string AxisName(MachineProjectDocument project, string axisId)
    {
        var axis = project.Axes.FirstOrDefault(item => item.Id == axisId);
        if (axis is null) return string.Empty;
        return BoundPartName(ActiveLayout(project), axisId, kind => kind is LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage)
            ?? axis.Name ?? string.Empty;
    }

    // 레시피에 있는 장치일 때만 부품 이름을 찾는다. 지워진 장치에 묶인 부품이 남아 있어도 "레시피에 없는 장치"로 보이게 한다.
    private static string? BoundDeviceName(MachineProjectDocument? project, string? deviceId) =>
        project is null || string.IsNullOrEmpty(deviceId) || !project.Devices.Any(device => device.Id == deviceId) ? null
        : BoundPartName(ActiveLayout(project), deviceId, project: project);

    /// <summary>
    /// 로봇 티칭 점의 화면 이름. 예전 레시피 · 예제는 NG 놓기 점(P3)을 "NG Place"(생성기 기본 이름)로 저장했다. 이 이름은 카탈로그 글로 보인다(역할 실습 R1: 3D 장면에 영어로 보였다).
    /// 사용자가 지은 이름은 그대로, 이름이 없으면 점 ID다.
    /// </summary>
    public static string RobotPoint(RobotPointDefinition point) =>
        string.IsNullOrEmpty(point.Name) ? point.Id
        : point.Name == LayoutComponentAuthoringFactory.LegacyNgPlacePointName ? T("Robot.Point.NgPlace") : point.Name;

    /// <summary>
    /// 스텝 대상 · 고장 대상처럼 종류를 모르는 ID의 화면 이름. 장치("이름 · 태그") → 장치 채널(장치 이름 · 채널 태그 "CV-01.run") → 축 → 장치 배치 부품 이름 → 유닛 이름 순으로 찾고,
    /// 없으면 "레시피에 없는 장치". 장치 · 축 이름은 활성 배치에 묶인 부품이 하나면 그 부품 이름이다.
    /// </summary>
    public static string Target(MachineProjectDocument? project, string? targetId) =>
        string.IsNullOrEmpty(targetId) ? T("RunHistory.Missing") : TryTarget(project, targetId) ?? T("ScreenName.UnknownDevice");

    /// <summary><see cref="Target"/>와 같은 순서(+ 시퀀스)로 찾고, 찾지 못하면 null(호출한 쪽이 대체 글을 정한다).</summary>
    public static string? TryTarget(MachineProjectDocument? project, string? targetId)
    {
        if (string.IsNullOrEmpty(targetId) || project is null) return null;
        if (project.Devices.Any(device => device.Id == targetId)) return Device(project, targetId);
        if (project.Devices.FirstOrDefault(device => device.ChannelIds.Contains(targetId)) is { } owner)
        {
            var channel = DeviceDisplayTag.ForChannels(project).GetValueOrDefault(targetId);
            var ownerName = DeviceName(project, owner.Id);
            return string.IsNullOrEmpty(channel) ? ownerName : ownerName + " · " + channel;
        }
        var axis = project.Axes.FirstOrDefault(item => item.Id == targetId);
        if (axis is not null && AxisName(project, axis.Id) is var axisName && !string.IsNullOrWhiteSpace(axisName)) return axisName;
        var part = project.Layouts.SelectMany(layout => layout.Components).FirstOrDefault(item => item.Id == targetId || item.BehaviorBindingId == targetId);
        if (!string.IsNullOrWhiteSpace(part?.Name)) return ExampleLabel(project, "Part", part.Id, part.Name);
        // 레시피에 있지만 이름이 빈 부품 · 축은 ID 대신 "이름 없는 장치".
        if (part is not null || axis is not null) return T("ScreenName.UnnamedDevice");
        var unit = project.Stations.SelectMany(station => station.Units).FirstOrDefault(item => item.Id == targetId);
        if (!string.IsNullOrWhiteSpace(unit?.Name)) return ExampleLabel(project, "Unit", unit.Id, unit.Name);
        return project.Sequences.Any(sequence => sequence.Id == targetId) ? Sequence(project, targetId) : null;
    }

    internal static string? ConditionTarget(MachineProjectDocument? project, string? targetId)
    {
        if (project is null || string.IsNullOrEmpty(targetId)) return null;
        if (!project.Channels.Any(channel => channel.Id == targetId)) return TryTarget(project, targetId);

        var channelName = ChannelName(project, targetId);
        if (string.IsNullOrWhiteSpace(channelName) || channelName == targetId)
            channelName = DigitalIoCommissioningViewModel.BuildChannelCodes(project).GetValueOrDefault(targetId, string.Empty);
        if (project.Devices.FirstOrDefault(device => device.ChannelIds.Contains(targetId)) is not { } owner)
            return string.IsNullOrWhiteSpace(channelName) ? TryTarget(project, targetId) : channelName;

        var deviceName = DeviceName(project, owner.Id);
        var device = Device(project, owner.Id);
        if (channelName == deviceName || string.IsNullOrWhiteSpace(channelName)) return device;
        if (channelName.StartsWith(deviceName + " · ", StringComparison.Ordinal))
            channelName = channelName[(deviceName.Length + 3)..];
        return $"{device} · {channelName}";
    }

    /// <summary>문장 안에 넣는 장치 이름(태그 없이). 이름이 비면 태그, 장치가 없으면 "레시피에 없는 장치".</summary>
    public static string DeviceName(IEnumerable<DeviceDefinition> devices, string? deviceId)
    {
        if (string.IsNullOrEmpty(deviceId)) return T("RunHistory.Missing");
        var list = devices as IReadOnlyList<DeviceDefinition> ?? devices.ToArray();
        var device = list.FirstOrDefault(item => item.Id == deviceId);
        if (device is null) return T("ScreenName.UnknownDevice");
        return string.IsNullOrWhiteSpace(device.Name) ? Device(list, deviceId) : device.Name;
    }

    /// <summary>유닛 목록 · 선택 상자의 글: 유닛 이름, 이름이 없으면 "유닛 N"(라인 순서 번호). 유닛 ID는 내부 키라 쓰지 않는다(사용자 지시 2026-12-03).</summary>
    public static string UnitLabel(MachineUnitDefinition unit, int index) =>
        string.IsNullOrWhiteSpace(unit.Name) ? string.Format(CultureInfo.CurrentCulture, T("ScreenName.UnnamedUnit"), index + 1) : unit.Name;

    /// <summary>유닛 이름. 유닛 ID가 없거나 레시피에 없으면 시퀀스로 찾은 이름(<see cref="Sequence"/>).</summary>
    public static string UnitOrSequence(MachineProjectDocument? recipe, string? unitId, string? sequenceId)
    {
        var unit = string.IsNullOrEmpty(unitId) ? null : recipe?.Stations.SelectMany(station => station.Units).FirstOrDefault(item => item.Id == unitId);
        return string.IsNullOrWhiteSpace(unit?.Name) ? Sequence(recipe, sequenceId) : unit.Name;
    }

    /// <summary>시퀀스는 유닛 이름으로 보인다. 유닛에 속하지 않으면 시퀀스 이름, 레시피에 없으면 "레시피에 없는 시퀀스".</summary>
    public static string Sequence(MachineProjectDocument? recipe, string? sequenceId)
    {
        if (string.IsNullOrEmpty(sequenceId)) return T("RunHistory.Missing");
        var sequence = recipe?.Sequences.FirstOrDefault(item => item.Id == sequenceId);
        if (sequence is null) return T("ScreenName.UnknownSequence");
        var unit = string.IsNullOrEmpty(sequence.UnitId) ? null
            : recipe!.Stations.SelectMany(station => station.Units).FirstOrDefault(item => item.Id == sequence.UnitId);
        if (!string.IsNullOrWhiteSpace(unit?.Name)) return unit.Name;
        return string.IsNullOrWhiteSpace(sequence.Name) ? T("ScreenName.UnnamedSequence") : sequence.Name;
    }

    /// <summary>기록의 실행 범위(쉼표로 이은 시퀀스 ID)를 유닛 이름 목록으로. 비어 있으면 "미기록".</summary>
    public static string Scope(MachineProjectDocument? recipe, string? scope)
    {
        var ids = (scope ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return ids.Length == 0 ? T("RunHistory.Missing") : string.Join(", ", ids.Select(id => Sequence(recipe, id)).Distinct());
    }

    /// <summary>스텝 "#06 이름"(시퀀스 안 1부터, 두 자리, 시안 R8t "#07 0.5 s 대기"). 레시피에서 찾지 못하면 "레시피에 없는 스텝".</summary>
    public static string Step(MachineProjectDocument? recipe, string? sequenceId, string? stepId)
    {
        if (string.IsNullOrEmpty(stepId)) return T("RunHistory.Missing");
        var sequence = recipe?.Sequences.FirstOrDefault(item => item.Id == sequenceId);
        return sequence is null ? T("ScreenName.UnknownStep") : StepWithSource(sequence, stepId, OpenVisionLab.Machine.Recipes.RecipeCopyService.ExampleSourceId(recipe!));
    }

    public static string StepAction(SequenceStepAction action) => action == SequenceStepAction.Loop
        ? T("Seq.Kind.Loop") : OpenVisionLanguageService.T($"Sequence.Action.{action}", string.Empty, string.Empty);

    internal static string StepLabel(SequenceStepDefinition step, string? sequenceId, string? source)
    {
        if (string.IsNullOrWhiteSpace(step.Name) || step.Name == step.Id) return StepAction(step.Action);
        return source is null ? step.Name : OpenVisionLanguageService.DefaultLabel($"Example.Step.{source}.{sequenceId}.{step.Id}", step.Name);
    }

    public static string Step(SequenceDefinition sequence, string stepId) => StepWithSource(sequence, stepId, null);

    internal static string StepWithSource(SequenceDefinition sequence, string stepId, string? source)
    {
        var index = sequence.Steps.FindIndex(step => step.Id == stepId);
        if (index < 0) return T("ScreenName.UnknownStep");
        var step = sequence.Steps[index];
        var name = StepLabel(step, sequence.Id, source);
        var number = "#" + (index + 1).ToString("00", CultureInfo.InvariantCulture);
        return string.IsNullOrWhiteSpace(name) ? number : number + " " + name;
    }

    internal static string RobotConditionStep(MachineProjectDocument recipe, string robotId, SequenceDefinition sequence, string stepId)
    {
        var index = sequence.Steps.FindIndex(step => step.Id == stepId);
        if (index < 0) return T("ScreenName.UnknownStep");
        var step = sequence.Steps[index];
        var robot = recipe.Devices.FirstOrDefault(device => device.Id == robotId)?.Robot;
        var point = robot?.Points.FirstOrDefault(point => point.MoveCommandChannelId == step.TargetId);
        var label = step.Action == SequenceStepAction.WaitSignal ? T("Sim.Conditions.Equipment.GripFeedback")
            : step.TargetId == robot?.GripCommandChannelId ? T("Sim.Conditions.Equipment.GripCommand")
            : string.IsNullOrWhiteSpace(point?.Name) ? T("Sim.Conditions.Equipment.MoveCommand") : point.Name;
        return $"#{(index + 1).ToString("00", CultureInfo.InvariantCulture)} {label}";
    }

    /// <summary>촬영 ID("device.camera-1/frame/00000003") → "촬영 3". 비어 있으면 "미기록", 번호를 읽지 못하면 "촬영".</summary>
    public static string Capture(string? acquisitionId) => string.IsNullOrEmpty(acquisitionId) ? T("RunHistory.Missing")
        : FrameOrdinal.Match(acquisitionId) is { Success: true } match
        && long.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var ordinal)
        ? string.Format(CultureInfo.CurrentCulture, T("ScreenName.Capture"), ordinal)
        : T("ScreenName.CaptureUnnumbered");

    private static readonly Regex WorkpieceKey = new(@"\b[0-9a-f]{32}/unit-run\d+/(WP\d+)\b", RegexOptions.CultureInvariant);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<MachineProjectDocument, IdIndex> IdIndexes = new();

    private sealed record IdIndex(int Signature, Regex? Pattern, IReadOnlyDictionary<string, string> Names);

    /// <summary>
    /// 엔진 원문 같은 자유 글에 섞인 장치 · 채널 · 부품 · 축 · 시퀀스 ID를 화면 이름으로 바꾼다. 제품 경로 키는 "WP001"로 줄인다.
    /// 스텝 ID는 짧아 다른 낱말과 겹치므로 여기서 바꾸지 않는다(호출한 쪽이 시퀀스를 알 때 <see cref="Step"/>로 바꾼다).
    /// shortcut: 레시피마다 ID 목록을 한 번 만들어 두고, 장치 · 부품 · 축 · 시퀀스 수, 활성 배치, 장치 · 부품(묶인 장치 포함) · 축 이름이 바뀔 때만 다시 만든다.
    /// 유닛 · 시퀀스 이름만 바꾸면 다음 재계산 전까지 옛 이름이 보인다.
    /// </summary>
    public static string ReplaceIds(MachineProjectDocument? project, string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        text = WorkpieceKey.Replace(text, "$1");
        if (project is null) return text;
        var signature = IdIndexSignature(project);
        if (!IdIndexes.TryGetValue(project, out var index) || index.Signature != signature)
        {
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            void Add(string? id, string name) { if (!string.IsNullOrEmpty(id) && !string.IsNullOrWhiteSpace(name)) names.TryAdd(id, name); }
            foreach (var device in project.Devices)
            {
                Add(device.Id, DeviceName(project, device.Id));
                foreach (var channel in device.ChannelIds) Add(channel, TryTarget(project, channel) ?? string.Empty);
            }
            foreach (var part in project.Layouts.SelectMany(layout => layout.Components)) Add(part.Id, part.Name);
            foreach (var axis in project.Axes) Add(axis.Id, AxisName(project, axis.Id));
            foreach (var sequence in project.Sequences) Add(sequence.Id, Sequence(project, sequence.Id));
            // 긴 ID부터 맞춘다("device.camera-1"이 "camera-1"보다 먼저). 앞뒤가 ID 글자(ASCII 영숫자 . - _ /)이면 맞추지 않는다.
            // \w는 한글도 낱말 글자로 보므로 쓰지 않는다. 실행 로그 번역은 ID 바로 뒤에 조사를 붙이므로("sequence.U-01이(가)") 한글이 뒤따라도 바꿔야 한다.
            // 바로 뒤의 조사는 josa 묶음으로 함께 잡아 바꾼 이름의 받침에 맞춰 다시 고른다.
            var alternation = string.Join("|", names.Keys.OrderByDescending(key => key.Length).Select(Regex.Escape));
            var pattern = alternation.Length == 0 ? null : new Regex(
                $@"(?<![A-Za-z0-9_.\-/])(?<id>{alternation})(?![A-Za-z0-9_\-/]|\.[A-Za-z0-9_])(?<josa>{JosaPattern})?", RegexOptions.CultureInvariant);
            index = new IdIndex(signature, pattern, names);
            IdIndexes.AddOrUpdate(project, index);
        }
        return index.Pattern is null ? text : index.Pattern.Replace(text, match => WithJosa(index.Names[match.Groups["id"].Value], match.Groups["josa"]));
    }

    // ID 바로 뒤의 조사: "이(가)" 꼴 표기, 또는 이미 고른 조사 한 낱말(뒤에 한글이 이어지면 "이며" · "에서"처럼 다른 말이므로 잡지 않는다).
    private const string JosaPattern = @"이\(가\)|을\(를\)|은\(는\)|와\(과\)|으로\(로\)|(?:으로|로|[이가을를은는와과])(?![가-힣])";

    private static readonly (string Marker, string[] Forms)[] JosaMarkers =
        [("이(가)", ["이", "가"]), ("을(를)", ["을", "를"]), ("은(는)", ["은", "는"]), ("와(과)", ["와", "과"]), ("으로(로)", ["으로", "로"])];

    // 바꾼 이름 뒤 조사를 이름의 받침에 맞춘다(ID "sequence.U-01"의 "1"에 맞춘 "이"가 "투입 카메라" 뒤에서는 "가"). 받침을 판단할 수 없는 이름(영문 끝 등)이면 원래 조사를 둔다.
    private static string WithJosa(string name, Group josa)
    {
        if (!josa.Success) return name;
        var marker = JosaMarkers.First(item => item.Marker == josa.Value || item.Forms.Contains(josa.Value)).Marker;
        var resolved = OpenVisionLab.Localization.KoreanJosa.Resolve(name + marker);
        return resolved.EndsWith(marker, StringComparison.Ordinal) ? name + josa.Value : resolved;
    }

    // 이름 색인을 다시 만들지 정하는 값. 수만 보면 이름을 바꿔도 옛 이름이 남으므로 활성 배치와 이름 · 묶음도 넣는다.
    private static int IdIndexSignature(MachineProjectDocument project)
    {
        var hash = new HashCode();
        hash.Add(project.Devices.Count);
        hash.Add(project.Axes.Count);
        hash.Add(project.Sequences.Count);
        hash.Add(project.Simulation.ActiveLayoutId);
        foreach (var device in project.Devices) hash.Add(device.Name);
        foreach (var layout in project.Layouts)
        {
            hash.Add(layout.Id);
            foreach (var part in layout.Components)
            {
                hash.Add(part.Id);
                hash.Add(part.Name);
                hash.Add(part.BehaviorBindingId);
            }
        }
        foreach (var axis in project.Axes) hash.Add(axis.Name);
        return hash.ToHashCode();
    }

    private static string T(string key) => OpenVisionLanguageService.T(key);
}
