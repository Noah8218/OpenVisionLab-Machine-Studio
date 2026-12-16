using System.Globalization;
using System.IO;
using System.Text.Json;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.Machine.Persistence.Projects;
using OpenVisionLab.Machine.Recipes;
using OpenVisionLab.Machine.Sequence.Extensions;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Layout;
using OpenVisionLab.Specimens;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal sealed record RecipeVersion(string Label, MachineProjectDocument Document);
internal sealed record RetentionChoice(int Count, string Label);
internal sealed record BackupRun(RunHistoryEntry Entry)
{
    public string Label => Entry.RunLabel + " · " + Entry.Outcome;
    public bool Selected { get; set; }
}

internal sealed class RecipeLibraryViewModel : ViewModelBase
{
    private readonly MainViewModel _main;
    private readonly ProjectDocumentStore _store = new();
    private readonly MachineProjectDocument _project;
    private RecipeVersion? _version;
    private ProductProfile? _profile;
    private RecipeStorage? _storage;
    private string _name = "", _status = "", _inventory = "", _transfer = "";
    private string? _reviewed;
    private bool _busy, _consent;
    private RetentionChoice? _retention;
    private FileInfo? _temporary;
    private string Protected => Path.Combine(AppContext.BaseDirectory, "Samples");
    private bool CanEdit => ReferenceEquals(_project, _main.CurrentProject) && _main.IsSceneEditable &&
        !_main.IsEditLockedByRun && !_main.HasActiveSimulationRun && !_main.SequenceEditor.HasPendingStepDraft;
    private bool CanApply => _reviewed is not null && Profile is not null && CanEdit;

    public RecipeLibraryViewModel(MainViewModel main)
    {
        _main = main;
        _project = main.CurrentProject;
        Versions = RevisionHistoryDialogViewModel.BuildRevisionItems(_project, main.RecipeRevisionNumber, main.RecipeEditRevisions)
            .Where(item => item.Snapshot is not null).Select(item => new RecipeVersion(item.Text, item.Snapshot!)).Reverse().ToList();
        Runs = main.RunHistory.Runs.Where(entry => entry.Record.RecipeId == _project.Id)
            .Select(entry => new BackupRun(entry) { Selected = entry == main.RunHistory.Selected }).ToArray();
        Retentions = [new(0, T("KeepAll")), new(10, "10"), new(20, "20"), new(50, "50")];
        _retention = Retentions.FirstOrDefault(item => item.Count == _main.Settings.RunHistoryKeep);
        _profile = Profiles.FirstOrDefault();
        Command = new AsyncRelayCommand(action => ActAsync((string)action!), action => !_busy && action switch
        {
            "Apply" => CanApply,
            "Retention" => Consent && Retention is not null,
            "Preserve" => Consent && Temporary is not null,
            "Save" or "Review" or "Verify" or "Baseline" or "Draft" => CanEdit,
            _ => true
        }, _ => Status = T("Error"));
        Version = Versions.FirstOrDefault();
    }

    internal Func<string?>? ChooseRecipe { get; set; }
    internal Func<string?>? ChooseBackup { get; set; }
    internal Func<string?>? SaveBackup { get; set; }
    internal Func<string?>? ChooseRestoreFolder { get; set; }
    internal bool Busy => _busy;
    public List<RecipeVersion> Versions { get; private set; }
    public IReadOnlyList<ProductProfile> Profiles => _project.ProductProfiles?.Where(p => !string.IsNullOrWhiteSpace(p?.Name)).ToList() ?? [];
    public IReadOnlyList<BackupRun> Runs { get; }
    public IReadOnlyList<RetentionChoice> Retentions { get; }
    public IReadOnlyList<FileInfo> TemporaryFiles => _storage?.Temporary.Where(item => DateTime.UtcNow - item.LastWriteTimeUtc >= TimeSpan.FromDays(7)).ToList() ?? [];
    public IReadOnlyList<RevisionChange> Changes { get; private set; } = [];
    public string Recipe => _main.RecipeTitleText + " · " + _main.ProjectRevisionText;
    public string Stage => RecipeQualification.Effective(_project) switch
    {
        { IsBaseline: true } => T("Baseline"),
        not null => T("Verified"),
        _ => T("Draft")
    };
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public string Inventory { get => _inventory; private set => SetProperty(ref _inventory, value); }
    public string Transfer { get => _transfer; private set => SetProperty(ref _transfer, value); }
    public RecipeVersion? Version
    {
        get => _version;
        set
        {
            if (!SetProperty(ref _version, value)) return;
            ResetReview();
            ShowChanges(value is null ? [] : RevisionChange.CompareLibrary(value.Document, _project));
        }
    }
    public string Name { get => _name; set { if (SetProperty(ref _name, value)) ResetReview(); } }
    public ProductProfile? Profile { get => _profile; set { if (SetProperty(ref _profile, value)) ResetReview(); } }
    public RetentionChoice? Retention { get => _retention; set { if (SetProperty(ref _retention, value)) Consent = false; } }
    public FileInfo? Temporary { get => _temporary; set { if (SetProperty(ref _temporary, value)) Consent = false; } }
    public bool Consent { get => _consent; set { if (SetProperty(ref _consent, value)) Command.RaiseCanExecuteChanged(); } }
    public AsyncRelayCommand Command { get; }

