using System.ComponentModel;
using System.IO;
using OpenVisionLab;
using OpenVisionLab.Machine.Core.History;
using OpenVisionLab.Machine.Extensibility;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal sealed class RunPairReportViewModel : ViewModelBase, IDisposable
{
    private readonly RunAnalysisViewModel _history;
    private readonly Func<bool, string?> _chooseFile;
    private readonly Action<RunPairReportPreview> _show;
    private readonly CancellationTokenSource _lifetime = new();
    private long _selectionVersion;
    private string? _statusKey;
    private string? _statusRole;
    private bool _busy;
    private bool _disposed;

    public RunPairReportViewModel(RunAnalysisViewModel history, Func<bool, string?> chooseFile, Action<RunPairReportPreview> show)
    {
        _history = history;
        _chooseFile = chooseFile;
        _show = show;
        SaveCommand = new AsyncRelayCommand(_ => SaveAsync(), _ => CanSave(), Fail, useCommandManagerRequery: false);
        OpenCommand = new AsyncRelayCommand(_ => OpenAsync(), _ => !_disposed && !_busy, Fail, useCommandManagerRequery: false);
        _history.PropertyChanged += HistoryChanged;
        OpenVisionLanguageService.LanguageChanged += LanguageChanged;
    }

    public AsyncRelayCommand SaveCommand { get; }
    public AsyncRelayCommand OpenCommand { get; }

    public string StatusText
    {
        get
        {
            if (_statusKey is not null)
                return _statusRole is null ? T(_statusKey) : T(_statusRole) + " · " + T(_statusKey);
            if (!TrySelection(out var selection)) return T("RunPairReport.ChoosePair");
            string? missingRole = MissingOriginalRole(selection);
            return missingRole is null ? string.Empty : T(missingRole) + " · " + T("Camera.FrameBytesUnavailable");
        }
    }

    private bool CanSave() => !_disposed && !_busy && !_history.IsBusy && TrySelection(out var pick) && MissingOriginalRole(pick) is null;

    private async Task SaveAsync()
    {
        if (!TrySelection(out var pick)) return;
        // 보고서 파일 형식은 확장 모듈이 맡는다. 모듈이 없으면(공개판) 저장 · 열기 단추를 만들지 않으므로(IsAvailable) 여기 오지 않는다.
        if (Service is not { } service) return;
        long version = _selectionVersion;
        SetBusy(true);
        try
        {
            string? path = _chooseFile(true);
            if (_disposed || path is null) return;
            if (version != _selectionVersion || _history.IsBusy || !TrySelection(out var current) || !SameSelection(pick, current))
            {
                Report("RunPairReport.SelectionChanged");
                return;
            }

            CheckExtension(path);
            // Snapshot on the UI thread before handing the two report-owned buffers to the worker.
            var report = service.Create(pick.Compared, pick.ComparedCapture, pick.Selected, pick.SelectedCapture);
            CancellationToken token = _lifetime.Token;
            await Task.Run(() =>
            {
                _ = RunPairReportDecoder.Decode(report, token);
                service.Write(path, report, token);
            }, token);
            if (!_disposed) Report("RunPairReport.Saved");
        }
        finally { SetBusy(false); }
    }

    private async Task OpenAsync()
    {
        if (Service is not { } service) return;
        SetBusy(true);
        try
        {
            string? path = _chooseFile(false);
            if (_disposed || path is null) return;
            CheckExtension(path);
            CancellationToken token = _lifetime.Token;
            var preview = await Task.Run(() => RunPairReportDecoder.Decode(service.Read(path, token), token), token);
            if (_disposed || token.IsCancellationRequested) return;
            _show(preview);
            Report(null);
        }
        finally { SetBusy(false); }
    }

    private bool TrySelection(out Selection pick)
    {
        pick = default;
        if (_history.ComparedRun?.Record is not { } compared || _history.Selected?.Record is not { } selected
            || !_history.HasComparison || compared.Id == selected.Id || compared.RecipeId != selected.RecipeId
            || _history.ComparedCaptureThumbnail?.Record is not { } comparedCapture
            || _history.SelectedCaptureThumbnail?.Record is not { } selectedCapture
            || !compared.Captures.Any(c => ReferenceEquals(c, comparedCapture))
            || !selected.Captures.Any(c => ReferenceEquals(c, selectedCapture)))
            return false;
        pick = new(compared, comparedCapture, selected, selectedCapture);
        return true;
    }

    private static string? MissingOriginalRole(Selection pick)
    {
        if (pick.ComparedCapture.Pixels is not { Length: > 0 }) return "RunHistory.ComparisonRun";
        if (pick.SelectedCapture.Pixels is not { Length: > 0 }) return "RunHistory.SelectedRun";
        return null;
    }

    private static bool SameSelection(Selection a, Selection b) =>
        ReferenceEquals(a.Compared, b.Compared) && ReferenceEquals(a.Selected, b.Selected)
        && ReferenceEquals(a.ComparedCapture, b.ComparedCapture) && ReferenceEquals(a.SelectedCapture, b.SelectedCapture);

    private static void CheckExtension(string path)
    {
        if (!string.Equals(Path.GetExtension(path), ".ovrunpair", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
    }

    private void Fail(Exception exception)
    {
        if (_disposed) return;
        string key = exception.Data["reason"] switch
        {
            "missingOriginal" => "Camera.FrameBytesUnavailable",
            "hashMismatch" => "RunPairReport.HashMismatch",
            "unsupportedVersion" => "RunPairReport.Version",
            "unsupportedEncoding" or "decodeFailed" => "Camera.FrameUnsupported",
            _ => exception is UnauthorizedAccessException || (exception is IOException && exception is not InvalidDataException)
                ? "RunPairReport.FileError" : "RunPairReport.Invalid",
        };
        string? role = exception.Data["role"] switch
        {
            "compared" => "RunHistory.ComparisonRun",
            "selected" => "RunHistory.SelectedRun",
            _ => null,
        };
        Report(key, role);
    }

    private void HistoryChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(RunAnalysisViewModel.Selected) or nameof(RunAnalysisViewModel.ComparedRun)
            or nameof(RunAnalysisViewModel.SelectedCaptureThumbnail) or nameof(RunAnalysisViewModel.ComparedCaptureThumbnail)
            or nameof(RunAnalysisViewModel.IsBusy))
        {
            _selectionVersion++;
            if (!_busy && args.PropertyName != nameof(RunAnalysisViewModel.IsBusy))
            {
                _statusKey = null;
                _statusRole = null;
            }
            Invalidate();
        }
    }

    private void LanguageChanged(object? sender, EventArgs args) => OnPropertyChanged(nameof(StatusText));

    private void Report(string? key, string? role = null)
    {
        _statusKey = key;
        _statusRole = role;
        OnPropertyChanged(nameof(StatusText));
    }

    private void SetBusy(bool value) { _busy = value; Invalidate(); }

    private void Invalidate()
    {
        OnPropertyChanged(nameof(StatusText));
        SaveCommand.RaiseCanExecuteChanged();
        OpenCommand.RaiseCanExecuteChanged();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _history.PropertyChanged -= HistoryChanged;
        OpenVisionLanguageService.LanguageChanged -= LanguageChanged;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private static IRunPairReportService? Service => MachineModules.Current.Get<IRunPairReportService>();

    /// <summary>비교 보고서 모듈이 올라왔는지. 없으면(공개판) 화면이 저장 · 열기 단추를 숨긴다(사용자 결정 2026-12-09).</summary>
    public static bool IsAvailable => Service is not null;

    private static string T(string key) => OpenVisionLanguageService.T(key);

    private readonly record struct Selection(MachineRunRecord Compared, RunCaptureRecord ComparedCapture,
        MachineRunRecord Selected, RunCaptureRecord SelectedCapture);
}
