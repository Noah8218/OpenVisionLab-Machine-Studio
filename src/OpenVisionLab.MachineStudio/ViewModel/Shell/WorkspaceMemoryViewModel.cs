using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows.Input;
using OpenVisionLab.Machine.Core.Projects;

namespace OpenVisionLab.MachineStudio.ViewModel;

public enum WorkspaceDensity { Normal, Compact, Comfortable }

/// <summary>사용자의 행 간격, 편집 위치와 목적별 패널 배치만 관리한다. 레시피나 실행 상태를 쓰지 않는다.</summary>
public sealed class WorkspaceMemoryViewModel : ViewModelBase
{
    private const string DensityKey = "machine.workspace.density.v1";
    private const string DensitySuffix = ".density";

    private sealed record Position(string Workspace, string Fingerprint, string? Unit, string? Station, string? Component,
        string? Sequence, string? Step, SceneViewBookmark? View);

    private readonly MainViewModel _main;
    private readonly StudioUiPreferenceStore _store;
    private bool _reviewing;

    internal WorkspaceMemoryViewModel(MainViewModel main, StudioUiPreferenceStore store)
    {
        _main = main;
        _store = store;
        Density = ParseDensity(Read(DensityKey)) ?? WorkspaceDensity.Normal;
        SetDensityCommand = new RelayCommand(parameter =>
        {
            if (!_reviewing && ParseDensity(parameter as string) is { } density && !SetDensity(density))
                _main.ShowToast(Text("Failed"));
        }, parameter => !_reviewing && ParseDensity(parameter as string) is not null);
        Command = new RelayCommand(parameter => { if (parameter is string action) Execute(action); },
            _ => !_reviewing && _main.CanChangeWorkspaceMemory);
    }

    public WorkspaceDensity Density { get; private set; }
    public bool IsCompact => Density == WorkspaceDensity.Compact;
    public bool IsNormal => Density == WorkspaceDensity.Normal;
    public bool IsComfortable => Density == WorkspaceDensity.Comfortable;
    public ICommand SetDensityCommand { get; }
    public ICommand Command { get; }

    private static WorkspaceDensity? ParseDensity(string? value) => value switch
    {
        nameof(WorkspaceDensity.Compact) => WorkspaceDensity.Compact,
        nameof(WorkspaceDensity.Normal) => WorkspaceDensity.Normal,
        nameof(WorkspaceDensity.Comfortable) => WorkspaceDensity.Comfortable,
        _ => null
    };

    private bool SetDensity(WorkspaceDensity density)
    {
        bool saved = Density == density || TryWrite(DensityKey, density.ToString());
        if (saved && Density != density)
        {
            Density = density;
            OnPropertyChanged(nameof(Density));
        }
        // 체크된 메뉴를 다시 눌렀거나 저장이 실패해도 실제 적용값을 표시한다.
        OnPropertyChanged(nameof(IsCompact));
        OnPropertyChanged(nameof(IsNormal));
        OnPropertyChanged(nameof(IsComfortable));
        return saved;
    }

    internal Func<SceneViewBookmark?>? CaptureView { get; set; }
    internal Action<SceneViewBookmark, Func<bool>>? RestoreView { get; set; }
    internal Func<string, string?>? CapturePanels { get; set; }
    internal Func<string, string, bool>? RestorePanels { get; set; }
    internal Func<string, string, string, bool>? Confirm { get; set; }

    internal void OfferRecent(string path)
    {
        if (PositionKey(path, _main.CurrentProject.Id) is { } key && key == CurrentKey && Read(key) is not null)
            Execute("recent");
    }

    private string? CurrentKey => PositionKey(_main.CurrentProjectPath, _main.CurrentProject.Id);

    internal static string? PositionKey(string? path, string projectId)
    {
        if (string.IsNullOrWhiteSpace(projectId) || string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)
            || !char.IsAsciiLetter(path[0]) || path[1] != ':' || !path.EndsWith(".ovmachine", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            var fullPath = Path.GetFullPath(path);
            if (new DriveInfo(fullPath[..3]).DriveType != DriveType.Fixed) return null;
            return "machine.workspace.position.v1." + Hash(fullPath.ToUpperInvariant() + "\n" + projectId);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException) { return null; }
    }

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private void Execute(string action)
    {
        if (_reviewing || !_main.CanChangeWorkspaceMemory) return;
        _reviewing = true;
        try
        {
            var parts = action.Split('.');
            if (parts is [var operation, "Teaching" or "Design" or "Debug" or "Operation"]) Panels(operation, parts[1]);
            else if (CurrentKey is { } key) PositionAction(action, key);
            else _main.ShowToast(Text("Unavailable"));
        }
        finally { _reviewing = false; }
    }

