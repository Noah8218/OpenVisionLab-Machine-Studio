namespace OpenVisionLab.Machine.Core.Layouts;

/// <summary>
/// 배치 그룹 정리 규칙. 그룹이 하나도 없으면 Groups를 null로 두어 저장 파일에 "groups" 칸이 쓰이지 않게 한다.
/// </summary>
public static class LayoutGroupNormalizer
{
    public const int MaxNameLength = 60;
    public const int MinMemberCount = 2;

    /// <summary>존재하는 장치만, 중복 제거, 한 장치 한 그룹(먼저 나온 그룹), 2개 미만 그룹 버림, root·이름 보정.</summary>
    public static void Normalize(MachineLayoutDefinition layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (layout.Groups is null) return;

        var ids = ComponentIds(layout);
        var owned = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<LayoutGroupDefinition>();
        foreach (var group in layout.Groups)
        {
            if (group is null) continue;

            var members = (group.Members ?? new List<string>())
                .Where(id => id is not null && ids.Contains(id) && !owned.Contains(id))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (members.Count < MinMemberCount) continue;

            foreach (var id in members) owned.Add(id);
            group.Members = members;
            group.Root = members.Contains(group.Root, StringComparer.Ordinal) ? group.Root : members[0];
            group.Name = Truncate(group.Name);
            result.Add(group);
        }

        layout.Groups = result.Count == 0 ? null : result;
    }

    /// <summary>
    /// 새 그룹을 만든다. 멤버가 든 다른 그룹에서는 멤버를 빼고(2개 미만이면 그 그룹 삭제) 모든 그룹의 automatic을 해제한다.
    /// 이름이 비었거나 유효한 장치가 2개 미만이면 null. id를 주지 않으면 다음 "LG-n".
    /// </summary>
    public static LayoutGroupDefinition? Create(MachineLayoutDefinition layout, string? name, IEnumerable<string> memberIds, string? id = null)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(memberIds);
        name = name?.Trim();
        if (string.IsNullOrEmpty(name)) return null;

        var ids = ComponentIds(layout);
        var members = memberIds.Where(item => item is not null && ids.Contains(item)).Distinct(StringComparer.Ordinal).ToList();
        if (members.Count < MinMemberCount) return null;

        var created = new LayoutGroupDefinition
        {
            Id = string.IsNullOrWhiteSpace(id) ? NextId(layout) : id,
            Name = Truncate(name),
            Root = members[0],
            Members = members,
            Automatic = false
        };

        Prune(layout, members);
        (layout.Groups ??= new List<LayoutGroupDefinition>()).Add(created);
        foreach (var group in layout.Groups) group.Automatic = false;
        return created;
    }

    public static bool Ungroup(MachineLayoutDefinition layout, string groupId)
    {
        ArgumentNullException.ThrowIfNull(layout);
        if (layout.Groups is null) return false;

        bool removed = layout.Groups.RemoveAll(group => group is not null && group.Id == groupId) > 0;
        if (layout.Groups.Count == 0) layout.Groups = null;
        return removed;
    }

    /// <summary>이름은 1~60자(앞뒤 공백 제외)여야 한다. 아니면 false.</summary>
    public static bool Rename(MachineLayoutDefinition layout, string groupId, string? name)
    {
        ArgumentNullException.ThrowIfNull(layout);
        name = name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > MaxNameLength) return false;

        var group = layout.Groups?.FirstOrDefault(item => item is not null && item.Id == groupId);
        if (group is null) return false;

        group.Name = name;
        return true;
    }

    /// <summary>장치를 지울 때 쓴다. 모든 그룹에서 멤버를 빼고 2개 미만 그룹을 지운다.</summary>
    public static void RemoveMembers(MachineLayoutDefinition layout, IEnumerable<string> ids)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(ids);
        Prune(layout, ids);
    }

    public static LayoutGroupDefinition? GroupOf(MachineLayoutDefinition layout, string componentId)
    {
        ArgumentNullException.ThrowIfNull(layout);
        return layout.Groups?.FirstOrDefault(group => group?.Members is not null && group.Members.Contains(componentId, StringComparer.Ordinal));
    }

    private static void Prune(MachineLayoutDefinition layout, IEnumerable<string> removeIds)
    {
        if (layout.Groups is null) return;

        var remove = removeIds.ToHashSet(StringComparer.Ordinal);
        foreach (var group in layout.Groups)
        {
            group.Members.RemoveAll(remove.Contains);
            if (group.Members.Count > 0 && !group.Members.Contains(group.Root, StringComparer.Ordinal)) group.Root = group.Members[0];
        }

        layout.Groups.RemoveAll(group => group.Members.Count < MinMemberCount);
        if (layout.Groups.Count == 0) layout.Groups = null;
    }

    private static HashSet<string> ComponentIds(MachineLayoutDefinition layout) =>
        (layout.Components ?? new List<LayoutComponentDefinition>())
            .Where(component => component is not null && !string.IsNullOrWhiteSpace(component.Id))
            .Select(component => component.Id)
            .ToHashSet(StringComparer.Ordinal);

    private static string NextId(MachineLayoutDefinition layout)
    {
        int max = 0;
        foreach (var group in layout.Groups ?? new List<LayoutGroupDefinition>())
        {
            if (group?.Id is { } id && id.StartsWith("LG-", StringComparison.Ordinal) && int.TryParse(id.AsSpan(3), out var number) && number > max)
                max = number;
        }

        return $"LG-{max + 1}";
    }

    private static string Truncate(string? name) =>
        name is null ? string.Empty : name.Length > MaxNameLength ? name[..MaxNameLength] : name;
}
