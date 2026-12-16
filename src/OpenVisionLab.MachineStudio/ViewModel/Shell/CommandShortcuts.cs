using System.Text.Json;
using System.Windows.Input;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>명령 팔레트와 셸이 함께 쓰는 추가 단축키. 메뉴의 표시 언어나 순서로 명령을 찾지 않는다.</summary>
internal sealed class CommandShortcuts
{
    private const string Setting = "machine.command-shortcuts.v1";
    private readonly StudioUiPreferenceStore _store;
    private readonly Dictionary<string, ICommand> _commands;
    private Dictionary<string, string>? _assigned;

    internal CommandShortcuts(MainViewModel main, StudioUiPreferenceStore store)
    {
        _store = store;
        var navigation = main.Navigation;
        _commands = new()
        {
            ["revisions"] = main.OpenRecipeRevisionHistoryCommand,
            ["changeover"] = main.OpenProductChangeoverCommand,
            ["deviceLibrary"] = main.AddDeviceMenuCommand,
            ["moveDialog"] = main.BulkMoveMenuCommand,
            ["placementImpact"] = main.ShowPlacementImpactCommand,
            ["equipment"] = navigation.OpenEquipmentWorkspaceCommand,
            ["inspection"] = navigation.OpenInspectionWorkspaceCommand,
            ["results"] = navigation.OpenResultsWorkspaceCommand,
            ["leftPanel"] = navigation.ToggleLeftPanelCommand
        };
        if (ModuleGate.IsLoaded("sequenceediting")) _commands["sequence"] = navigation.OpenProcessWorkspaceCommand;
        if (ModuleGate.IsLoaded("conditions")) _commands["conditions"] = navigation.OpenExperimentWorkspaceCommand;
        if (ModuleGate.IsLoaded("diagnostics")) _commands["bottomPanel"] = navigation.ToggleEvidenceDrawerCommand;
        Reload();
    }

    internal static IReadOnlyList<string> Gestures { get; } = Enumerable.Range('A', 26).Select(code => $"Ctrl+Shift+{(char)code}").ToArray();
    // 기본 배정은 입력 필터·ShellWindow·장면의 KeyBinding이 계속 처리한다.
    private static bool Reserved(string gesture) => gesture is "Ctrl+Shift+D" or "Ctrl+Shift+F" or "Ctrl+Shift+G"
        or "Ctrl+Shift+L" or "Ctrl+Shift+R" or "Ctrl+Shift+S" or "Ctrl+Shift+Z";

    private static Dictionary<string, string>? Read(StudioUiPreferences preferences)
    {
        if (preferences.ExtensionData?.TryGetValue(Setting, out var stored) != true) return [];
        try { return stored.Deserialize<Dictionary<string, string>>(); }
        catch (JsonException) { return null; }
    }

    internal void Reload() => _assigned = Read(_store.Read());

    private string? Id(ICommand command) => _commands.FirstOrDefault(pair => ReferenceEquals(pair.Value, command)).Key;
    internal bool Supports(CommandPaletteEntry item) => item.Parameter is null && Id(item.Command) is not null;
    internal string Shortcut(ICommand command) => Id(command) is { } id && _assigned?.GetValueOrDefault(id) is { } gesture
        && Gestures.Contains(gesture) && !Reserved(gesture) && _assigned.Values.Count(value => value == gesture) == 1 ? gesture : string.Empty;

    internal ICommand? Resolve(Key key)
    {
        if ((int)key < (int)Key.A || (int)key > (int)Key.Z) return null;
        string gesture = $"Ctrl+Shift+{key}";
        if (_assigned is null || Reserved(gesture)) return null;
        return _assigned.Where(pair => pair.Value == gesture).ToArray() is [var entry]
            ? _commands.GetValueOrDefault(entry.Key) : null;
    }

    internal string Save(CommandPaletteEntry entry, string? gesture)
    {
        if (!Supports(entry) || Id(entry.Command) is not { } id || _assigned is null) return "Shortcut.Failed";
        if (gesture is not null && (!Gestures.Contains(gesture) || Reserved(gesture))) return "Shortcut.Reserved";
        if (gesture is not null && _assigned.Any(pair => pair.Value == gesture && pair.Key != id)) return "Shortcut.Conflict";
        string? error = "Shortcut.Failed";
        _store.Update(current =>
        {
            var map = Read(current);
            if (map is null || map.GetValueOrDefault(id) != _assigned.GetValueOrDefault(id)) return current;
            if (gesture is not null && map.Any(pair => pair.Value == gesture && pair.Key != id))
            {
                error = "Shortcut.Conflict";
                return current;
            }
            if (gesture is null) map.Remove(id);
            else map[id] = gesture;
            var data = new Dictionary<string, JsonElement>(current.ExtensionData ?? []);
            if (map.Count == 0) data.Remove(Setting);
            else data[Setting] = JsonSerializer.SerializeToElement(map);
            error = null;
            return current with { ExtensionData = data };
        });
        if (error is not null) return error;
        Reload();
        if (_assigned is null || _assigned.GetValueOrDefault(id) != gesture) return "Shortcut.Failed";
        return gesture is null ? "Shortcut.Removed" : "Shortcut.Saved";
    }
}