    private void PositionAction(string action, string key)
    {
        var project = _main.CurrentProject;
        var revision = _main._projectLifecycle.Revision;
        var prior = Read(key);
        bool Current() => _main.CanChangeWorkspaceMemory && project == _main.CurrentProject && CurrentKey == key && _main._projectLifecycle.Revision == revision;
        if (action == "remember")
        {
            var layout = _main.Layout;
            var editor = _main.SequenceEditor;
            var workspace = _main.Navigation.DockWorkspace;
            var scene = workspace == "equipment" ? CaptureView?.Invoke() : null;
            if (workspace is not ("equipment" or "sequence")
                || workspace == "equipment" && (layout.SelectionCount > 1 || !ValidView(scene))
                || workspace == "sequence" && (editor.SelectedSequence is null || editor.SelectedStep is null || editor.HasMultiSelection))
            {
                _main.ShowToast(Text("Unavailable"));
                return;
            }
            var sequence = workspace == "sequence" ? editor.SelectedSequence?.Id : null;
            var position = new Position(workspace, Fingerprint(project, sequence), layout.ActiveUnitId, layout.ActiveStationId,
                scene is null ? null : layout.SelectedItem?.Id, sequence, sequence is null ? null : editor.SelectedStep?.Id, scene);
            if (prior is not null && !Ask("Overwrite", "Save")) return;
            if (Current() && _main.Navigation.DockWorkspace == workspace)
                Write(key, JsonSerializer.Serialize(position), Text("PositionSaved"));
            return;
        }
        if (prior is null) { _main.ShowToast(Text("NotFound")); return; }
        if (action == "forget") { Write(key, null, Text("PositionRemoved")); return; }
        if (action is not ("restore" or "recent")) return;
        Position? saved;
        try { saved = JsonSerializer.Deserialize<Position>(prior); }
        catch (JsonException) { saved = null; }
        if (saved is null || !Matches(project, saved)) { _main.ShowToast(Text("Stale")); return; }
        if (action == "recent" && !Ask("Offer", "Restore", "Default", project.Name)) return;
        if (!Current() || !Matches(project, saved)) return;
        if (saved.Workspace == "sequence")
        {
            if (!_main.Navigation.IsSequenceWorkspace) _main.Navigation.OpenSequenceEditorCommand.Execute(null);
            if (!_main.Navigation.IsSequenceWorkspace) { _main.ShowToast(Text("Stale")); return; }
            _main.SequenceEditor.SelectStep(saved.Sequence!, saved.Step!);
        }
        else
        {
            if (!_main.Navigation.IsEquipmentWorkspace) _main.Navigation.OpenEquipmentWorkspaceCommand.Execute(null);
            if (!_main.Navigation.IsEquipmentWorkspace) return;
            var layout = _main.Layout;
            if (saved.Unit is { } unit) layout.ShowUnit(unit);
            else if (saved.Station is { } station) layout.ShowStation(station);
            else layout.ShowOverview();
            if (saved.Component is { } id) layout.Select(id, singleDevice: true);
            else layout.ClearSelectionCommand.Execute(null);
            layout.IsObliqueView = saved.View!.Oblique;
            RestoreView?.Invoke(saved.View, () => Current() && _main.Navigation.IsEquipmentWorkspace
                && layout.SelectedItem?.Id == saved.Component && layout.IsObliqueView == saved.View.Oblique);
        }
        _main.ShowToast(Text("PositionRestored"));
    }

    private static string Fingerprint(MachineProjectDocument project, string? sequence) =>
        Hash(JsonSerializer.Serialize(new
        {
            Layout = UnitBlueprintCloner.ActiveLayout(project),
            Devices = project.Devices.Select(device => new { device.Id, device.Kind, device.ChannelIds }),
            Axes = project.Axes.Select(axis => new { axis.Id, axis.Kind }),
            Sequence = sequence is null ? null : project.Sequences.FirstOrDefault(item => item.Id == sequence)
        }));

