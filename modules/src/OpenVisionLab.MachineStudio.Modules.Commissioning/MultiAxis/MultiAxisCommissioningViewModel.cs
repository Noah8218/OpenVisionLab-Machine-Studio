using System.Globalization;
using System.IO;
using System.Windows.Input;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Compilation;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.Scenarios;

namespace OpenVisionLab.MachineStudio.Modules.Commissioning.MultiAxis;

public sealed class MultiAxisCommissioningViewModel : ViewModelBase, IDisposable
{
    private readonly MultiAxisCommissioningRecipeEditorViewModel _recipe;
    private readonly MultiAxisCommissioningArtifactStore _artifactStore = new();
    private readonly Func<bool> _canValidateFromParent;
    private readonly Func<bool> _isOtherValidationRunning;
    private readonly Func<MachineProjectDocument> _getProject;
    private readonly Func<string?> _getProjectPath;
    private readonly Func<string> _serializeProject;
    private readonly Func<string, string>? _computeRunInput;
    private readonly Func<SimulationRuntimeConfiguration> _buildRuntime;
    private readonly TimeSpan _fixedStep;
    private readonly Func<Action, Task> _dispatchToUi;
    private readonly Action<string> _setStatus;
    private readonly Action<string> _log;
    private readonly Action<DeterministicCommissioningMismatch> _navigateToMismatch;
    private readonly Action<bool> _notifyParentPresentationChanged;
    private readonly Action<Exception> _onCommandException;
    private readonly MultiAxisCommissioningParticipant _validationParticipant = new();
    private DeterministicCommissioningResultHistoryEntry? _selectedHistoryEntry;
    private DeterministicCommissioningBaselineComparison? _baselineComparison;
    private bool _isValidationRunning;
    private int _completedRuns;
    private long _validationGeneration;
    private bool _disposed;

    public MultiAxisCommissioningViewModel(
        MultiAxisCommissioningRecipeEditorViewModel recipe,
        Func<bool> canValidateFromParent,
        Func<bool> isOtherValidationRunning,
        Func<MachineProjectDocument> getProject,
        Func<string?> getProjectPath,
        Func<string> serializeProject,
        Func<SimulationRuntimeConfiguration> buildRuntime,
        TimeSpan fixedStep,
        Func<Action, Task> dispatchToUi,
        Action<string> setStatus,
        Action<string> log,
        Action<DeterministicCommissioningMismatch> navigateToMismatch,
        Action<bool> notifyParentPresentationChanged,
        Action<Exception> onCommandException,
        Func<string, string>? computeRunInput = null)
    {
        _recipe = recipe ?? throw new ArgumentNullException(nameof(recipe));
        _canValidateFromParent = canValidateFromParent ?? throw new ArgumentNullException(nameof(canValidateFromParent));
        _isOtherValidationRunning = isOtherValidationRunning ?? throw new ArgumentNullException(nameof(isOtherValidationRunning));
        _getProject = getProject ?? throw new ArgumentNullException(nameof(getProject));
        _getProjectPath = getProjectPath ?? throw new ArgumentNullException(nameof(getProjectPath));
        _serializeProject = serializeProject ?? throw new ArgumentNullException(nameof(serializeProject));
        _computeRunInput = computeRunInput;
        _buildRuntime = buildRuntime ?? throw new ArgumentNullException(nameof(buildRuntime));
        _fixedStep = fixedStep;
        _dispatchToUi = dispatchToUi ?? throw new ArgumentNullException(nameof(dispatchToUi));
        _setStatus = setStatus ?? throw new ArgumentNullException(nameof(setStatus));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _navigateToMismatch = navigateToMismatch ?? throw new ArgumentNullException(nameof(navigateToMismatch));
        _notifyParentPresentationChanged = notifyParentPresentationChanged
            ?? throw new ArgumentNullException(nameof(notifyParentPresentationChanged));
        _onCommandException = onCommandException ?? throw new ArgumentNullException(nameof(onCommandException));
        _artifactStore.Reset(_getProject().Id);

        ValidateCommand = new AsyncRelayCommand(
            _ => RunValidationTask(),
            _ => CanValidate,
            _onCommandException,
            useCommandManagerRequery: false);
        AcceptBaselineCommand = new RelayCommand(
            _ => AcceptBaseline(),
            _ => CanAcceptBaseline,
            useCommandManagerRequery: false);
        ClearBaselineCommand = new RelayCommand(
            _ => ClearBaseline(),
            _ => CanClearBaseline,
            useCommandManagerRequery: false);
        NavigateToMismatchCommand = new RelayCommand(
            _ => NavigateToMismatch(),
            _ => CanNavigateToMismatch,
            useCommandManagerRequery: false);
    }