    private static string T(string key) => OpenVisionLanguageService.T("RecipeLib." + key);
    private static string F(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, T(key), args);

    private void ShowChanges(IReadOnlyList<RevisionChange> changes)
    {
        Changes = changes;
        OnPropertyChanged(nameof(Changes));
        Status = F("Differences", changes.Count);
    }

    private void ResetReview()
    {
        if (_reviewed is not null)
        {
            _reviewed = null;
            ShowChanges(Version is null ? [] : RevisionChange.CompareLibrary(Version.Document, _project));
        }
        Command.RaiseCanExecuteChanged();
    }

    internal async Task ActAsync(string action)
    {
        if (_busy) return;
        _busy = true;
        Command.RaiseCanExecuteChanged();
        string? path = _main.CurrentProjectPath;
        try
        {
            if (action != "Apply") ResetReview();
            switch (action)
            {
                case "Compare":
                    if (ChooseRecipe?.Invoke() is not { } file) return;
                    var other = await new ProjectDocumentFileStore().LoadAsync(file);
                    var entry = new RecipeVersion(Path.GetFileName(file), other);
                    Versions = [entry, .. Versions];
                    OnPropertyChanged(nameof(Versions));
                    Version = entry;
                    break;
                case "Save" when CanEdit:
                    if (string.IsNullOrWhiteSpace(Name) || Profiles.Any(profile => string.Equals(profile.Name, Name.Trim(), StringComparison.OrdinalIgnoreCase)))
                    { Status = T("UniqueName"); return; }
                    var saved = ProductProfile.Capture(_project, Name.Trim());
                    (_project.ProductProfiles ??= []).Add(saved);
                    _main.MarkProjectChanged(false);
                    OnPropertyChanged(nameof(Profiles));
                    Profile = saved;
                    Status = F("Saved", saved.Name, saved.Sizes.Count, saved.Positions.Count, saved.Steps.Count, saved.Cameras.Count);
                    break;
                case "Review" when CanEdit:
                    if (Profile is not { } selected) { Status = T("PickProfile"); return; }
                    var source = _store.Serialize(_project);
                    var candidate = _store.Load(source);
                    if (!selected.TryApply(candidate)) { Status = T("Incompatible"); return; }
                    await Task.Run(() => MainViewModel.BuildRuntimeConfiguration(candidate, path));
                    if (Profile != selected || source != _store.Serialize(_project)) { Status = T("Stale"); return; }
                    ShowChanges(RevisionChange.CompareLibrary(_project, candidate));
                    _reviewed = Changes.Count > 0 ? source : null;
                    Status = F("ReviewCount", selected.Name, Changes.Count);
                    break;
                case "Apply" when CanApply:
                    if (_reviewed != _store.Serialize(_project)) { ResetReview(); Status = T("Stale"); return; }
                    var profile = Profile!;
                    var applied = false;
                    if (!_main._layoutAuthoring.TryApplyStationChangeWithoutGeneration(() => applied = profile.TryApply(_project)) || !applied)
                    { Status = T("Incompatible"); return; }
                    ResetReview();
                    Status = T("Applied");
                    break;
                case "Verify" when CanEdit:
                    var match = Runs.Where(run => run.Selected).ToArray();
                    var fingerprint = RecipeQualification.FingerprintOf(_project);
                    if (match.Length != 1 || match[0].Entry.Record.Outcome != "Completed" || match[0].Entry.AppliedRecipe is not { } executed ||
                        RecipeQualification.FingerprintOf(executed) != fingerprint) { Status = T("RunNeeded"); return; }
                    if (!await InspectAsync(path) || !CanEdit || RecipeQualification.FingerprintOf(_project) != fingerprint) return;
                    SetStage(new(fingerprint, match[0].Entry.Record.Id, DateTimeOffset.UtcNow, false));
                    break;
                case "Baseline" when CanEdit:
                    if (RecipeQualification.Effective(_project) is not { } verified) { Status = T("VerifyFirst"); return; }
                    SetStage(verified with { IsBaseline = true });
                    break;
                case "Draft" when CanEdit:
                    SetStage(null);
                    break;
                case "Inspect":
                    await InspectAsync(path);
                    break;
                case "Storage":
                    Consent = false;
                    Temporary = null;
                    var copy = _store.Load(_store.Serialize(_project));
                    _storage = await Task.Run(() => RecipeStorage.ReadAsync(copy, path, MainViewModel.GetRunHistoryDirectory()));
                    Inventory = F("Inventory", _storage.RecordCount, _storage.Records, _storage.AssetCount, _storage.Assets,
                        _storage.Temporary.Count, _storage.Temporary.Sum(f => f.Length));
                    OnPropertyChanged(nameof(TemporaryFiles));
                    Status = T("Measured");
                    break;
                case "Retention" when Consent && Retention is not null:
                    _main.Settings.SetRunHistoryKeep(Retention.Count);
                    Consent = false;
                    Status = F("RetentionApplied", Retention.Label);
                    break;
                case "Preserve" when Consent && Temporary is not null && _storage is not null:
                    Consent = false;
                    var preserved = _storage.ArchiveTemporary(Temporary);
                    _storage = null;
                    Temporary = null;
                    Inventory = "";
                    OnPropertyChanged(nameof(TemporaryFiles));
                    Status = F("Preserved", preserved);
                    break;
                case "Backup":
                    if (SaveBackup?.Invoke() is not { } backup) return;
                    var records = Runs.Where(r => r.Selected).Select(r => r.Entry.Record).ToList();
                    var snapshot = _store.Load(_store.Serialize(_project));
                    await Task.Run(() => RecipePackage.ExportWithRunsAsync(snapshot, path, backup, records, Protected));
                    Status = F("BackedUp", records.Count, backup);
                    break;
                case "Restore":
                    if (ChooseBackup?.Invoke() is not { } package || ChooseRestoreFolder?.Invoke() is not { } folder) return;
                    using (var prepared = await RecipePackage.PrepareImportAsync(package, folder, Protected))
                    {
                        var restored = prepared.Publish();
                        Status = F("Restored", restored);
                    }
                    break;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or ProjectDocumentLoadException or UnauthorizedAccessException or ArgumentException)
        {
            Status = T(action is "Restore" or "Backup" ? "PackageError" : action is "Review" or "Apply" ? "Incompatible" : "Error");
        }
        finally
        {
            _busy = false;
            OnPropertyChanged(nameof(Stage));
            OnPropertyChanged(nameof(Recipe));
            Command.RaiseCanExecuteChanged();
        }
    }

    private void SetStage(RecipeQualification? qualification)
    {
        _project.Qualification = qualification;
        _main.MarkProjectChanged(false);
        Status = F("StageSet", Stage);
    }

    private async Task<bool> InspectAsync(string? path)
    {
        var copy = _store.Load(_store.Serialize(_project));
        var issues = new List<string>();
        var checks = new List<string>();
        if (AcquisitionRuntime.RequiresModule(copy)) issues.Add(T("Acquisition"));
        if (DeviceRuntimes.RequiresTransferModule(copy)) issues.Add(T("TransferModule"));
        if (SequenceStepHandlers.RequiresWaitExtension(copy)) issues.Add(T("WaitModule"));
        if (copy.ModuleExtensions?.Keys.Any(key => MachineModules.Current.Loaded.All(m => m.Id != key)) == true) issues.Add(T("Extensions"));
        checks.Add(F("Modules", MachineModules.Current.Loaded.Count));
        var samples = IndustrialSampleRequirement.Capture(copy);
        if (copy.Devices.Any(device => device.Camera?.Generator is not null))
        {
            if ((await _main.FindImageInputItemsAsync()).Count > 0) issues.Add(T("Generator"));
            checks.Add(T("External"));
        }
        try
        {
            if (samples.Length > 0 && await Task.Run(() => IndustrialSampleRequirement.CheckFolder(new SpecimenCatalog(IndustrialSampleLibrary.Root), samples)) is not null)
                issues.Add(T("SamplesMissing"));
            else checks.Add(F("Samples", samples.Length));
            var assets = await Task.Run(() => RecipePackage.InspectAssetsAsync(copy, path));
            checks.Add(F("Assets", assets.Count, assets.Values.Sum(file => file.Length)));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            issues.Add(T("AssetError"));
        }
        try { await Task.Run(() => MainViewModel.BuildRuntimeConfiguration(copy, path)); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or ArgumentException)
        {
            issues.Add(T("ModelError"));
        }
        Transfer = string.Join(Environment.NewLine, checks.Concat(issues));
        Status = T(issues.Count == 0 ? "Checked" : "CheckFailed");
        return issues.Count == 0;
    }
}