    private static bool Matches(MachineProjectDocument project, Position saved)
    {
        if (saved.Fingerprint != Fingerprint(project, saved.Sequence)) return false;
        if (saved.Workspace == "sequence")
            return saved.Sequence is { Length: > 0 } && saved.Step is { Length: > 0 }
                && project.Sequences.Where(sequence => sequence.Id == saved.Sequence).ToArray() is [var selected]
                && selected.Steps.Count(step => step.Id == saved.Step) == 1;
        return saved.Workspace == "equipment" && ValidView(saved.View)
            && (saved.Unit is null || project.Stations.SelectMany(station => station.Units).Count(unit => unit.Id == saved.Unit) == 1)
            && (saved.Station is null || project.Stations.Count(station => station.Id == saved.Station) == 1)
            && (saved.Component is null || UnitBlueprintCloner.ActiveLayout(project)?.Components.Count(part => part.Id == saved.Component) == 1);
    }

    private static bool ValidView(SceneViewBookmark? view) => view is { Zoom: > 0 }
        && double.IsFinite(view.Zoom + view.PanX + view.PanY) && (!view.Oblique || view.Distance > 0
            && double.IsFinite(view.Yaw + view.Pitch + view.Distance + view.TargetX + view.TargetY + view.TargetZ));

    private void Panels(string operation, string role)
    {
        var workspace = _main.Navigation.DockWorkspace;
        var key = $"machine.workspace.panels.v1.{workspace}.{role}";
        var prior = Read(key);
        var label = Text(role);
        bool Current() => _main.CanChangeWorkspaceMemory && workspace == _main.Navigation.DockWorkspace;
        if (operation == "save")
        {
            if (prior is not null && !Ask("ReplacePanels", "Save", null, label)) return;
            if (!Current() || CapturePanels?.Invoke(workspace) is not { Length: > 0 } layout)
            {
                _main.ShowToast(Text("PanelsInvalid"));
                return;
            }
            Write(key, layout, Text("PanelsSaved", label), panel: true);
        }
        else if (prior is null) _main.ShowToast(Text("PanelsMissing", label));
        else if (operation == "remove") Write(key, null, Text("PanelsForgotten", label), panel: true);
        else if (operation == "load")
        {
            // 예전 XML에는 행 간격이 없으므로 현재 사용자의 간격을 유지한다.
            var density = ParseDensity(Read(key + DensitySuffix));
            bool confirmed = density is { } spacing
                ? Ask("ApplyPanelsWithDensity", "Load", null, label, Text("Density." + spacing))
                : Ask("ApplyPanels", "Load", null, label);
            if (!confirmed || !Current()) return;
            if (RestorePanels?.Invoke(workspace, prior) != true) _main.ShowToast(Text("PanelsInvalid"));
            else if (density is { } saved && !SetDensity(saved)) _main.ShowToast(Text("DensityFailed"));
            else _main.ShowToast(Text("PanelsLoaded", label));
        }
    }

    private bool Ask(string message, string yes, string? no = null, params object[] args) =>
        Confirm?.Invoke(Text(message, args), Text(yes), no is null ? OpenVisionLanguageService.T("MessageBox.Cancel") : Text(no)) == true;

    private string? Read(string key) => _store.Read().ExtensionData?.GetValueOrDefault(key) is { ValueKind: JsonValueKind.String } item
        ? item.GetString() : null;

    private void Write(string key, string? value, string success, bool panel = false) =>
        _main.ShowToast(TryWrite(key, value, panel) ? success : Text("Failed"));

    private bool TryWrite(string key, string? value, bool panel = false)
    {
        // 패널 XML은 이전 버전도 읽을 수 있게 두고 같은 파일 쓰기에서 행 간격을 함께 저장한다.
        var density = value is null ? null : Density.ToString();
        _store.Update(current =>
        {
            var data = new Dictionary<string, JsonElement>(current.ExtensionData ?? []);
            if (value is null) data.Remove(key);
            else data[key] = JsonSerializer.SerializeToElement(value);
            if (panel)
            {
                if (density is null) data.Remove(key + DensitySuffix);
                else data[key + DensitySuffix] = JsonSerializer.SerializeToElement(density);
            }
            return current with { ExtensionData = data.Count == 0 ? null : data };
        });
        return Read(key) == value && (!panel || Read(key + DensitySuffix) == density);
    }

    private static string Text(string key, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Workspace.Memory." + key), args);
}
