using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Layouts;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 시안의 장치 꼬리표(CV-01 · CYL-01 · IO-01 · CAM-01 · HMS-01 …) 계산. 저장된 장치 ID는 바꾸지 않고 화면에 보일 때만 쓴다.
/// shortcut: 꼬리표는 저장하지 않고 project.Devices 순서(종류별 순번)로 매기므로 장치를 지우면 뒤 순번이 바뀐다. 저장 ID 체계를 정하면 그쪽으로 바꾼다.
/// </summary>
internal static class DeviceDisplayTag
{
    /// <summary>시안 PART 정의의 prefix. 이 표에 없는 종류는 꼬리표가 없다(빈 문자열).</summary>
    internal static string Prefix(DeviceDefinition device) => device.Kind switch
    {
        DeviceKind.Conveyor => "CV",
        DeviceKind.Sensor => "SEN",
        DeviceKind.Cylinder => "CYL",
        DeviceKind.IoBlock => "IO",
        DeviceKind.Robot => "RB",
        DeviceKind.IndexTable => "TBL",
        DeviceKind.Camera => device.Camera?.NumericalInput?.InputKind == NumericalCameraInputKind.HeightMap3D ? "HMS" : "CAM",
        _ => string.Empty
    };

    /// <summary>장치 ID → "CV-01" (종류 안 순번 두 자리).</summary>
    internal static IReadOnlyDictionary<string, string> ForDevices(MachineProjectDocument project) => ForDevices(project.Devices);

    /// <summary>장치 목록 순서로 매긴 꼬리표. 실행 기록의 적용 레시피처럼 프로젝트 문서 없이 장치 목록만 있을 때 쓴다.</summary>
    internal static IReadOnlyDictionary<string, string> ForDevices(IEnumerable<DeviceDefinition> devices)
    {
        // 장비 목록 · 실행 화면 이름이 스냅샷마다 여러 번 부른다(2026-12-06 재생 할당 측정). 결과는 장치 순서대로의 ID · 접두어로만 정해지므로
        // 마지막으로 만든 사전의 ID · 접두어와 같으면 그 사전을 그대로 돌려준다. 장치 정의는 제자리에서 바뀔 수 있어 목록 객체가 아니라 값을 비교한다.
        // 돌려준 사전은 고치지 않는다(호출자는 읽기만 한다). 여러 스레드에서 불러도 캐시 항목은 통째로 바꾼다.
        if (devices is IReadOnlyList<DeviceDefinition> list)
        {
            if (Volatile.Read(ref _lastTags) is { } cached && cached.Matches(list)) return cached.Tags;
            var built = Build(list);
            var ids = new string[list.Count];
            var prefixes = new string[list.Count];
            for (int index = 0; index < list.Count; index++)
            {
                ids[index] = list[index].Id;
                prefixes[index] = Prefix(list[index]);
            }
            Volatile.Write(ref _lastTags, new TagCache(ids, prefixes, built));
            return built;
        }
        return Build(devices);
    }

    private static TagCache? _lastTags;

    private sealed record TagCache(string[] Ids, string[] Prefixes, IReadOnlyDictionary<string, string> Tags)
    {
        public bool Matches(IReadOnlyList<DeviceDefinition> devices)
        {
            if (devices.Count != Ids.Length) return false;
            for (int index = 0; index < Ids.Length; index++)
            {
                if (!string.Equals(Ids[index], devices[index].Id, StringComparison.Ordinal)
                    || !string.Equals(Prefixes[index], Prefix(devices[index]), StringComparison.Ordinal)) return false;
            }
            return true;
        }
    }

    private static Dictionary<string, string> Build(IEnumerable<DeviceDefinition> devices)
    {
        var tags = new Dictionary<string, string>(StringComparer.Ordinal);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (DeviceDefinition device in devices)
        {
            string prefix = Prefix(device);
            if (prefix.Length == 0) continue;
            counts[prefix] = counts.GetValueOrDefault(prefix) + 1;
            tags.TryAdd(device.Id, $"{prefix}-{counts[prefix]:00}");
        }
        return tags;
    }