    public ICommand ValidateCommand { get; }
    public ICommand AcceptBaselineCommand { get; }
    public ICommand ClearBaselineCommand { get; }
    public ICommand NavigateToMismatchCommand { get; }

    public bool IsValidationRunning => _isValidationRunning;
    public bool IsValidationConfigurationEnabled => !_isValidationRunning;
    public bool CanValidate => !_disposed && !_isValidationRunning && _canValidateFromParent();
    public string ValidationStatusText => _isValidationRunning
        ? string.Format(
            CultureInfo.CurrentCulture,
            OpenVisionLanguageService.T("Axis.RecipeValidationRunning"),
            _completedRuns,
            _recipe.ValidationRepetitions)
        : LatestResult is null
            ? OpenVisionLanguageService.T("Axis.RecipeValidationReady")
            : LatestResult.IsSuccess
                ? string.Format(
                    CultureInfo.CurrentCulture,
                    OpenVisionLanguageService.T("Axis.RecipeValidationPassed"),
                    LatestResult.CompletedRuns)
                : OpenVisionLanguageService.T("Axis.RecipeValidationMismatch");
    public string ValidationResultText
    {
        get
        {
            if (LatestResult is null)
            {
                return OpenVisionLanguageService.T("Axis.RecipeValidationNoResult");
            }
            return HasDifference ? DifferenceTitle + " · " + DifferenceDetail : string.Empty;
        }
    }

