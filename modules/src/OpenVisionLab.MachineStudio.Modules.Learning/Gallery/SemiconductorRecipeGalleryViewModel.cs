using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.MachineStudio.Extensibility;

namespace OpenVisionLab.MachineStudio.Modules.Learning.Gallery;

public sealed class SemiconductorRecipeGalleryViewModel : ViewModelBase, IStudioRecipeGallery
{
    private readonly IStudioHost _host;
    private readonly IStudioExampleContext _examples;
    private readonly SemiconductorRecipeGalleryCatalog _catalog = new();
    private readonly SemiconductorRecipeGalleryValidationSession _validationSession;
    private readonly Func<string?> _selectCompatibilityReportSavePath;
    private readonly Func<string?> _selectBaselineCompatibilityReportPath;
    private readonly Func<string?> _selectCurrentCompatibilityReportPath;
    private readonly RelayCommand _openCommand;
    private readonly RelayCommand _closeCommand;
    private readonly AsyncRelayCommand _createCopyCommand;
    private readonly AsyncRelayCommand _validateAllCommand;
    private readonly RelayCommand _saveCompatibilityReportCommand;
    private readonly RelayCommand _compareCompatibilityReportsCommand;
    private readonly RelayCommand _closeCompatibilityComparisonCommand;
    private SemiconductorRecipeGalleryItemViewModel? _selectedItem;
    private RecipePackCompatibilityComparison? _compatibilityComparison;
    private bool _isOpen;
    private bool _isBusy;
    private bool _localizationRefreshPending;
    private bool _isComparisonOpen;
    private int _disposed;
    private string _errorMessage = string.Empty;
    private int _validatedCount;
    private int _passedCount;
    private int _failedCount;
    private int _externalRequiredCount;
    private string _validationProgressText = string.Empty;
    private string _validationSummary = string.Empty;
    private string _firstFailureRecipeName = string.Empty;
    private string _firstFailureStepId = string.Empty;
    private string _firstFailureDetail = string.Empty;
    private string _baselineReportName = string.Empty;
    private string _currentReportName = string.Empty;
    private string _comparisonSummary = string.Empty;
    private string _projectSchemaComparison = string.Empty;
    private string _scaleFilter = RecipeExampleCatalog.All;
    private string _kindFilter = RecipeExampleCatalog.All;
    private string _linkFilter = RecipeExampleCatalog.All;
    private string[] _selectedDeviceOptions = [RecipeExampleCatalog.All];

    internal SemiconductorRecipeGalleryViewModel(IStudioHost host, IStudioExampleContext examples)
        : this(
            host,
            examples,
            SemiconductorRecipeCompatibilityDialogHost.SelectSavePath,
            SemiconductorRecipeCompatibilityDialogHost.SelectBaselinePath,
            SemiconductorRecipeCompatibilityDialogHost.SelectCurrentPath)
    {
    }

