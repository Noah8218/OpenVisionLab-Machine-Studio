using System.Globalization;
using System.IO;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using OpenVisionLab;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.MachineStudio.Extensibility;
using OpenVisionLab.Specimens;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal sealed class IndustrialSamplePickerViewModel : ViewModelBase, IDisposable
{
    private const string Prefix = "Camera.Industry.";
    private const int PageSize = 20;
    private static readonly string[] IndustryIds =
    [
        "semiconductor", "automotive", "electronics", "display", "food", "battery", "components", "household", "electrical", "textile"
    ];

    private string? _currentKey;
    private string? _unsavedKey;
    private string? _expectedFingerprint;
    private SpecimenCatalog? _catalog;
    private string? _candidateFolder;
    private bool _useDefaultFolder;
    private bool _folderChanged;
    private readonly bool _heightMap;
    private readonly IReadOnlyList<IndustrialSampleRequirement> _otherCameras;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _pageWorker = new(1);
    private readonly SemaphoreSlim _selectionWorker = new(1);
    private CancellationTokenSource? _pageWork;
    private CancellationTokenSource? _selectionWork;
    private IndustryOption? _industry;
    private SampleOption? _selectedSample;
    private SampleOption? _singleSelection;
    private int _page;
    private string _numberText = string.Empty;
    private string _statusKey = "LoadingLibrary";
    private BitmapSource? _preview;
    private Model3D? _surface;
    private bool _showSurface;
    private bool _isRandomMode;
    private bool? _measured;
    private bool _canApply;
    private bool _catalogLoading;

    internal IndustrialSamplePickerViewModel(string? currentKey, bool heightMap, string? expectedFingerprint,
        IReadOnlyList<IndustrialSampleRequirement> otherCameras)
    {
        _currentKey = currentKey;
        _expectedFingerprint = expectedFingerprint;
        _otherCameras = otherCameras;
        ChooseFolderCommand = new AsyncRelayCommand(_ => ChooseFolder?.Invoke() is { } path
            ? ChangeFolderAsync(path) : Task.CompletedTask, _ => !_catalogLoading && ChooseFolder is not null);
        DefaultFolderCommand = new AsyncRelayCommand(_ => ChangeFolderAsync(null), _ => !_catalogLoading);
        _heightMap = heightMap;
        _showSurface = heightMap;
        _isRandomMode = ReadRandomIndustry(currentKey) is not null;
        PreviousPageCommand = new RelayCommand(_ => GoToPage(_page - 1), _ => _page > 0);
        NextPageCommand = new RelayCommand(_ => GoToPage(_page + 1), _ => _page + 1 < PageCount);
        RetryCommand = new AsyncRelayCommand(_ => RetryAsync(), _ => CanRetry);
        ApplyCommand = new RelayCommand(_ => RequestApply(), _ => CanApply);
    }

    internal event Action? ApplyRequested;

    internal Func<string?>? ChooseFolder { get; set; }
    internal required Func<bool> CanCommit { get; init; }
    internal (string Key, string Fingerprint)? AppliedSelection { get; private set; }
    public string Folder => _catalog?.Root ?? _candidateFolder ?? string.Empty;

    public IReadOnlyList<IndustryOption> Industries { get; private set; } = [];
    public IReadOnlyList<SampleOption> PageItems { get; private set; } = [];
    public bool HasIndustries => Industries.Count > 0;
    public string PageText => Industry is not null ? Format("Page", _page + 1, PageCount) : string.Empty;
    public string ModeText => T(_heightMap ? "Mode3D" : "Mode2D");
    public string PreviewTitle => _selectedSample is { } sample
        ? IsRandomMode ? Format("Example", FormatSelection(sample.Key)) : FormatSelection(sample.Key)
        : T("Preview");
    public string ListName => T(IsRandomMode ? "Examples" : "Results");
    public string ApplyText => T(IsRandomMode ? "ApplyIndustry" : "Use");
    public string Provenance => _measured switch { true => T("Measured"), false => T("Estimated"), null => string.Empty };
    public string? SelectedKey => CanApply
        ? IsRandomMode && Industry is { } industry ? SpecimenCatalog.RandomKey(industry.Id) : _selectedSample?.Key
        : null;
    public BitmapSource? Preview => _preview;
    public Model3D? Surface => _surface;
    public bool CanShowSurface => _surface is not null;
    public bool IsSurfaceVisible => ShowSurface && CanShowSurface;
    public bool IsPhotoVisible => !IsSurfaceVisible;
    public bool CanApply => _canApply;
    public bool CanRetry => _statusKey is "LibraryUnavailable" or "SampleUnavailable" or "SelectionMissing" or "Mismatch" or "OtherCameraMissing" or "FolderSaveFailed";
    public bool CanEditNumber => IsSingleMode && Industry is not null;
    public string Status => _statusKey switch
    {
        "InvalidNumber" => Format(_statusKey, Industry?.Samples.LastOrDefault()?.Number ?? 0),
        "Ready" when _folderChanged => T("FolderHint"),
        "Ready" when IsRandomMode => T("ExampleReady"),
        "SampleUnavailable" when IsRandomMode => T("ExampleUnavailable"),
        _ => T(_statusKey)
    };

    public bool IsSingleMode
    {
        get => !IsRandomMode;
        set { if (value) IsRandomMode = false; }
    }

    public bool IsRandomMode
    {
        get => _isRandomMode;
        set
        {
            if (!SetProperty(ref _isRandomMode, value)) return;
            OnPropertyChanged(nameof(IsSingleMode));
            OnPropertyChanged(nameof(CanEditNumber));
            OnPropertyChanged(nameof(ListName));
            OnPropertyChanged(nameof(ApplyText));
            OnPropertyChanged(nameof(Status));
            OnPropertyChanged(nameof(PreviewTitle));
            OnPropertyChanged(nameof(SelectedKey));

            if (Industry is not { } industry) return;
            if (value)
            {
                if (_selectedSample is null) ShowSample(industry.Samples[0], writeNumber: true);
                return;
            }

            var sample = _singleSelection is { } previous && industry.Samples.Contains(previous) ? previous : industry.Samples[0];
            ShowSample(sample, writeNumber: true);
        }
    }

    public bool ShowSurface
    {
        get => _showSurface;
        set
        {
            if (!SetProperty(ref _showSurface, value)) return;
            OnPropertyChanged(nameof(IsSurfaceVisible));
            OnPropertyChanged(nameof(IsPhotoVisible));
        }
    }

    public IndustryOption? Industry
    {
        get => _industry;
        set
        {
            if (value is null || !SetProperty(ref _industry, value)) return;
            OnPropertyChanged(nameof(CanEditNumber));
            ShowSample(value.Samples[0], writeNumber: true, replacePage: true);
        }
    }

    public string NumberText
    {
        get => _numberText;
        set
        {
            if (!CanEditNumber || !SetProperty(ref _numberText, value) || Industry is null) return;
            if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int number) &&
                Industry.Samples.FirstOrDefault(sample => sample.Number == number) is { } match)
            {
                ShowSample(match, writeNumber: false);
                return;
            }

            _selectedSample = null;
            OnPropertyChanged(nameof(SelectedSample));
            _selectionWork?.Cancel();
            UpdatePreview("InvalidNumber");
        }
    }

    public SampleOption? SelectedSample
    {
        get => _selectedSample;
        set
        {
            if (value is not null && PageItems.Contains(value)) ShowSample(value, writeNumber: true);
        }
    }

    public AsyncRelayCommand ChooseFolderCommand { get; }
    public AsyncRelayCommand DefaultFolderCommand { get; }
    public RelayCommand PreviousPageCommand { get; }
    public RelayCommand NextPageCommand { get; }
    public AsyncRelayCommand RetryCommand { get; }
    public RelayCommand ApplyCommand { get; }

    private int PageCount => ((Industry?.Samples.Count ?? 0) + PageSize - 1) / PageSize;

    internal Task ChangeFolderAsync(string? folder)
    {
        if (_catalogLoading || _lifetime.IsCancellationRequested) return Task.CompletedTask;
        if (_catalog is { } catalog && _selectedSample is { } sample && Industry is { } industry)
        {
            var key = IsRandomMode ? SpecimenCatalog.RandomKey(industry.Id) : sample.Key;
            if (_currentKey is null) _unsavedKey = key;
            else
            {
                _currentKey = key;
                _expectedFingerprint = catalog.FingerprintFor(key);
            }
        }
        _folderChanged = true;
        _candidateFolder = folder;
        _useDefaultFolder = folder is null;
        return InitializeAsync();
    }

    internal async Task InitializeAsync()
    {
        if (_catalogLoading || _lifetime.IsCancellationRequested) return;
        _catalogLoading = true;
        ChooseFolderCommand.RaiseCanExecuteChanged();
        DefaultFolderCommand.RaiseCanExecuteChanged();
        _pageWork?.Cancel();
        _selectionWork?.Cancel();
        _catalog = null;
        _industry = null;
        _singleSelection = _selectedSample = null;
        _numberText = string.Empty;
        _page = 0;
        Industries = [];
        PageItems = [];
        RaiseAllPropertiesChanged();
        NextPageCommand.RaiseCanExecuteChanged();
        PreviousPageCommand.RaiseCanExecuteChanged();
        UpdatePreview("LoadingLibrary");
        try
        {
            var token = _lifetime.Token;
            var (catalog, industries, conflict) = await Task.Run(() =>
            {
                var root = _candidateFolder ?? (_useDefaultFolder ? IndustrialSampleLibrary.DefaultRoot : IndustrialSampleLibrary.Root);
                var current = new SpecimenCatalog(root);
                var conflict = _folderChanged && IndustrialSampleRequirement.CheckFolder(current, _otherCameras, token) is not null;
                return (current, ReadIndustries(current), conflict);
            }, token);
            if (_lifetime.IsCancellationRequested) return;
            if (conflict)
            {
                UpdatePreview("OtherCameraMissing");
                return;
            }
            if (industries.Count == 0)
            {
                UpdatePreview("LibraryUnavailable");
                return;
            }

            _catalog = catalog;
            OnPropertyChanged(nameof(Folder));
            var requested = _currentKey ?? _unsavedKey;
            var industry = ReadRandomIndustry(requested) is { } randomIndustry
                ? industries.FirstOrDefault(option => option.Id == randomIndustry)
                : industries.FirstOrDefault(option => option.Samples.Any(sample => sample.Key == requested));
            if (industry is null && _currentKey is null) industry = industries[0];
            if (industry is null)
            {
                UpdatePreview("SelectionMissing");
                return;
            }
            if (_currentKey is not null && !IndustrialSampleLibrary.Matches(catalog, _currentKey, _expectedFingerprint))
            {
                UpdatePreview("Mismatch");
                return;
            }
            Industries = industries;
            _industry = industry;
            OnPropertyChanged(nameof(Industries));
            OnPropertyChanged(nameof(HasIndustries));
            OnPropertyChanged(nameof(Industry));
            OnPropertyChanged(nameof(CanEditNumber));
            var initialSample = _industry.Samples.FirstOrDefault(sample => sample.Key == requested) ?? _industry.Samples[0];
            ShowSample(initialSample, writeNumber: true, replacePage: true);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception error) when (IsSampleFileError(error))
        {
            if (!_lifetime.IsCancellationRequested) UpdatePreview("LibraryUnavailable");
        }
        finally
        {
            _catalogLoading = false;
            ChooseFolderCommand.RaiseCanExecuteChanged();
            DefaultFolderCommand.RaiseCanExecuteChanged();
        }
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    internal void RefreshLanguage()
    {
        foreach (var industry in Industries) industry.RefreshLanguage();
        RaiseAllPropertiesChanged();
    }

    internal static string FormatSelection(string? key)
    {
        if (ReadRandomIndustry(key) is { } randomIndustry) return Format("RandomSelection", T(randomIndustry));
        return TryParseKey(key, out string id, out int number) ? Format("Selection", T(id), number) : T("UnknownSelection");
    }

    private static string? ReadRandomIndustry(string? key) => SpecimenCatalog.TryParseRandom(key, out string id) &&
        IndustryIds.Contains(id, StringComparer.Ordinal) ? id : null;

    private static IReadOnlyList<IndustryOption> ReadIndustries(SpecimenCatalog catalog)
    {
        var samplesByIndustry = IndustryIds.ToDictionary(id => id, _ => new List<SampleOption>(), StringComparer.Ordinal);
        foreach (string key in catalog.Keys)
        {
            if (TryParseKey(key, out string id, out int number)) samplesByIndustry[id].Add(new SampleOption(key, number));
        }

        return IndustryIds.Where(id => samplesByIndustry[id].Count > 0)
            .Select(id => new IndustryOption(id, samplesByIndustry[id].OrderBy(sample => sample.Number).ToList()))
            .ToArray();
    }

    private static bool TryParseKey(string? key, out string id, out int number) => SpecimenCatalog.TryParseKey(key, out id, out number) &&
        IndustryIds.Contains(id, StringComparer.Ordinal);

    private void GoToPage(int page)
    {
        if (Industry is not null && page >= 0 && page < PageCount) ShowSample(Industry.Samples[page * PageSize], writeNumber: true);
    }

    private void ShowSample(SampleOption sample, bool writeNumber, bool replacePage = false)
    {
        if (Industry is null || _lifetime.IsCancellationRequested) return;
        if (writeNumber) SetProperty(ref _numberText, sample.Number.ToString(CultureInfo.InvariantCulture), nameof(NumberText));

        int index = Industry.Samples.IndexOf(sample);
        if (index < 0) return;
        if (IsSingleMode) _singleSelection = sample;
        int page = index / PageSize;
        if (replacePage || page != _page)
        {
            var previousItems = PageItems;
            _page = page;
            PageItems = Industry.Samples.Skip(page * PageSize).Take(PageSize).ToArray();
            OnPropertyChanged(nameof(PageItems));
            OnPropertyChanged(nameof(PageText));
            PreviousPageCommand.RaiseCanExecuteChanged();
            NextPageCommand.RaiseCanExecuteChanged();
            _ = LoadPageAsync(PageItems);
            foreach (var previous in previousItems) previous.Thumbnail = null;
        }

        if (!SetProperty(ref _selectedSample, sample, nameof(SelectedSample))) return;
        _ = ValidateSelectionAsync(sample);
    }

    private async Task LoadPageAsync(IReadOnlyList<SampleOption> items)
    {
        if (_catalog is not { } catalog) return;
        _pageWork?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _pageWork = request;
        try
        {
            await _pageWorker.WaitAsync(request.Token);
            try
            {
                foreach (SampleOption item in items)
                {
                    request.Token.ThrowIfCancellationRequested();
                    if (item.Thumbnail is not null) continue;
                    BitmapSource? thumbnail = await Task.Run(() => ReadThumbnail(catalog, item.Key), request.Token);
                    if (!request.IsCancellationRequested) item.Thumbnail = thumbnail;
                }
            }
            finally
            {
                _pageWorker.Release();
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_pageWork, request)) _pageWork = null;
        }
    }

    private async Task ValidateSelectionAsync(SampleOption sample)
    {
        if (_catalog is not { } catalog) return;
        _selectionWork?.Cancel();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _selectionWork = request;
        UpdatePreview("LoadingSample");
        try
        {
            await _selectionWorker.WaitAsync(request.Token);
            try
            {
                var result = await Task.Run(() =>
                {
                    var data = catalog.Load(sample.Key);
                    request.Token.ThrowIfCancellationRequested();
                    var photo = StudioImages.LoadBitmap(catalog.TexturePath(sample.Key), decodeWidth: 512);
                    var surface = IndustrialSampleSurfacePreview.Create(data, photo, request.Token);
                    return (Photo: photo, Surface: surface, data.Measured);
                }, request.Token);
                if (!request.IsCancellationRequested)
                {
                    UpdatePreview(result.Surface is null ? "SurfaceUnavailable" : "Ready", result.Photo, result.Measured, result.Surface);
                }
            }
            finally
            {
                _selectionWorker.Release();
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (Exception error) when (IsSampleFileError(error))
        {
            if (!request.IsCancellationRequested) UpdatePreview("SampleUnavailable");
        }
        finally
        {
            if (ReferenceEquals(_selectionWork, request)) _selectionWork = null;
        }
    }

    private Task RetryAsync() => SelectedSample is { } sample ? ValidateSelectionAsync(sample) : InitializeAsync();

    private void RequestApply()
    {
        if (_lifetime.IsCancellationRequested || SelectedKey is not { } key || _catalog is not { } catalog) return;
        if (!CanCommit())
        {
            ApplyRequested?.Invoke();
            return;
        }
        try
        {
            var fingerprint = catalog.FingerprintFor(key);
            if (_folderChanged) IndustrialSampleLibrary.SavePreference(_useDefaultFolder ? null : catalog.Root);
            AppliedSelection = (key, fingerprint);
        }
        catch (Exception error) when (IsSampleFileError(error))
        {
            UpdatePreview("FolderSaveFailed");
            return;
        }
        ApplyRequested?.Invoke();
    }

    private void UpdatePreview(string statusKey, BitmapSource? preview = null, bool? measured = null, Model3D? surface = null)
    {
        _statusKey = statusKey;
        _preview = preview;
        _surface = surface;
        _measured = measured;
        _canApply = preview is not null;
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(Preview));
        OnPropertyChanged(nameof(Surface));
        OnPropertyChanged(nameof(CanShowSurface));
        OnPropertyChanged(nameof(IsSurfaceVisible));
        OnPropertyChanged(nameof(IsPhotoVisible));
        OnPropertyChanged(nameof(PreviewTitle));
        OnPropertyChanged(nameof(Provenance));
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(CanRetry));
        OnPropertyChanged(nameof(SelectedKey));
        ApplyCommand.RaiseCanExecuteChanged();
        RetryCommand.RaiseCanExecuteChanged();
    }

    private static BitmapSource? ReadThumbnail(SpecimenCatalog catalog, string key)
    {
        try { return StudioImages.LoadBitmap(catalog.TexturePath(key), decodeWidth: 120); }
        catch (Exception error) when (IsSampleFileError(error)) { return null; }
    }

    private static bool IsSampleFileError(Exception error) => error is IOException or UnauthorizedAccessException or InvalidDataException or
        FormatException or NotSupportedException or System.Runtime.InteropServices.COMException or System.Text.Json.JsonException;

    private static string T(string name) => OpenVisionLanguageService.T(Prefix + name);
    private static string Format(string name, params object[] args) => string.Format(CultureInfo.CurrentCulture, T(name), args);

    internal sealed class IndustryOption(string id, List<SampleOption> samples) : ViewModelBase
    {
        internal string Id => id;
        internal List<SampleOption> Samples { get; } = samples;
        public string Name => T(id);
        public override string ToString() => Name;
        internal void RefreshLanguage() => OnPropertyChanged(nameof(Name));
    }

    internal sealed class SampleOption(string key, int number) : ViewModelBase
    {
        private BitmapSource? _thumbnail;
        internal string Key { get; } = key;
        public int Number { get; } = number;
        public BitmapSource? Thumbnail { get => _thumbnail; internal set => SetProperty(ref _thumbnail, value); }
        public override string ToString() => Number.ToString(CultureInfo.CurrentCulture);
    }
}