    /// <summary>
    /// 축 ID → "AX-01"(project.Axes 순번, 1부터). 장비 목록 · 시퀀스 카드 · ID 미리보기(tag:AX-01을 project.Axes[0]으로 되찾는다)가 같은 번호를 쓴다.
    /// 축이 없으면 빈 글. 시뮬레이션 장치 탭의 0부터 세는 채널 코드(SimulationDeviceRow.ResolveChannelCode)와는 다른 값이다.
    /// </summary>
    internal static string ForAxis(MachineProjectDocument project, string? axisId)
    {
        var index = string.IsNullOrEmpty(axisId) ? -1 : project.Axes.FindIndex(axis => axis.Id == axisId);
        return index < 0 ? string.Empty : $"AX-{index + 1:00}";
    }

    /// <summary>
    /// 배치 부품 ID → 화면 태그. 장비 목록 · 장면 이름표 · 속성 열 머리가 같은 태그를 보이도록 한 곳에서 정한다.
    /// 순서: (1) 묶인 장치의 꼬리표(CV · CAM · HMS …) (2) 축에 묶인 스테이지는 <see cref="ForAxis"/> (3) 투입 · 배출 위치는 FD · EX + 배치 문서 안 순번(1부터)
    /// (4) 그 밖(조명 · 프레임 · 제품 등)은 태그가 없어 사전에 넣지 않는다.
    /// shortcut: 태그는 저장하지 않고 문서 순서로 매기므로 부품을 지우면 뒤 번호가 바뀐다.
    /// </summary>
    internal static IReadOnlyDictionary<string, string> ForLayout(MachineProjectDocument project, MachineLayoutDefinition? layout)
    {
        var tags = new Dictionary<string, string>(StringComparer.Ordinal);
        if (layout is null) return tags;
        var deviceTags = ForDevices(project);
        var positionCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (LayoutComponentDefinition component in layout.Components)
        {
            string binding = component.BehaviorBindingId ?? string.Empty;
            string tag;
            if (deviceTags.TryGetValue(binding, out string? deviceTag)) tag = deviceTag;
            else if (component.Kind is LayoutComponentKind.LinearStage or LayoutComponentKind.RotaryStage) tag = ForAxis(project, binding);
            else if (component.Kind is LayoutComponentKind.FeedPosition or LayoutComponentKind.ExitPosition)
            {
                string prefix = component.Kind == LayoutComponentKind.FeedPosition ? "FD" : "EX";
                positionCounts[prefix] = positionCounts.GetValueOrDefault(prefix) + 1;
                tag = $"{prefix}-{positionCounts[prefix]:00}";
            }
            else tag = string.Empty;
            if (tag.Length > 0) tags.TryAdd(component.Id, tag);
        }
        return tags;
    }

    /// <summary>채널 ID → "CV-01.run" (장치 꼬리표 + 채널 ID 마지막 마디).</summary>
    internal static IReadOnlyDictionary<string, string> ForChannels(MachineProjectDocument project)
    {
        var deviceTags = ForDevices(project);
        var tags = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (DeviceDefinition device in project.Devices)
        {
            if (!deviceTags.TryGetValue(device.Id, out string? tag)) continue;
            foreach (string channelId in device.ChannelIds)
            {
                string signal = channelId[(channelId.LastIndexOf('.') + 1)..];
                tags.TryAdd(channelId, signal.Length == 0 ? tag : $"{tag}.{signal}");
            }
        }
        var channelCodes = DigitalIoCommissioningViewModel.BuildChannelCodes(project);
        foreach (var channel in project.Channels)
            if (!tags.ContainsKey(channel.Id) && channelCodes.TryGetValue(channel.Id, out var code)) tags.Add(channel.Id, code);
        return tags;
    }
}
