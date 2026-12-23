using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.History;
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
internal sealed class RecipeSettingChoice(string group, Action changed) : ViewModelBase
{
    private bool _selected;
    public string Group => group;
    public string Label => OpenVisionLanguageService.T("RecipeLib.Copy" + group);
    public bool Selected { get => _selected; set { if (SetProperty(ref _selected, value)) changed(); } }
}

internal sealed record BackupRun(RunHistoryEntry Entry)
{
    public string Label => Entry.RunLabel + " · " + Entry.Outcome;
    public bool Selected { get; set; }
}

internal sealed class RecipeDifferenceChoice(ProfileDifference difference, bool selected, Action changed) : ViewModelBase
{
    private bool _selected = selected && difference.CanSelect;
    internal ProfileDifference Difference { get; } = difference;
    public RevisionChange Change => Difference.Change;
    public bool CanSelect => Difference.CanSelect;
    public bool Selected
    {
        get => _selected;
        set { if (CanSelect && SetProperty(ref _selected, value)) changed(); }
    }
}

internal sealed class RecipeLibraryViewModel : ViewModelBase
{
    private sealed record SelectionReview(string Evidence, long ProjectRevision, ProductProfile Settings, string ApplyAction);

    private readonly MainViewModel _main;
    private readonly ProjectDocumentStore _store = new();
    private readonly MachineProjectDocument _project;
    private RecipeQualification? _checkedQualification;
    private RecipeVersion? _version;
    private ProductProfile? _profile;
    private ProductProfile? _otherProfile;
    private RecipeStorage? _storage;
    private string _name = "", _status = "", _inventory = "", _transfer = "", _pairSummary = "";
    private string? _reviewed;
    private ProductProfile? _reviewedSettings;
    private string? _reviewedAction;
    private SelectionReview? _selection;
    private string _selectionSummary = "";
    private int _reviewRevision;
    private bool _busy, _consent;
    private CancellationTokenSource? _sampleCheck;
    private RetentionChoice? _retention;
    private FileInfo? _temporary;
    private string Protected => Path.Combine(AppContext.BaseDirectory, "Samples");
    private bool CanEdit => ReferenceEquals(_project, _main.CurrentProject) && _main.IsSceneEditable &&
        !_main.IsEditLockedByRun && !_main.HasActiveSimulationRun && !_main.SequenceEditor.HasPendingStepDraft;
    private bool CanApply => _reviewed is not null && _reviewedSettings is not null && CanEdit;
    private bool CanImport => Version is not null && CopyGroups.Any(group => group.Selected) && CanEdit && !_main.HasPendingPropertyInput;
    private bool CanCompareProfiles => ReferenceEquals(_project, _main.CurrentProject) && !ReferenceEquals(Profile, OtherProfile) &&
        HasProfile(Profile) && HasProfile(OtherProfile);
    private bool CanReviewSelected => _selection is not null && CanEdit && DifferenceChoices.Any(choice => choice.Selected);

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
        CopyGroups = new[] { "Sizes", "Teaching", "Motion", "Steps", "Cameras", "Cylinders", "Conveyors", "Sensors" }
            .Select(group => new RecipeSettingChoice(group, ResetReview)).ToArray();
        Command = new AsyncRelayCommand(action => ActAsync((string)action!), action => !_busy && action switch
        {
            "Apply" or "ApplySelected" => CanApply && Equals(_reviewedAction, action),
            "CopyReview" => CanImport,
            "CopyApply" => CanImport && CanApply && _reviewedAction == "CopyApply",
            "CompareProfiles" => CanCompareProfiles,
            "ReviewSelected" => CanReviewSelected,
            "CancelSelection" => _selection is not null,
            "Retention" => Consent && Retention is not null,
            "Preserve" => Consent && Temporary is not null,
            "Save" or "Review" or "Verify" or "Baseline" or "Draft" => CanEdit,
            _ => true
        }, _ => Status = T("Error"));
        CancelSampleCheck = new RelayCommand(_ => _sampleCheck?.Cancel(), _ => CheckingSamples);
        RandomSectors = IndustrialSampleRequirement.Capture(_project)
            .Where(item => SpecimenCatalog.TryParseRandom(item.Key, out _)).Select(item => item.Key)
            .Distinct(StringComparer.Ordinal).Select(key => new KeyValuePair<string, string>(key, IndustrialSamplePickerViewModel.FormatSelection(key))).ToArray();
        SelectedSector = RandomSectors.FirstOrDefault().Key;
        Version = Versions.FirstOrDefault();
        QualificationCheck = RecipeQualification.Effective(_project) is { } verified
            ? CheckQualificationAsync(verified) : Task.CompletedTask;
        PropertyChangedEventManager.AddHandler(main, OnProjectRevisionChanged, nameof(MainViewModel.ProjectRevisionText));
    }

    internal Task QualificationCheck { get; }
    internal Func<string?>? ChooseRecipe { get; set; }
    internal Func<string?>? ChooseBackup { get; set; }
    internal Func<string?>? SaveBackup { get; set; }
    internal Func<string?>? ChooseRestoreFolder { get; set; }
    internal bool Busy => _busy;
    public List<RecipeVersion> Versions { get; private set; }
    public IReadOnlyList<RecipeSettingChoice> CopyGroups { get; }
    public IReadOnlyList<ProductProfile> Profiles => _project.ProductProfiles?.Where(p => !string.IsNullOrWhiteSpace(p?.Name)).ToList() ?? [];
    public IReadOnlyList<BackupRun> Runs { get; }
    public IReadOnlyList<RetentionChoice> Retentions { get; }
    public IReadOnlyList<FileInfo> TemporaryFiles => _storage?.Temporary.Where(item => DateTime.UtcNow - item.LastWriteTimeUtc >= TimeSpan.FromDays(7)).ToList() ?? [];
    public IReadOnlyList<RevisionChange> Changes { get; private set; } = [];
    public IReadOnlyList<RecipeDifferenceChoice> DifferenceChoices { get; private set; } = [];
    public IReadOnlyList<RevisionChange> SelectedChanges { get; private set; } = [];
    public bool IsPairSelection => _selection?.ApplyAction == "ApplySelected";
    public string Recipe => _main.RecipeTitleText + " · " + _main.ProjectRevisionText;
    public string Stage => _checkedQualification is null || !ReferenceEquals(_checkedQualification, RecipeQualification.Effective(_project))
        ? T("Draft") : _checkedQualification.IsBaseline ? T("Baseline") : T("Verified");
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public string PairSummary { get => _pairSummary; private set => SetProperty(ref _pairSummary, value); }
    public string SelectionSummary { get => _selectionSummary; private set => SetProperty(ref _selectionSummary, value); }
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
    public ProductProfile? OtherProfile { get => _otherProfile; set { if (SetProperty(ref _otherProfile, value)) ResetReview(); } }
    public RetentionChoice? Retention { get => _retention; set { if (SetProperty(ref _retention, value)) Consent = false; } }
    public FileInfo? Temporary { get => _temporary; set { if (SetProperty(ref _temporary, value)) Consent = false; } }
    public bool Consent { get => _consent; set { if (SetProperty(ref _consent, value)) Command.RaiseCanExecuteChanged(); } }
    public AsyncRelayCommand Command { get; }
    public RelayCommand CancelSampleCheck { get; }
    public IReadOnlyList<KeyValuePair<string, string>> RandomSectors { get; }
    public string? SelectedSector { get; set; }
    public bool CheckingSamples => _sampleCheck is not null;

    private static string T(string key) => OpenVisionLanguageService.T("RecipeLib." + key);
    private static string F(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, T(key), args);

    private void ShowChanges(IReadOnlyList<RevisionChange> changes, string pairSummary = "")
    {
        Changes = changes;
        OnPropertyChanged(nameof(Changes));
        PairSummary = pairSummary;
        Status = pairSummary.Length == 0 ? F("Differences", changes.Count) : "";
    }

    private void ResetReview()
    {
        bool restoreVersion = _reviewed is not null || _selection is not null || PairSummary.Length > 0;
        _selection = null;
        DifferenceChoices = [];
        OnPropertyChanged(nameof(DifferenceChoices));
        OnPropertyChanged(nameof(IsPairSelection));
        ClearApplyReview();
        if (restoreVersion) ShowChanges(Version is null ? [] : RevisionChange.CompareLibrary(Version.Document, _project));
        Command.RaiseCanExecuteChanged();
    }

    private void ClearApplyReview()
    {
        _reviewRevision++;
        _reviewed = null;
        _reviewedSettings = null;
        _reviewedAction = null;
        SelectedChanges = [];
        OnPropertyChanged(nameof(SelectedChanges));
        SelectionSummary = "";
    }

    private void OfferSelection(string evidence, ProductProfile settings, string applyAction,
        IEnumerable<ProfileDifference> differences, bool selectByDefault)
    {
        var selection = new SelectionReview(evidence, _main.RecipeRevisionNumber, settings, applyAction);
        DifferenceChoices = differences.Select(difference => new RecipeDifferenceChoice(difference, selectByDefault, () =>
        {
            if (!ReferenceEquals(_selection, selection)) return;
            ClearApplyReview();
            Status = T("SelectionPending");
            Command.RaiseCanExecuteChanged();
        })).ToArray();
        _selection = DifferenceChoices.Count == 0 ? null : selection;
        OnPropertyChanged(nameof(DifferenceChoices));
        OnPropertyChanged(nameof(IsPairSelection));
        Command.RaiseCanExecuteChanged();
    }

    private bool HasProfile(ProductProfile? profile) => !string.IsNullOrWhiteSpace(profile?.Name) &&
        _project.ProductProfiles?.Any(item => ReferenceEquals(item, profile)) == true;

    private void OnProjectRevisionChanged(object? sender, PropertyChangedEventArgs e)
    {
        bool profileRemoved = Profile is not null && !HasProfile(Profile);
        bool otherRemoved = OtherProfile is not null && !HasProfile(OtherProfile);
        bool selectionStale = _selection is { } selection && selection.ProjectRevision != _main.RecipeRevisionNumber;
        if (!profileRemoved && !otherRemoved && !selectionStale && ReferenceEquals(_project, _main.CurrentProject)) return;
        if (profileRemoved) Profile = null;
        if (otherRemoved) OtherProfile = null;
        ResetReview();
        if (profileRemoved || otherRemoved) OnPropertyChanged(nameof(Profiles));
    }

    private bool ReportIssues(params ProductProfile[] profiles)
    {
        var messages = new List<string>();
        foreach (var profile in profiles)
        {
            var issues = profile.Validate(_project);
            if (issues.Count == 0) continue;
            messages.Add(F("Preflight", profile.Name, issues.Count));
            foreach (var issue in issues)
            {
                string label = issue.Group switch
                {
                    "Teaching" => $"{ScreenNames.AxisName(_project, issue.Owner)} · {issue.Item}",
                    "Motion" => ScreenNames.AxisName(_project, issue.Owner),
                    "Steps" => $"{ScreenNames.Sequence(_project, issue.Owner)} · {ScreenNames.Step(_project, issue.Owner, issue.Item)}",
                    "Sizes" => _project.Layouts.FirstOrDefault(layout => layout.Id == issue.Owner)?.Components
                        .FirstOrDefault(part => part.Id == issue.Item)?.Name ?? T("Unregistered"),
                    _ => ScreenNames.Device(_project, issue.Item)
                };
                messages.Add($"• {T("Copy" + issue.Group)} · {label} — {T("Issue" + issue.Reason)}");
            }
        }
        if (messages.Count == 0) return false;
        Status = string.Join(Environment.NewLine, messages);
        return true;
    }

    private void CompareProfiles(ProductProfile profile, ProductProfile other)
    {
        string snapshot = _store.Serialize(_project);
        if (ReportIssues(profile, other))
        {
            var invalid = profile.Validate(_project).Count > 0 ? profile : other;
            var report = Status;
            ShowChanges([], F("PairInvalid", invalid.Name));
            Status = report;
            return;
        }

        var differences = ProfileDifference.Compare(_project, profile, other);
        ShowChanges(differences.Select(difference => difference.Change).ToArray(), F("PairCount", profile.Name, other.Name, differences.Count));
        OfferSelection(snapshot, other, "ApplySelected", differences, selectByDefault: false);
    }

    private async Task ReviewSelectedAsync(string? path)
    {
        var selection = _selection!;
        ClearApplyReview();
        if (selection.Evidence != _store.Serialize(_project))
        {
            ResetReview();
            Status = T("Stale");
            return;
        }

        int revision = _reviewRevision;
        var settings = ProfileDifference.Select(selection.Settings, DifferenceChoices.Where(choice => choice.Selected)
            .Select(choice => choice.Difference));
        var candidate = _store.Load(selection.Evidence);
        if (ReportIssues(settings)) return;
        if (!settings.TryApply(candidate)) { Status = T("Incompatible"); return; }
        await Task.Run(() => MainViewModel.BuildRuntimeConfiguration(candidate, path));
        if (_reviewRevision != revision || !CanEdit || selection.Evidence != _store.Serialize(_project)) { Status = T("Stale"); return; }

        SelectedChanges = ProfileDifference.Compare(_project, ProductProfile.Capture(_project, settings.Name),
                ProductProfile.Capture(candidate, settings.Name))
            .Where(difference => difference.CanSelect).Select(difference => difference.Change).ToArray();
        OnPropertyChanged(nameof(SelectedChanges));
        SelectionSummary = F("ReviewCount", settings.Name, SelectedChanges.Count);
        Status = "";
        RememberApplyReview(selection.Evidence, settings, selection.ApplyAction, SelectedChanges.Count);
    }

    private void RememberApplyReview(string evidence, ProductProfile settings, string applyAction, int changeCount)
    {
        if (changeCount == 0) return;
        _reviewed = evidence;
        _reviewedSettings = settings;
        _reviewedAction = applyAction;
    }

    private ProductProfile? SelectedSettings(RecipeVersion version)
    {
        var settings = ProductProfile.Capture(version.Document, version.Label);
        bool Include(string name) => CopyGroups.Any(group => group.Group == name && group.Selected);
        return settings with
        {
            Sizes = Include("Sizes") ? settings.Sizes : [],
            Positions = Include("Teaching") ? settings.Positions : [],
            Motion = Include("Motion") ? settings.Motion : [],
            Steps = Include("Steps") ? settings.Steps : [],
            Cameras = Include("Cameras") ? settings.Cameras : [],
            Cylinders = Include("Cylinders") ? settings.Cylinders : [],
            Conveyors = Include("Conveyors") ? settings.Conveyors : null,
            Sensors = Include("Sensors") ? settings.Sensors : null
        };
    }

    internal async Task ActAsync(string action)
    {
        if (_busy) return;
        _busy = true;
        Command.RaiseCanExecuteChanged();
        string? path = _main.CurrentProjectPath;
        try
        {
            await QualificationCheck;
            if (action is not ("Apply" or "CopyApply" or "ApplySelected" or "ReviewSelected")) ResetReview();
            switch (action)
            {
                case "ReviewSelected" when CanReviewSelected:
                    await ReviewSelectedAsync(path);
                    break;
                case "CancelSelection":
                    Status = "";
                    break;
                case "CompareProfiles" when CanCompareProfiles:
                    CompareProfiles(Profile!, OtherProfile!);
                    break;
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
                case "CopyReview" when CanImport:
                    bool importing = action == "CopyReview";
                    var selected = importing ? SelectedSettings(Version!) : Profile;
                    if (selected is null) { Status = T(importing ? "CopyMismatch" : "PickProfile"); return; }
                    int revision = _reviewRevision;
                    var source = _store.Serialize(_project);
                    var candidate = _store.Load(source);
                    if (ReportIssues(selected)) return;
                    if (!selected.TryApply(candidate)) { Status = T(importing ? "CopyMismatch" : "Incompatible"); return; }
                    await Task.Run(() => MainViewModel.BuildRuntimeConfiguration(candidate, path));
                    if (_reviewRevision != revision || !CanEdit || source != _store.Serialize(_project)) { Status = T("Stale"); return; }
                    var differences = ProfileDifference.Compare(_project, ProductProfile.Capture(_project, selected.Name),
                        ProductProfile.Capture(candidate, selected.Name));
                    string applyAction = importing ? "CopyApply" : "Apply";
                    ShowChanges(differences.Select(item => item.Change).ToArray());
                    OfferSelection(source, selected, applyAction, differences, selectByDefault: true);
                    RememberApplyReview(source, selected, applyAction, Changes.Count);
                    Status = importing && Changes.Count == 0 ? T("CopyEmpty") : F("ReviewCount", selected.Name, Changes.Count);
                    break;
                case "Apply" or "CopyApply" or "ApplySelected" when CanApply && _reviewedAction == action &&
                    (action != "CopyApply" || CanImport):
                    if (_reviewed != _store.Serialize(_project)) { ResetReview(); Status = T("Stale"); return; }
                    var profile = _reviewedSettings!;
                    if (ReportIssues(profile)) { ClearApplyReview(); return; }
                    var applied = false;
                    if (!_main._layoutAuthoring.TryApplyStationChangeWithoutGeneration(
                            () => applied = profile.TryApply(_project), T(action)) || !applied)
                    { Status = T(action == "CopyApply" ? "CopyMismatch" : "Incompatible"); return; }
                    ResetReview();
                    Status = T(action == "CopyApply" ? "CopyApplied" : action == "ApplySelected" ? "SelectedApplied" : "Applied");
                    break;
                case "Verify" when CanEdit:
                    var match = Runs.Where(run => run.Selected).ToArray();
                    var fingerprint = RecipeQualification.FingerprintOf(_project);
                    if (match.Length != 1 || match[0].Entry.Record.Outcome != "Completed" || match[0].Entry.AppliedRecipe is not { } executed ||
                        RecipeQualification.FingerprintOf(executed) != fingerprint) { Status = T("RunNeeded"); return; }
                    var run = match[0].Entry.Record;
                    if (await InspectAsync(path, run) is not { } approval || !CanEdit) return;
                    if (Runs.Count(item => item.Selected) != 1 || !match[0].Selected || !ReferenceEquals(match[0].Entry.Record, run))
                    { Status = T("RunNeeded"); return; }
                    SetStage(approval);
                    break;
                case "Baseline" when CanEdit:
                    if (RecipeQualification.Effective(_project) is not { } verified) { Status = T("VerifyFirst"); return; }
                    if (!await CheckQualificationAsync(verified) || !CanEdit) return;
                    SetStage(verified with { IsBaseline = true });
                    break;
                case "Draft" when CanEdit:
                    SetStage(null);
                    break;
                case "Samples":
                    await CheckSamplesAsync();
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
                    Status = F("BackedUp", records.Count, backup) + TransferWarnings(RecipeTransferRequirements.From(snapshot));
                    break;
                case "Restore":
                    if (ChooseBackup?.Invoke() is not { } package || ChooseRestoreFolder?.Invoke() is not { } folder) return;
                    using (var prepared = await RecipePackage.PrepareImportAsync(package, folder, Protected))
                    {
                        var restored = prepared.Publish();
                        Status = F("Restored", restored) + TransferWarnings(prepared.Requirements);
                    }
                    break;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or ProjectDocumentLoadException or UnauthorizedAccessException or ArgumentException)
        {
            Status = T(action is "Restore" or "Backup" ? "PackageError" : action is "CopyReview" or "CopyApply" ? "CopyMismatch"
                : action is "Review" or "Apply" or "ReviewSelected" or "ApplySelected" ? "Incompatible" : "Error");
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
        _checkedQualification = qualification;
        _project.Qualification = qualification;
        _main.MarkProjectChanged(false);
        Status = F("StageSet", Stage);
    }

    private async Task<bool> CheckQualificationAsync(RecipeQualification verified)
    {
        if (!_project.Devices.Any(device => device.Camera?.SingleImageSource is not null))
        {
            _checkedQualification = verified;
            return true;
        }
        var path = _main.CurrentProjectPath;
        var copy = _store.Load(_store.Serialize(_project));
        var images = await Task.Run(() => RecipePackage.InspectSingleImagesAsync(copy, path));
        if (!ReferenceEquals(_main.CurrentProject, _project) || _main.CurrentProjectPath != path ||
            !ReferenceEquals(RecipeQualification.Effective(_project), verified)) return false;
        var issue = ImageIssue(images, verified, null);
        _checkedQualification = issue is null ? verified : null;
        if (issue is not null) Status = issue;
        OnPropertyChanged(nameof(Stage));
        return issue is null;
    }

    private string? ImageIssue(IReadOnlyDictionary<string, (string RelativePath, string Hash)> images,
        RecipeQualification? verified, MachineRunRecord? run)
    {
        foreach (var device in _project.Devices)
        {
            if (device.Camera?.SingleImageSource is null) continue;
            if (!images.TryGetValue(device.Id, out var image)) return F("ImageMissing", ScreenNames.Device(_project, device.Id));
            if (run is not null ? !RecipeQualification.MatchesCapture(run, device.Id, image.RelativePath, image.Hash) :
                verified is not null && !string.Equals(verified.SingleImageHashes?.GetValueOrDefault(device.Id), image.Hash, StringComparison.OrdinalIgnoreCase))
                return F("ImageChanged", ScreenNames.Device(_project, device.Id));
        }
        return null;
    }

    private async Task CheckSamplesAsync()
    {
        var key = SelectedSector;
        if (!SpecimenCatalog.TryParseRandom(key, out var sector)) return;
        var samples = IndustrialSampleRequirement.Capture(_project);
        var root = IndustrialSampleLibrary.Root;
        using var check = new CancellationTokenSource();
        _sampleCheck = check;
        NotifyCheck();
        Transfer = string.Empty;
        Status = IndustrialSamplePickerViewModel.FormatSelection(key);
        try
        {
            var progress = new Progress<(int Checked, int Total)>(item =>
            {
                if (ReferenceEquals(_sampleCheck, check)) Status = F("SampleProgress", item.Checked, item.Total);
            });
            var result = await Task.Run(() => IndustrialSampleRequirement.CheckRandomSector(
                new SpecimenCatalog(root), samples, sector, check.Token, progress), check.Token);
            check.Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_main.CurrentProject, _project) || root != IndustrialSampleLibrary.Root ||
                !samples.SequenceEqual(IndustrialSampleRequirement.Capture(_project)) || key != SelectedSector)
            {
                Status = T("Stale");
                return;
            }
            Status = result.Checked == 0 && result.Issues.Count == 0 ? T("Stale")
                : F("SampleResults", result.Checked, result.Issues.Count);
            Transfer = string.Join(Environment.NewLine, result.Issues.Select(issue =>
                $"{ScreenNames.Device(_project, issue.CameraId)} · {IndustrialSamplePickerViewModel.FormatSelection(issue.Key)} · " +
                RuntimeDefinitionRejectionText.Reason(_project, new(issue.Code, issue.CameraId, string.Empty))));
        }
        catch (OperationCanceledException) when (check.IsCancellationRequested) { Status = T("SampleCancelled"); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        { Status = T("PackSamples"); }
        finally
        {
            _sampleCheck = null;
            NotifyCheck();
        }

        void NotifyCheck()
        {
            OnPropertyChanged(nameof(CheckingSamples));
            CancelSampleCheck.RaiseCanExecuteChanged();
        }
    }

    public string PackageHint => TransferRequirements(_project);

    internal static string TransferRequirements(MachineProjectDocument recipe) =>
        T("PackContents") + TransferWarnings(RecipeTransferRequirements.From(recipe));

    private static string TransferWarnings(RecipeTransferRequirements requirements)
    {
        string warnings = string.Empty;
        if (requirements.ExternalInspection) warnings += Environment.NewLine + T("PackExternal");
        if (requirements.IndustrialSamples) warnings += Environment.NewLine + T("PackSamples");
        if (requirements.Generator) warnings += Environment.NewLine + T("External");
        return warnings;
    }

    private async Task<RecipeQualification?> InspectAsync(string? path, MachineRunRecord? run = null)
    {
        var copy = _store.Load(_store.Serialize(_project));
        var fingerprint = RecipeQualification.FingerprintOf(_project);
        var original = _project.Qualification;
        IReadOnlyDictionary<string, (long Length, string Hash)>? assets = null;
        var issues = new List<string>();
        var checks = new List<string>();
        if (AcquisitionRuntime.RequiresExternalInspection(copy) && !AcquisitionRuntime.ExternalInspectionAvailable)
            issues.Add(OpenVisionLanguageService.T("RunCheck.ExternalInspectionModuleRequired"));
        else if (AcquisitionRuntime.RequiresModule(copy)) issues.Add(T("Acquisition"));
        checks.Add(TransferRequirements(copy));
        if (DeviceRuntimes.RequiresTransferModule(copy)) issues.Add(T("TransferModule"));
        if (SequenceStepHandlers.RequiresWaitExtension(copy)) issues.Add(T("WaitModule"));
        if (copy.ModuleExtensions?.Keys.Any(key => MachineModules.Current.Loaded.All(m => m.Id != key)) == true) issues.Add(T("Extensions"));
        checks.Add(F("Modules", MachineModules.Current.Loaded.Count));
        var samples = IndustrialSampleRequirement.Capture(copy);
        if (copy.Devices.Any(device => device.Camera?.Generator is not null))
        {
            if ((await _main.FindImageInputItemsAsync()).Count > 0) issues.Add(T("Generator"));
        }
        try
        {
            if (samples.Length > 0 && await Task.Run(() => IndustrialSampleRequirement.CheckFolder(
                    new SpecimenCatalog(IndustrialSampleLibrary.Root), samples)) is { } sampleIssue)
                issues.Add(RuntimeDefinitionRejectionText.Reason(copy, sampleIssue));
            else checks.Add(F("Samples", samples.Length));
            assets = await Task.Run(() => RecipePackage.InspectAssetsAsync(copy, path));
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
        var images = await Task.Run(() => RecipePackage.InspectSingleImagesAsync(copy, path, assets));
        if (!ReferenceEquals(_main.CurrentProject, _project) || _main.CurrentProjectPath != path ||
            !ReferenceEquals(original, _project.Qualification) || RecipeQualification.FingerprintOf(_project) != fingerprint)
        { Status = T("Stale"); return null; }
        var verified = original?.Fingerprint == fingerprint ? original : null;
        var currentIssue = ImageIssue(images, verified, null);
        _checkedQualification = currentIssue is null ? verified : null;
        var issue = run is null ? currentIssue : ImageIssue(images, null, run);
        if (issue is not null) issues.Add(issue);
        Transfer = string.Join(Environment.NewLine, checks.Concat(issues));
        Status = issue ?? T(issues.Count == 0 ? "Checked" : "CheckFailed");
        if (issues.Count > 0 || run is null) return null;
        return new RecipeQualification(fingerprint, run.Id, DateTimeOffset.UtcNow, false)
        {
            SingleImageHashes = images.Count == 0 ? null : images.ToDictionary(pair => pair.Key, pair => pair.Value.Hash)
        };
    }
}
