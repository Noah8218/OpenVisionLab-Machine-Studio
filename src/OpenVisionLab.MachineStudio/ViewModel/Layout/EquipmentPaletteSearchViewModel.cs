namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>장치 목록과 현재 언어로 표시한 추가 항목을 같은 검색어로 거른다.</summary>
internal sealed class EquipmentPaletteSearchViewModel
{
    private readonly string _text;

    internal EquipmentPaletteSearchViewModel(IReadOnlyList<DeviceCardGroup> groups, string query,
        string? customLabel, string trayLabel, string? trayTip)
    {
        _text = query.Trim();
        ShowCustom = _text.Length == 0 || ContainsSearch(customLabel);
        ShowTray = _text.Length == 0 || ContainsSearch(trayLabel) || ContainsSearch(trayTip);
        if (_text.Length == 0) return;

        CardFilter = item => Matches((DeviceCardItem)item);
        GroupFilter = item => ((DeviceCardGroup)item).Cards.Any(Matches);
        if (ShowCustom || ShowTray || groups.Any(group => group.Cards.Any(Matches))) return;

        ShowNote = true;
        Note = OpenVisionLanguageService.T("Equipment.PaletteNoResults", "검색 결과가 없습니다", "No search results");
        if (_text.Contains("지그", StringComparison.Ordinal) || _text.Contains("고정", StringComparison.Ordinal) || _text.Contains("정지", StringComparison.Ordinal))
            Note += " · " + OpenVisionLanguageService.T("Equipment.PaletteJigHint",
                "정지 제품(고정 지그)은 장치가 아닙니다. 장치를 하나 넣은 뒤 공정 라인 줄의 [유닛 설정]에서 놓습니다.",
                "Fixed products (jigs) are not devices. Add a device first, then place them from [Unit settings] on the process line row.");
    }

    internal Predicate<object>? CardFilter { get; }
    internal Predicate<object>? GroupFilter { get; }
    internal bool ShowCustom { get; }
    internal bool ShowTray { get; }
    internal bool ShowNote { get; }
    internal string Note { get; } = string.Empty;

    private bool ContainsSearch(string? value) => value?.Contains(_text, StringComparison.CurrentCultureIgnoreCase) == true;

    private bool Matches(DeviceCardItem card) => ContainsSearch(card.Name) || ContainsSearch(card.Spec.DisplayTooltip);
}