    /// <summary>마지막 검증에서 처음 달라진 곳. 반복끼리 다르면 그것을, 아니면 기준과 다른 곳을 쓴다. 다른 곳이 없으면 null.</summary>
    internal DeterministicCommissioningMismatch? Difference => LatestResult?.FirstMismatch ?? _baselineComparison?.FirstMismatch;
    public bool HasDifference => !_isValidationRunning && Difference is not null;
    public string DifferenceTitle => Difference is not { } mismatch ? string.Empty
        : OpenVisionLanguageService.T(LatestResult?.FirstMismatch is null ? "Axis.RecipeBaselineMismatch" : "Axis.RecipeValidationMismatch")
            + (string.IsNullOrWhiteSpace(mismatch.TargetId) ? string.Empty : " · " + MultiAxisCommissioningRecipeEditorViewModel.AxisName(_getProject(), mismatch.TargetId));
    public string DifferenceDetail => Difference is not { } mismatch ? string.Empty
        : LatestResult?.FirstMismatch is null
            ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("MultiAxis.DifferenceDetail"), SecondsText(mismatch.TickIndex))
            : string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("MultiAxis.RepeatDetail"), mismatch.RunIndex, SecondsText(mismatch.TickIndex));
    internal string SecondsText(long tick) => (tick * _fixedStep.TotalSeconds).ToString("0.00", CultureInfo.CurrentCulture);
    /// <summary>마지막 결과가 지금 레시피의 것인지. 레시피를 고치면 거짓이 된다(기록은 남는다).</summary>
    public bool HasCurrentResult => LatestResult is not null && !RejectedStaleResult;
    public string EvidenceStatusText => _artifactStore.State switch
    {
        MultiAxisCommissioningArtifactState.MemoryOnly => OpenVisionLanguageService.T("Axis.RecipeEvidenceMemoryOnly"),
        MultiAxisCommissioningArtifactState.Saved => OpenVisionLanguageService.T("Axis.RecipeEvidenceSaved"),
        MultiAxisCommissioningArtifactState.Restored => OpenVisionLanguageService.T("Axis.RecipeEvidenceRestored"),
        MultiAxisCommissioningArtifactState.StaleRejected => OpenVisionLanguageService.T("Axis.RecipeEvidenceStale"),
        MultiAxisCommissioningArtifactState.SaveFailed => OpenVisionLanguageService.T("Axis.RecipeEvidenceSaveFailed"),
        _ => OpenVisionLanguageService.T("Axis.RecipeEvidenceNone")
    };
    public IReadOnlyList<DeterministicCommissioningResultHistoryEntry> ResultHistoryEntries
    {
        get
        {
            var entries = ResultHistory.Entries;
            if (entries.IsDefault) return Array.Empty<DeterministicCommissioningResultHistoryEntry>();
            // ImmutableArray를 IReadOnlyList로 돌려주면 읽을 때마다 새 상자 객체가 된다. 실행 중에는 스냅샷마다 이 값을 알리므로
            // 목록 상자(ItemsSource)가 매번 새 목록으로 보고 컬렉션 뷰를 다시 만든다. 같은 배열이면 처음 만든 상자를 돌려준다.
            if (_resultHistoryEntriesList is null || _resultHistoryEntriesSource != entries)
            {
                _resultHistoryEntriesSource = entries;
                _resultHistoryEntriesList = entries;
            }

            return _resultHistoryEntriesList;
        }
    }
    private System.Collections.Immutable.ImmutableArray<DeterministicCommissioningResultHistoryEntry> _resultHistoryEntriesSource;
    private IReadOnlyList<DeterministicCommissioningResultHistoryEntry>? _resultHistoryEntriesList;
    public DeterministicCommissioningResultHistoryEntry? SelectedHistoryEntry
    {
        get => _selectedHistoryEntry;
        set
        {
            if (SetProperty(ref _selectedHistoryEntry, value))
            {
                RaiseChanged();
            }
        }
    }
    public bool CanAcceptBaseline => !_disposed && !_isValidationRunning
        && !_isOtherValidationRunning()
        && SelectedHistoryEntry?.Reference is not null;
    public bool CanClearBaseline => !_disposed && !_isValidationRunning
        && !_isOtherValidationRunning()
        && AcceptedBaseline is not null;
    public bool CanNavigateToMismatch => !_disposed && !_isValidationRunning
        && !_isOtherValidationRunning()
        && !string.IsNullOrWhiteSpace(Difference?.TargetId);
    public string HistoryStatusText => ResultHistory.Entries.IsDefaultOrEmpty
        ? OpenVisionLanguageService.T("Axis.RecipeHistoryEmpty")
        : string.Format(
            CultureInfo.CurrentCulture,
            OpenVisionLanguageService.T("Axis.RecipeHistorySummary"),
            ResultHistory.Entries.Length,
            DeterministicMultiAxisCommissioningResultHistory.MaximumEntries);
    public string BaselineStatusText
    {
        get
        {
            if (AcceptedBaseline is null)
            {
                return OpenVisionLanguageService.T("Axis.RecipeBaselineNone");
            }
            return OpenVisionLanguageService.T(_baselineComparison is null ? "Axis.RecipeBaselineAccepted"
                : _baselineComparison.IsMatch ? "Axis.RecipeBaselineMatch" : "Axis.RecipeBaselineMismatch");
        }
    }

    internal DeterministicMultiAxisCommissioningResultPackage? LatestResult => _artifactStore.LatestResult;
    internal DeterministicMultiAxisCommissioningBaseline? AcceptedBaseline => _artifactStore.AcceptedBaseline;
    internal DeterministicMultiAxisCommissioningResultHistory ResultHistory => _artifactStore.History;
    internal DeterministicCommissioningBaselineComparison? BaselineComparison => _baselineComparison;
    internal bool HasRestoredResult => _artifactStore.HasRestoredResult;
    internal bool RejectedStaleResult =>
        _artifactStore.State == MultiAxisCommissioningArtifactState.StaleRejected;
    internal bool HasLatestResult => LatestResult is not null;
    internal Task? ValidationTask => _validationParticipant.CurrentTask;

    internal Task<MultiAxisCommissioningParticipantResult> ObserveAsync(TimeSpan timeout) =>
        _validationParticipant.ObserveAsync(timeout);

    public void Reset()
    {
        if (_disposed)
        {
            return;
        }

        InvalidateValidationContext();
        _artifactStore.Reset(_getProject().Id);
        _selectedHistoryEntry = null;
        _baselineComparison = null;
        _isValidationRunning = false;
        _completedRuns = 0;
        RaiseChanged(invalidateCommands: false);
    }

    public void Restore()
    {
        if (_disposed)
        {
            return;
        }

        InvalidateValidationContext();
        var project = _getProject();
        _selectedHistoryEntry = null;
        _baselineComparison = null;
        _isValidationRunning = false;
        _completedRuns = 0;
        var projectPath = _getProjectPath();
        _artifactStore.Restore(project.Id, projectPath, CreateArtifactContext);
        _selectedHistoryEntry = ResultHistory.Entries.LastOrDefault();
        _completedRuns = LatestResult?.CompletedRuns ?? 0;
        if (_artifactStore.HasRestoredResult)
        {
            _baselineComparison = AcceptedBaseline?.CompareTo(LatestResult);
            _log("Saved commissioning validation result restored");
        }
        else if (_artifactStore.State == MultiAxisCommissioningArtifactState.StaleRejected)
        {
            _log("Saved commissioning validation result rejected because project or recipe changed");
        }
        RaiseChanged();
    }

    public void RelinkProjectPath(string projectPath)
    {
        if (_disposed)
        {
            return;
        }

        _artifactStore.RelinkProjectPath(projectPath);
    }

    public void PersistResult()
    {
        if (_disposed)
        {
            return;
        }

        PersistResultAt(_getProjectPath());
    }

    private void PersistResultAt(string? targetPath)
    {
        var errorDetail = _artifactStore.Persist(targetPath, CreateArtifactContext);
        if (errorDetail is not null)
        {
            _log($"Commissioning evidence save failed · {errorDetail}");
        }
        RaiseChanged();
    }

    public void PersistForProjectPath(string projectPath)
    {
        if (_disposed)
        {
            return;
        }

        RelinkProjectPath(projectPath);
        PersistResultAt(projectPath);
    }

    internal void NotifyRuntimeChanged(bool invalidateCommands = true)
    {
        if (_disposed)
        {
            return;
        }

        RaiseChanged(invalidateCommands);
    }

    internal void NotifyRecipeChanged(bool invalidateCommands = true)
    {
        if (_disposed)
        {
            return;
        }

        InvalidateValidationContext();
        _artifactStore.InvalidateContextIfResult();
        _baselineComparison = null;
        RaiseChanged(invalidateCommands);
    }

    internal void InvalidateContextIfResult()
    {
        if (_disposed)
        {
            return;
        }

        if (LatestResult is null && !_isValidationRunning)
        {
            return;
        }

        InvalidateValidationContext();
        if (LatestResult is null)
        {
            RaiseChanged();
            return;
        }

        _artifactStore.InvalidateContextIfResult();
        _baselineComparison = null;
        RaiseChanged();
    }

    internal void RefreshLocalization()
    {
        if (_disposed)
        {
            return;
        }

        RaiseChanged(invalidateCommands: false);
    }

    internal void CancelValidation()
    {
        if (_disposed)
        {
            return;
        }

        InvalidateValidationContext();
    }

    internal void InvalidateCommands()
    {
        RaiseCanExecuteChanged(ValidateCommand);
        RaiseCanExecuteChanged(AcceptBaselineCommand);
        RaiseCanExecuteChanged(ClearBaselineCommand);
        RaiseCanExecuteChanged(NavigateToMismatchCommand);
    }

    private Task<MultiAxisCommissioningParticipantResult> RunValidationTask() =>
        _validationParticipant.TrackAsync(ValidateAsync);

    private async Task<MultiAxisCommissioningParticipantResult> ValidateAsync(
        CancellationToken cancellationToken)
    {
        var validationGeneration = Volatile.Read(ref _validationGeneration);
        var project = _getProject();
        if (!CanValidate || project.MultiAxisCommissioningRecipe is not { } recipe)
        {
            return new(MultiAxisCommissioningParticipantOutcome.Idle);
        }

        SimulationRuntimeConfiguration runtime;
        try
        {
            runtime = _buildRuntime();
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException)
        {
            await DispatchPresentationAsync(validationGeneration, () =>
            {
                _setStatus(OpenVisionLanguageService.T("Axis.RecipeValidationRejected"));
                _log($"Commissioning validation rejected · {exception.Message}");
            });
            return new(MultiAxisCommissioningParticipantOutcome.Failed, Exception: exception);
        }

        var projectJson = _serializeProject();
        var runInputSha256 = _computeRunInput?.Invoke(projectJson);
        var projectPath = _getProjectPath()
            ?? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, $"unsaved-{project.Id}.ovmachine"));
        await DispatchPresentationAsync(validationGeneration, () =>
        {
            _artifactStore.SetLatestResult(null);
            _completedRuns = 0;
            SetValidationRunning(true);
            _setStatus(OpenVisionLanguageService.T("Axis.RecipeValidationStarted"));
            _log($"Commissioning repeat validation started · {recipe.ValidationRepetitions} run(s)");
        });
        try
        {
            var result = await new DeterministicMultiAxisCommissioningRunner().RunAsync(
                runtime,
                project.Id,
                project.Name,
                projectPath,
                projectJson,
                recipe,
                _fixedStep,
                runIndex => UpdateProgressAsync(validationGeneration, runIndex),
                cancellationToken);
            if (runInputSha256 is not null)
            {
                result = result with
                {
                    RunInputIdentityV1 = ProjectRunInputIdentityV1.Create(runInputSha256, result.ProjectId, result.EvidenceHash)
                };
            }

            await DispatchPresentationAsync(validationGeneration, () =>
            {
                _artifactStore.SetLatestResult(result);
                _artifactStore.AppendHistory(result, DateTimeOffset.UtcNow);
                SelectedHistoryEntry = ResultHistory.Entries[^1];
                _baselineComparison = AcceptedBaseline?.CompareTo(result);
                _setStatus(result.IsSuccess
                    ? OpenVisionLanguageService.T("Axis.RecipeValidationPassedStatus")
                    : OpenVisionLanguageService.T("Axis.RecipeValidationMismatchStatus"));
                _log(
                    result.IsSuccess
                        ? $"Commissioning repeat validation passed · {result.CompletedRuns} run(s) · {ShortHash(result.EvidenceHash)}"
                        : $"Commissioning repeat validation mismatch · run {result.FirstMismatch?.RunIndex} · {result.FirstMismatch?.EvidenceKind} · Tick {result.FirstMismatch?.TickIndex}");
                PersistResult();
            });
            return new(MultiAxisCommissioningParticipantOutcome.Completed, result);
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
        {
            await DispatchPresentationAsync(validationGeneration, () =>
            {
                _setStatus(OpenVisionLanguageService.T("Axis.RecipeValidationRejected"));
                _log($"Commissioning repeat validation rejected · {exception.Message}");
            });
            return new(MultiAxisCommissioningParticipantOutcome.Failed, Exception: exception);
        }
        finally
        {
            await DispatchPresentationAsync(validationGeneration, () => SetValidationRunning(false));
        }
    }

    private Task DispatchPresentationAsync(long validationGeneration, Action action) => _dispatchToUi(() =>
    {
        if (!_disposed && Volatile.Read(ref _validationGeneration) == validationGeneration)
        {
            action();
        }
    });

    private Task UpdateProgressAsync(long validationGeneration, int completedRuns) =>
        DispatchPresentationAsync(validationGeneration, () =>
        {
            _completedRuns = completedRuns;
            RaiseChanged();
        });

    private void InvalidateValidationContext()
    {
        Interlocked.Increment(ref _validationGeneration);
        _validationParticipant.Cancel();
        _isValidationRunning = false;
        _completedRuns = 0;
    }

    private void AcceptBaseline()
    {
        var baseline = SelectedHistoryEntry?.Reference;
        if (baseline is null || !baseline.HasValidEvidenceHash())
        {
            return;
        }

        _artifactStore.SetAcceptedBaseline(baseline);
        _baselineComparison = baseline.CompareTo(LatestResult);
        _setStatus(OpenVisionLanguageService.T("Axis.RecipeBaselineAcceptedStatus"));
        _log($"Commissioning baseline accepted · {ShortHash(baseline.EvidenceHash)}");
        PersistResult();
    }

    private void ClearBaseline()
    {
        _baselineComparison = null;
        var errorDetail = _artifactStore.ClearBaseline(_getProjectPath());
        if (errorDetail is not null)
        {
            _log($"Commissioning baseline clear failed · {errorDetail}");
        }
        _setStatus(OpenVisionLanguageService.T("Axis.RecipeBaselineClearedStatus"));
        RaiseChanged();
    }

    private void NavigateToMismatch()
    {
        if (Difference is { } mismatch
            && !string.IsNullOrWhiteSpace(mismatch.TargetId))
        {
            _navigateToMismatch(mismatch);
        }
    }

    private void SetValidationRunning(bool value)
    {
        _isValidationRunning = value;
        RaiseChanged();
    }

    private void RaiseChanged(bool invalidateCommands = true)
    {
        OnPropertyChanged(nameof(IsValidationRunning));
        OnPropertyChanged(nameof(IsValidationConfigurationEnabled));
        OnPropertyChanged(nameof(CanValidate));
        OnPropertyChanged(nameof(ValidationStatusText));
        OnPropertyChanged(nameof(ValidationResultText));
        OnPropertyChanged(nameof(HasDifference));
        OnPropertyChanged(nameof(DifferenceTitle));
        OnPropertyChanged(nameof(DifferenceDetail));
        OnPropertyChanged(nameof(EvidenceStatusText));
        OnPropertyChanged(nameof(ResultHistoryEntries));
        OnPropertyChanged(nameof(SelectedHistoryEntry));
        OnPropertyChanged(nameof(HistoryStatusText));
        OnPropertyChanged(nameof(BaselineStatusText));
        OnPropertyChanged(nameof(CanAcceptBaseline));
        OnPropertyChanged(nameof(CanClearBaseline));
        OnPropertyChanged(nameof(CanNavigateToMismatch));
        if (invalidateCommands)
        {
            InvalidateCommands();
        }
        _notifyParentPresentationChanged(invalidateCommands);
    }

    private MultiAxisCommissioningArtifactContext? CreateArtifactContext()
    {
        var project = _getProject();
        if (project.MultiAxisCommissioningRecipe is not { } recipe)
        {
            return null;
        }

        var projectJson = _serializeProject();
        return new MultiAxisCommissioningArtifactContext(
            project.Id,
            projectJson,
            _fixedStep,
            recipe,
            _computeRunInput?.Invoke(projectJson));
    }

    private static string ShortHash(string hash) => hash.Length <= 12 ? hash : hash[..12];

    private static void RaiseCanExecuteChanged(ICommand command)
    {
        switch (command)
        {
            case AsyncRelayCommand asyncCommand:
                asyncCommand.RaiseCanExecuteChanged();
                break;
            case RelayCommand relayCommand:
                relayCommand.RaiseCanExecuteChanged();
                break;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _validationParticipant.Dispose();
        _recipe.Dispose();
        InvalidateCommands();
    }
}
