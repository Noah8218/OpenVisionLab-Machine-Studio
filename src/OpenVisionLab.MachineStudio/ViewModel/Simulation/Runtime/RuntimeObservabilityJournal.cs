using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using OpenVisionLab;
using OpenVisionLab.Logging;
using OpenVisionLab.MachineStudio.Models.Simulation;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal sealed class RuntimeObservabilityJournal
{
    private readonly int _logMessageRetentionLimit;
    private readonly int _diagnosticRetentionLimit;
    private readonly ILogger _logger;
    private readonly Func<(TimeSpan SimulationTime, long TickIndex)> _getRuntimeCoordinates;
    private readonly ObservableCollection<string> _logMessages = new();
    private readonly ConcurrentQueue<SimulationOperationalDiagnostic> _operationalDiagnostics = new();

    internal RuntimeObservabilityJournal(
        int logMessageRetentionLimit,
        int diagnosticRetentionLimit,
        ILogger? logger = null,
        Func<(TimeSpan SimulationTime, long TickIndex)>? getRuntimeCoordinates = null)
    {
        if (logMessageRetentionLimit <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(logMessageRetentionLimit));
        }

        if (diagnosticRetentionLimit <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(diagnosticRetentionLimit));
        }

        _logMessageRetentionLimit = logMessageRetentionLimit;
        _diagnosticRetentionLimit = diagnosticRetentionLimit;
        _logger = logger ?? new ConsoleLogger();
        _getRuntimeCoordinates = getRuntimeCoordinates ?? (() => (TimeSpan.Zero, 0));
        LogMessages = new ReadOnlyObservableCollection<string>(_logMessages);
    }

    internal ReadOnlyObservableCollection<string> LogMessages { get; }

    internal IReadOnlyList<SimulationOperationalDiagnostic> OperationalDiagnostics =>
        _operationalDiagnostics.ToArray();

    internal (TimeSpan SimulationTime, long TickIndex) CurrentCoordinates =>
        _getRuntimeCoordinates();

    internal void Log(string category, string message)
    {
        var coordinates = CurrentCoordinates;
        Append(coordinates.SimulationTime, category, message, coordinates.TickIndex);
    }

    internal void Append(TimeSpan time, string category, string message) =>
        Append(time, category, message, CurrentCoordinates.TickIndex);

    internal void Append(
        TimeSpan time,
        string category,
        string message,
        long tickIndex,
        SimulationOperationalDiagnostic? diagnostic = null,
        string? displayMessage = null)
    {
        Record(
            diagnostic ?? new SimulationOperationalDiagnostic(
                DateTimeOffset.UtcNow,
                SimulationOperationalDiagnosticKind.RuntimeMessage,
                SeverityForCategory(category),
                "MachineStudio",
                category,
                message,
                tickIndex,
                time,
                category));

        var localizedCategory = OpenVisionLanguageService.T(
            $"Runtime.Category.{category}",
            category,
            category);
        // displayMessage는 호출한 쪽이 레시피 이름으로 옮긴 화면 문구다(예: 이미지 생성 실패, ImageGenerationEventText).
        // 화면 줄에는 그 문구만 쓰고, 콘솔 · 파일 로그 줄에는 지원용으로 엔진 원문(카메라 · 촬영 ID, 오류 코드)을 덧붙인다.
        var line = $"[{time:hh\\:mm\\:ss\\.fff}] {localizedCategory} · {displayMessage ?? SimulationLogEntry.LocalizeMessage(message)}";
        _logMessages.Add(line);
        while (_logMessages.Count > _logMessageRetentionLimit)
        {
            _logMessages.RemoveAt(0);
        }

        var logLine = displayMessage is null ? line : line + " | " + message;
        _logger.Log(logLine);

        // 파일 로그(CONFIG\LOG)는 알람 · 경고와 실행 제어 기록("Simulation": 시작 · 일시 정지 · 정지 · 거부)만 남긴다.
        // 틱마다 나오는 일반 이벤트까지 남기면 파일이 커지고 문제 줄을 찾기 어렵다.
        var severity = diagnostic?.Severity ?? SeverityForCategory(category);
        if (severity == SimulationLogSeverity.Alarm) StudioLog.Write("ALARM", logLine);
        else if (severity == SimulationLogSeverity.Warning) StudioLog.Write("WARN", logLine);
        else if (category == "Simulation") StudioLog.Write("RUN", logLine);
    }

    internal void Record(
        SimulationOperationalDiagnostic diagnostic,
        bool writeToLogger = false)
    {
        _operationalDiagnostics.Enqueue(diagnostic);
        while (_operationalDiagnostics.Count > _diagnosticRetentionLimit)
        {
            _operationalDiagnostics.TryDequeue(out _);
        }

        if (writeToLogger)
        {
            _logger.Log(diagnostic.ToDiagnosticLine());
        }
    }

    internal static SimulationLogSeverity SeverityForEvent(string code, string category) =>
        code is "AutomaticExternalInspectionTimedOut" or "AutomaticExternalInspectionFailedClosed" or "ImageGenerationTimedOut" or "ImageGenerationFailed" ? SimulationLogSeverity.Alarm : SeverityForCategory(category);

    internal static SimulationLogSeverity SeverityForCategory(string category) =>
        category switch
        {
            "Error" or "Fault" => SimulationLogSeverity.Alarm,
            "Warning" => SimulationLogSeverity.Warning,
            "Recovery" => SimulationLogSeverity.Recovery,
            _ => SimulationLogSeverity.Info
        };
}