    internal SemiconductorRecipeGalleryViewModel(
        IStudioHost host,
        IStudioExampleContext examples,
        Func<string?> selectCompatibilityReportSavePath,
        Func<string?> selectBaselineCompatibilityReportPath,
        Func<string?> selectCurrentCompatibilityReportPath)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _examples = examples ?? throw new ArgumentNullException(nameof(examples));
        _validationSession = new SemiconductorRecipeGalleryValidationSession(examples);
        _examples.GuideChanged += OnGuideChanged;
        _selectCompatibilityReportSavePath = selectCompatibilityReportSavePath ?? throw new ArgumentNullException(nameof(selectCompatibilityReportSavePath));
        _selectBaselineCompatibilityReportPath = selectBaselineCompatibilityReportPath ?? throw new ArgumentNullException(nameof(selectBaselineCompatibilityReportPath));
        _selectCurrentCompatibilityReportPath = selectCurrentCompatibilityReportPath ?? throw new ArgumentNullException(nameof(selectCurrentCompatibilityReportPath));
        _openCommand = new RelayCommand(
            _ => Open(),
            _ => !IsDisposed && !IsBusy,
            useCommandManagerRequery: false);
        OpenCommand = _openCommand;
        _closeCommand = new RelayCommand(
            _ => Close(),
            _ => !IsDisposed && !IsBusy,
            useCommandManagerRequery: false);
        CloseCommand = _closeCommand;
        _createCopyCommand = new AsyncRelayCommand(
            _ => CreateCopyAsync(SelectedItem, null, _openingCard),
            _ => !IsDisposed && SelectedItem is not null && !IsBusy,
            exception => ErrorMessage = exception.Message,
            useCommandManagerRequery: false);
        _validateAllCommand = new AsyncRelayCommand(
            _ => ValidateAllAsync(),
            _ => !IsDisposed && HasItems && !IsBusy,
            exception => ErrorMessage = exception.Message,
            useCommandManagerRequery: false);
        _saveCompatibilityReportCommand = new RelayCommand(
            _ => SaveCompatibilityReportWithDialog(),
            _ => !IsDisposed && CanSaveCompatibilityReport,
            useCommandManagerRequery: false);
        _compareCompatibilityReportsCommand = new RelayCommand(
            _ => CompareCompatibilityReportsWithDialogs(),
            _ => !IsDisposed && !IsBusy,
            useCommandManagerRequery: false);
        _closeCompatibilityComparisonCommand = new RelayCommand(
            _ => CloseCompatibilityComparison(),
            _ => !IsDisposed && IsComparisonOpen && !IsBusy,
            useCommandManagerRequery: false);
        CreateCopyCommand = _createCopyCommand;
        ValidateAllCommand = _validateAllCommand;
        SaveCompatibilityReportCommand = _saveCompatibilityReportCommand;
        CompareCompatibilityReportsCommand = _compareCompatibilityReportsCommand;
        CloseCompatibilityComparisonCommand = _closeCompatibilityComparisonCommand;
        ChangeDeviceFiltersCommand = new RelayCommand(parameter =>
        {
            if (parameter is ListBoxSelectionChange change) ChangeDeviceFilters(change);
        });
        OpenExampleCommand = new RelayCommand(parameter =>
        {
            if (parameter is RecipeExampleCard card && !TryOpenExample(card))
            {
                _host.Notify(OpenVisionLanguageService.T("RecipeStart.NotReady"));
            }
        });
        RefreshExamples();
        Reload();
    }

    public ObservableCollection<SemiconductorRecipeGalleryItemViewModel> Items { get; } = new();
    public ObservableCollection<RecipePackCompatibilityComparisonItemViewModel> ComparisonItems { get; } = new();

    public ObservableCollection<RecipeExampleCard> VisibleExamples { get; } = new();
    private IReadOnlyList<RecipeExampleCard> Cards => _cards ??= RecipeExampleCatalog.Load(_examples.Folders);
    private IReadOnlyList<RecipeExampleCard>? _cards;
    private bool _openingCard;

    public int ExampleCount => Items.Count;
    public bool HasStarterExample => Cards.Any(card => card.IsTutorialStarter);
    public bool IsGuideChoosingExample => _examples.IsGuideChoosingExample;
    public bool HasVisibleExamples => VisibleExamples.Count > 0;
    public string MenuHeader => string.Format(CultureInfo.CurrentCulture,
        OpenVisionLanguageService.T("Gallery.ExampleMenuHeader"), Cards.Count);
    public string MenuSummary => string.Format(CultureInfo.CurrentCulture,
        OpenVisionLanguageService.T("Gallery.ExampleMenuSummary"), Cards.Count);
    public IReadOnlyList<string> ScaleOptions => Available(RecipeExampleCatalog.ScaleOptions, (card, value) => RecipeExampleCatalog.Matches(card, scale: value));
    public IReadOnlyList<string> KindOptions => Available(RecipeExampleCatalog.KindOptions, (card, value) => RecipeExampleCatalog.Matches(card, kind: value));
    public IReadOnlyList<string> LinkOptions => Available(RecipeExampleCatalog.LinkOptions, (card, value) => RecipeExampleCatalog.Matches(card, link: value));
    public IReadOnlyList<string> DeviceOptions => Available(RecipeExampleCatalog.DeviceOptions, (card, value) => RecipeExampleCatalog.Matches(card, devices: [value]));
    public IReadOnlyList<string> SelectedDeviceOptions => _selectedDeviceOptions;
    public ICommand ChangeDeviceFiltersCommand { get; }
    public ICommand OpenExampleCommand { get; }

    public string ScaleFilter
    {
        get => _scaleFilter;
        set { if (SetProperty(ref _scaleFilter, NormalizeFilter(value))) RefreshExamples(); }
    }

    public string KindFilter
    {
        get => _kindFilter;
        set { if (SetProperty(ref _kindFilter, NormalizeFilter(value))) RefreshExamples(); }
    }

    public string LinkFilter
    {
        get => _linkFilter;
        set { if (SetProperty(ref _linkFilter, NormalizeFilter(value))) RefreshExamples(); }
    }

    private void ChangeDeviceFilters(ListBoxSelectionChange change)
    {
        var all = RecipeExampleCatalog.All;
        var filters = change.AddedItems.Contains(all) ? Array.Empty<string>() : change.Items.Where(value => value != all).ToArray();
        if (filters.Length == 0) filters = [all];
        if (!_selectedDeviceOptions.SequenceEqual(filters))
        {
            _selectedDeviceOptions = filters;
            RefreshExamples();
        }
        OnPropertyChanged(nameof(SelectedDeviceOptions));
    }

    public SemiconductorRecipeGalleryItemViewModel? SelectedItem
    {
        get => _selectedItem;
        set
        {
            if (IsDisposed)
            {
                return;
            }

            if (SetProperty(ref _selectedItem, value))
            {
                OnPropertyChanged(nameof(HasSelection));
                _createCopyCommand.RaiseCanExecuteChanged();
                _validateAllCommand.RaiseCanExecuteChanged();
                _closeCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsOpen
    {
        get => _isOpen;
        private set => SetProperty(ref _isOpen, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (IsDisposed)
            {
                return;
            }

            if (SetProperty(ref _isBusy, value))
            {
                _openCommand.RaiseCanExecuteChanged();
                _createCopyCommand.RaiseCanExecuteChanged();
                _validateAllCommand.RaiseCanExecuteChanged();
                _closeCommand.RaiseCanExecuteChanged();
                _saveCompatibilityReportCommand.RaiseCanExecuteChanged();
                _compareCompatibilityReportsCommand.RaiseCanExecuteChanged();
                _closeCompatibilityComparisonCommand.RaiseCanExecuteChanged();
                if (!value && _localizationRefreshPending)
                {
                    _localizationRefreshPending = false;
                    if (IsOpen)
                    {
                        Reload();
                    }
                }
            }
        }
    }

    public bool IsComparisonOpen
    {
        get => _isComparisonOpen;
        private set
        {
            if (SetProperty(ref _isComparisonOpen, value))
            {
                _closeCompatibilityComparisonCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasItems => Items.Count > 0;
    public bool HasSelection => SelectedItem is not null;

    public string ErrorMessage
    {
        get => _errorMessage;
        private set
        {
            if (IsDisposed)
            {
                return;
            }

            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
    public int ValidatedCount
    {
        get => _validatedCount;
        private set => SetProperty(ref _validatedCount, value);
    }

    public int PassedCount
    {
        get => _passedCount;
        private set => SetProperty(ref _passedCount, value);
    }

    public int FailedCount
    {
        get => _failedCount;
        private set => SetProperty(ref _failedCount, value);
    }

    /// <summary>외부 3D 검사 프로그램이 있어야 검증할 수 있어 끝까지 보지 못한 예제 수. 실패 수(FailedCount)에 넣지 않고, 요약 줄 끝에 따로 밝힌다.</summary>
    public int ExternalRequiredCount
    {
        get => _externalRequiredCount;
        private set => SetProperty(ref _externalRequiredCount, value);
    }

    public string ValidationProgressText
    {
        get => _validationProgressText;
        private set => SetProperty(ref _validationProgressText, value);
    }

    public string ValidationSummary
    {
        get => _validationSummary;
        private set
        {
            if (SetProperty(ref _validationSummary, value))
            {
                OnPropertyChanged(nameof(HasValidationSummary));
            }
        }
    }

    public bool HasValidationSummary => !string.IsNullOrWhiteSpace(ValidationSummary);
    public string FirstFailureRecipeName
    {
        get => _firstFailureRecipeName;
        private set => SetProperty(ref _firstFailureRecipeName, value);
    }

    /// <summary>첫 실패 스텝의 화면 글("#26 스텝 이름" 또는 불러오기 · 컴파일). 이름은 검증 호스트가 읽어서 그대로 둔다. 원래 스텝 ID는 호환성 보고서에만 있다.</summary>
    public string FirstFailureStepId
    {
        get => _firstFailureStepId;
        private set => SetProperty(ref _firstFailureStepId, value);
    }

    public string FirstFailureDetail
    {
        get => _firstFailureDetail;
        private set => SetProperty(ref _firstFailureDetail, value);
    }

    public bool HasFirstFailure => FailedCount > 0;
    public string BaselineReportName => _baselineReportName;
    public string CurrentReportName => _currentReportName;
    public string BaselineReportText => string.Format(
        CultureInfo.CurrentCulture,
        OpenVisionLanguageService.T("Gallery.Comparison.BaselineFormat"),
        BaselineReportName);
    public string CurrentReportText => string.Format(
        CultureInfo.CurrentCulture,
        OpenVisionLanguageService.T("Gallery.Comparison.CurrentFormat"),
        CurrentReportName);
    public string ComparisonSummary => _comparisonSummary;
    public string ProjectSchemaComparison => _projectSchemaComparison;
    public bool IsProjectSchemaChanged => _compatibilityComparison?.ProjectSchemaChanged == true;
    public int NewlyFailedCount => CountComparisonItems(RecipePackCompatibilityChangeKind.NewlyFailed);
    public int RecoveredCount => CountComparisonItems(RecipePackCompatibilityChangeKind.Recovered);
    public int MetadataChangedCount => CountComparisonItems(RecipePackCompatibilityChangeKind.MetadataChanged);
    public int AddedCount => CountComparisonItems(RecipePackCompatibilityChangeKind.Added);
    public int RemovedCount => CountComparisonItems(RecipePackCompatibilityChangeKind.Removed);
    public bool CanSaveCompatibilityReport => HasItems
        && ValidatedCount == Items.Count
        && Items.All(item => item.HasValidationResult)
        && !IsBusy
        && !IsDisposed;
    public ICommand OpenCommand { get; }
    public ICommand CloseCommand { get; }
    public ICommand CreateCopyCommand { get; }
    public ICommand ValidateAllCommand { get; }
    public ICommand SaveCompatibilityReportCommand { get; }
    public ICommand CompareCompatibilityReportsCommand { get; }
    public ICommand CloseCompatibilityComparisonCommand { get; }

    public void Open()
    {
        if (IsDisposed || IsBusy)
        {
            return;
        }

        CloseCompatibilityComparison();
        Reload();
        IsOpen = true;
    }

    public void Close()
    {
        if (IsDisposed)
        {
            return;
        }

        CloseCompatibilityComparison();
        IsOpen = false;
    }

    public void RefreshLocalization()
    {
        if (IsDisposed)
        {
            return;
        }

        OnPropertyChanged(nameof(MenuHeader));
        OnPropertyChanged(nameof(MenuSummary));

        if (IsOpen)
        {
            if (IsBusy)
            {
                _localizationRefreshPending = true;
                return;
            }

            Reload();
            foreach (var item in ComparisonItems)
            {
                item.RefreshLocalization();
            }
            RefreshComparisonText();
        }
        else
        {
            ErrorMessage = string.Empty;
        }
    }

    /// <summary>
    /// 카드가 지정한 번들을 찾거나 기존 제목 기준을 사용해 예제 복사를 시작한다.
    /// 일치하는 샘플이 없으면 호출 쪽이 "준비 중" 안내를 띄운다.
    /// </summary>
    public bool TryOpenExample(RecipeExampleCard card)
    {
        if (IsDisposed)
        {
            return true;
        }

        var sample = FindExample(card);
        if (sample is null)
        {
            return false;
        }

        SelectedItem = sample;
        // 명령은 첫 await까지 바로 실행되므로 카드에서 열었다는 표시를 그동안만 둔다.
        _openingCard = true;
        try
        {
            if (CreateCopyCommand.CanExecute(null)) CreateCopyCommand.Execute(null);
        }
        finally { _openingCard = false; }

        return true;
    }

    // Items는 앱 예제 폴더, 예제 팩 폴더 순서라 같은 이름이면 앱 예제를 쓴다.
    private SemiconductorRecipeGalleryItemViewModel? FindBundledExample(string fileName) =>
        Items.FirstOrDefault(item => string.Equals(item.FileName, fileName, StringComparison.OrdinalIgnoreCase));

    private static string NormalizeFilter(string? value) =>
        string.IsNullOrEmpty(value) ? RecipeExampleCatalog.All : value;

    private string[] Available(IReadOnlyList<string> options, Func<RecipeExampleCard, string, bool> matches) =>
        options.Where(value => value == RecipeExampleCatalog.All || Cards.Any(card => matches(card, value))).ToArray();

    private void RefreshExamples()
    {
        VisibleExamples.Clear();
        // 카드는 파일이 실제로 있는 예제만 읽는다(RecipeExampleCatalog.Load).
        var deviceFilters = _selectedDeviceOptions.Where(value => value != RecipeExampleCatalog.All).ToArray();
        foreach (var card in Cards
            .Where(card => RecipeExampleCatalog.Matches(card, _scaleFilter, _kindFilter, _linkFilter, deviceFilters)))
        {
            VisibleExamples.Add(card);
        }

        OnPropertyChanged(nameof(HasVisibleExamples));
    }

    private SemiconductorRecipeGalleryItemViewModel? FindExample(RecipeExampleCard card) =>
        (card.FileName ?? _examples.FileForCard(card.Title)) is { } fileName
            ? FindBundledExample(fileName)
            : Items.FirstOrDefault(item => string.Equals(item.DisplayName, card.Title, StringComparison.CurrentCulture));

    internal Task<bool> CreateCopyToAsync(string destinationPath) =>
        CreateCopyAsync(SelectedItem, destinationPath, fromCard: false);

    internal Task ValidateAllForSmokeAsync() => ValidateAllAsync();

    internal void SaveCompatibilityReport(string path)
    {
        if (IsDisposed)
        {
            return;
        }

        CreateCompatibilityReport().Save(path);
    }

    internal bool TryCompareCompatibilityReports(string baselinePath, string currentPath)
    {
        if (IsDisposed)
        {
            return false;
        }

        try
        {
            ErrorMessage = string.Empty;
            var baseline = RecipePackCompatibilityReport.Load(baselinePath);
            var current = RecipePackCompatibilityReport.Load(currentPath);
            ApplyCompatibilityComparison(
                baseline.CompareTo(current),
                Path.GetFileName(baselinePath),
                Path.GetFileName(currentPath));
            return true;
        }
        catch (NotSupportedException)
        {
            ErrorMessage = OpenVisionLanguageService.T("Gallery.CompatibilityReportUnsupported");
            return false;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException
            or InvalidDataException)
        {
            ErrorMessage = OpenVisionLanguageService.T("Gallery.CompatibilityReportLoadFailed");
            return false;
        }
    }

    private void Reload()
    {
        if (IsDisposed)
        {
            return;
        }

        _cards = null;
        var selectedFileName = SelectedItem?.FileName;
        Items.Clear();
        ErrorMessage = string.Empty;
        ResetValidationSummary();

        try
        {
            foreach (var descriptor in _examples.Folders.SelectMany(_catalog.Enumerate))
            {
                var item = CreateItem(descriptor);
                item.ResetValidation();
                Items.Add(item);
            }

            SelectedItem = Items.FirstOrDefault(item =>
                string.Equals(item.FileName, selectedFileName, StringComparison.OrdinalIgnoreCase))
                ?? Items.FirstOrDefault();
        }
        catch (Exception)
        {
            SelectedItem = null;
            ErrorMessage = OpenVisionLanguageService.T("Gallery.LoadFailed");
        }

        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(ExampleCount));
        _validateAllCommand.RaiseCanExecuteChanged();
        RefreshExamples();
    }

    private SemiconductorRecipeGalleryItemViewModel CreateItem(
        SemiconductorRecipeGalleryItemDescriptor descriptor)
    {
        return new SemiconductorRecipeGalleryItemViewModel
        {
            SourcePath = descriptor.SourcePath,
            FileName = descriptor.FileName,
            DisplayName = descriptor.DisplayName,
            PreviewCard = Cards.FirstOrDefault(card => string.Equals(card.FileName, descriptor.FileName, StringComparison.OrdinalIgnoreCase)),
            ProjectSchema = descriptor.ProjectSchema,
            SequenceName = descriptor.SequenceName ?? OpenVisionLanguageService.T("Shell.NotConfigured"),
            EquipmentFocus = string.Join(
                " · ",
                descriptor.EquipmentFocus.Count > 0
                    ? descriptor.EquipmentFocus
                    : new[] { descriptor.FallbackEquipment }),
            TopologySummary = string.Format(
                CultureInfo.CurrentCulture,
                OpenVisionLanguageService.T("Gallery.TopologySummaryCompact"),
                descriptor.AxisCount,
                descriptor.SensorCount,
                descriptor.CylinderCount,
                descriptor.ConveyorCount,
                descriptor.WorkpieceCount),
            AxisCount = descriptor.AxisCount,
            SensorCount = descriptor.SensorCount,
            CylinderCount = descriptor.CylinderCount,
            ConveyorCount = descriptor.ConveyorCount,
            WorkpieceCount = descriptor.WorkpieceCount,
            DeviceCount = descriptor.DeviceCount,
            ChannelCount = descriptor.ChannelCount,
            ComponentCount = descriptor.ComponentCount,
            StepCount = descriptor.StepCount
        };
    }

    private async Task ValidateAllAsync()
    {
        if (IsDisposed || IsBusy || !HasItems)
        {
            return;
        }

        ErrorMessage = string.Empty;
        ResetValidationSummary();
        foreach (var item in Items)
        {
            item.ResetValidation();
        }

        IsBusy = true;
        ValidationProgressText = string.Format(
            CultureInfo.CurrentCulture,
            OpenVisionLanguageService.T("Gallery.ValidationProgressFormat"),
            0,
            Items.Count);

        try
        {
            await _validationSession.ValidateAsync(
                Items,
                OnGalleryItemValidated,
                UpdateValidationProgress);

            if (IsDisposed)
            {
                return;
            }

            var summary = FailedCount == 0
                ? string.Format(
                    CultureInfo.CurrentCulture,
                    OpenVisionLanguageService.T("Gallery.ValidationPassedSummaryFormat"),
                    PassedCount,
                    Items.Count)
                : string.Format(
                    CultureInfo.CurrentCulture,
                    OpenVisionLanguageService.T("Gallery.ValidationFailedSummaryFormat"),
                    FailedCount,
                    FirstFailureRecipeName,
                    FirstFailureStepId,
                    FirstFailureDetail);
            // 외부 프로그램이 필요한 예제는 실패로 세지 않는다. 통과 수와 실패 수의 합이 전체와 다른 이유를 요약 끝에 한 문장으로 밝힌다.
            // 앞 문장이 마침표로 끝나면(통과 요약) 띄어 쓰고, 아니면(실패 요약의 원인 글) " · "로 잇는다.
            ValidationSummary = ExternalRequiredCount == 0
                ? summary
                : summary + (summary.EndsWith('.') ? " " : " · ") + string.Format(
                    CultureInfo.CurrentCulture,
                    OpenVisionLanguageService.T("Gallery.ValidationExternalRequiredSummaryFormat"),
                    ExternalRequiredCount);
        }
        finally
        {
            if (IsDisposed)
            {
                _isBusy = false;
            }
            else
            {
                IsBusy = false;
            }
        }
    }

    private void OnGalleryItemValidated(SemiconductorRecipeGalleryItemValidationOutcome outcome)
    {
        if (IsDisposed)
        {
            return;
        }

        outcome.Item.MarkValidationCompleted(
            outcome.Status,
            _examples.Build.Identity,
            _examples.Build.CompactIdentity,
            _examples.Build.SourceCommit,
            _examples.Build.SourceState,
            _examples.Build.IsExactCommit,
            outcome.FailureStepKey,
            outcome.Detail);
        ValidatedCount++;
        if (outcome.IsPassed)
        {
            PassedCount++;
            return;
        }

        if (outcome.Status == SemiconductorRecipeGalleryValidationStatus.ExternalProgramRequired)
        {
            ExternalRequiredCount++;
            return;
        }

        FailedCount++;
        OnPropertyChanged(nameof(HasFirstFailure));
        if (string.IsNullOrWhiteSpace(FirstFailureRecipeName))
        {
            FirstFailureRecipeName = outcome.Item.DisplayName;
            FirstFailureStepId = outcome.FailureStep;
            FirstFailureDetail = outcome.Detail;
            SelectedItem = outcome.Item;
        }
    }

    private void UpdateValidationProgress(int validatedCount, int itemCount)
    {
        if (IsDisposed)
        {
            return;
        }

        ValidationProgressText = string.Format(
            CultureInfo.CurrentCulture,
            OpenVisionLanguageService.T("Gallery.ValidationProgressFormat"),
            validatedCount,
            itemCount);
        _saveCompatibilityReportCommand.RaiseCanExecuteChanged();
    }

    private void ResetValidationSummary()
    {
        if (IsDisposed)
        {
            return;
        }

        ValidatedCount = 0;
        PassedCount = 0;
        FailedCount = 0;
        ExternalRequiredCount = 0;
        OnPropertyChanged(nameof(HasFirstFailure));
        ValidationProgressText = string.Empty;
        ValidationSummary = string.Empty;
        FirstFailureRecipeName = string.Empty;
        FirstFailureStepId = string.Empty;
        FirstFailureDetail = string.Empty;
        _saveCompatibilityReportCommand.RaiseCanExecuteChanged();
    }

    private RecipePackCompatibilityReport CreateCompatibilityReport()
    {
        if (!CanSaveCompatibilityReport)
        {
            throw new InvalidOperationException(
                OpenVisionLanguageService.T("Gallery.CompatibilityReportRequiresValidation"));
        }

        return new RecipePackCompatibilityReport(
            RecipePackCompatibilityReport.CurrentSchema,
            DateTimeOffset.UtcNow,
            MachineProjectDocument.CurrentSchema,
            Items.Select(item => new RecipePackCompatibilityResult(
                    item.FileName,
                    item.DisplayName,
                    item.ProjectSchema,
                    item.ValidationBuildIdentity,
                    item.ValidationSourceCommit,
                    item.ValidationSourceState,
                    item.ValidationIsExactCommit,
                    item.ValidationOutcomeKey,
                    item.ValidationStepId,
                    item.ValidationDetail))
                .ToArray());
    }

    private void SaveCompatibilityReportWithDialog()
    {
        if (IsDisposed)
        {
            return;
        }

        if (_selectCompatibilityReportSavePath() is not { } path)
        {
            return;
        }

        try
        {
            SaveCompatibilityReport(path);
        }
        catch (Exception exception)
        {
            ErrorMessage = exception.Message;
        }
    }

    private void CompareCompatibilityReportsWithDialogs()
    {
        if (IsDisposed)
        {
            return;
        }

        if (_selectBaselineCompatibilityReportPath() is not { } baselinePath)
        {
            return;
        }

        if (_selectCurrentCompatibilityReportPath() is not { } currentPath)
        {
            return;
        }

        TryCompareCompatibilityReports(baselinePath, currentPath);
    }

    private void ApplyCompatibilityComparison(
        RecipePackCompatibilityComparison comparison,
        string baselineReportName,
        string currentReportName)
    {
        if (IsDisposed)
        {
            return;
        }

        _compatibilityComparison = comparison;
        _baselineReportName = baselineReportName;
        _currentReportName = currentReportName;
        ComparisonItems.Clear();
        foreach (var item in comparison.Items)
        {
            ComparisonItems.Add(new RecipePackCompatibilityComparisonItemViewModel(item));
        }

        OnPropertyChanged(nameof(BaselineReportName));
        OnPropertyChanged(nameof(CurrentReportName));
        OnPropertyChanged(nameof(BaselineReportText));
        OnPropertyChanged(nameof(CurrentReportText));
        OnPropertyChanged(nameof(NewlyFailedCount));
        OnPropertyChanged(nameof(RecoveredCount));
        OnPropertyChanged(nameof(MetadataChangedCount));
        OnPropertyChanged(nameof(AddedCount));
        OnPropertyChanged(nameof(RemovedCount));
        OnPropertyChanged(nameof(IsProjectSchemaChanged));
        RefreshComparisonText();
        IsComparisonOpen = true;
    }

    private void CloseCompatibilityComparison()
    {
        if (IsDisposed)
        {
            return;
        }

        _compatibilityComparison = null;
        ComparisonItems.Clear();
        _baselineReportName = string.Empty;
        _currentReportName = string.Empty;
        _comparisonSummary = string.Empty;
        _projectSchemaComparison = string.Empty;
        IsComparisonOpen = false;
        OnPropertyChanged(nameof(BaselineReportName));
        OnPropertyChanged(nameof(CurrentReportName));
        OnPropertyChanged(nameof(BaselineReportText));
        OnPropertyChanged(nameof(CurrentReportText));
        OnPropertyChanged(nameof(ComparisonSummary));
        OnPropertyChanged(nameof(ProjectSchemaComparison));
        OnPropertyChanged(nameof(IsProjectSchemaChanged));
    }

    private void RefreshComparisonText()
    {
        if (_compatibilityComparison is null)
        {
            return;
        }

        _comparisonSummary = string.Format(
            CultureInfo.CurrentCulture,
            OpenVisionLanguageService.T("Gallery.ComparisonSummaryFormat"),
            NewlyFailedCount,
            RecoveredCount,
            MetadataChangedCount,
            AddedCount,
            RemovedCount);
        _projectSchemaComparison = string.Format(
            CultureInfo.CurrentCulture,
            OpenVisionLanguageService.T("Gallery.Comparison.ProjectSchemaFormat"),
            _compatibilityComparison.Baseline.CurrentProjectSchema,
            _compatibilityComparison.Current.CurrentProjectSchema);
        OnPropertyChanged(nameof(ComparisonSummary));
        OnPropertyChanged(nameof(ProjectSchemaComparison));
    }

    private int CountComparisonItems(RecipePackCompatibilityChangeKind kind) =>
        _compatibilityComparison?.Items.Count(item => item.ChangeKind == kind) ?? 0;

    private async Task<bool> CreateCopyAsync(SemiconductorRecipeGalleryItemViewModel? recipe, string? destinationPath, bool fromCard)
    {
        if (IsDisposed || recipe is null || IsBusy)
        {
            return false;
        }

        ErrorMessage = string.Empty;
        IsBusy = true;
        try
        {
            var created = await _examples.OpenCopyAsync(recipe.SourcePath, recipe.DisplayName, destinationPath, fromCard);
            if (IsDisposed)
            {
                return false;
            }

            if (created)
            {
                Close();
            }

            return created;
        }
        catch (Exception exception)
        {
            if (!IsDisposed)
            {
                ErrorMessage = exception.Message;
            }

            return false;
        }
        finally
        {
            if (IsDisposed)
            {
                _isBusy = false;
            }
            else
            {
                IsBusy = false;
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _examples.GuideChanged -= OnGuideChanged;
        _isBusy = false;
        _isOpen = false;
        _isComparisonOpen = false;
        _openCommand.RaiseCanExecuteChanged();
        _closeCommand.RaiseCanExecuteChanged();
        _createCopyCommand.RaiseCanExecuteChanged();
        _validateAllCommand.RaiseCanExecuteChanged();
        _saveCompatibilityReportCommand.RaiseCanExecuteChanged();
        _compareCompatibilityReportsCommand.RaiseCanExecuteChanged();
        _closeCompatibilityComparisonCommand.RaiseCanExecuteChanged();
    }

    public FrameworkElement CreateView() => LearningModule.CreateGallery(this, _examples);

    public IReadOnlyList<UIElement> CreatePreviews(int count) => LearningModule.CreatePreviews(Cards.Take(count));

    private void OnGuideChanged(object? sender, EventArgs e) => OnPropertyChanged(nameof(IsGuideChoosingExample));

    private bool IsDisposed => Volatile.Read(ref _disposed) != 0;
}
