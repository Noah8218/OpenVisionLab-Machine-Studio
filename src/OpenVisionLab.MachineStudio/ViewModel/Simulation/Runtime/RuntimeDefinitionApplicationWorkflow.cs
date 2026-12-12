using System.Globalization;
using System.IO;
using OpenVisionLab.Machine.Core.Devices;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Infrastructure.Vision;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Commands;
using OpenVisionLab.Machine.Simulation.Compilation;
using OpenVisionLab.Machine.Simulation.Engine;

namespace OpenVisionLab.MachineStudio.ViewModel;

internal enum RuntimeDefinitionApplicationOutcome
{
    Applied,
    CompilationRejected,
    EngineRejected
}

internal sealed record RuntimeDefinitionApplicationResult(
    RuntimeDefinitionApplicationOutcome Outcome,
    string? CompilationDetail,
    SimulationCommandResult? CommandResult)
{
    internal bool IsAccepted => Outcome == RuntimeDefinitionApplicationOutcome.Applied;

    /// <summary>컴파일이 거절됐을 때의 정렬된 오류 목록. 상태 줄은 첫 항목만 사람이 읽는 말로 보인다(<see cref="RuntimeDefinitionRejectionText"/>).</summary>
    internal IReadOnlyList<MachineProjectRuntimeCompilationError> CompilationErrors { get; init; } = [];
}

/// <summary>
/// Compiles an authored project and applies its validated runtime definition
/// to the live simulation engine. Project lifecycle and presentation remain in
/// MainViewModel.
/// </summary>
internal sealed class RuntimeDefinitionApplicationWorkflow
{
    private readonly ISimulationEngine _engine;
    private readonly MachineProjectRuntimeCompiler _compiler;
    private readonly Func<string?>? _getProjectPath;
    private readonly string? _buildIdentity;
    private readonly Func<bool>? _getUseVirtualGenerator;
    private ConditionInputs? _conditionInputs;
    private int? _appliedSampleFolderRevision;

    // Reconnecting an identical pack changes its path, but leaves the recipe and its undo history intact.
    internal bool SampleFolderChanged => _appliedSampleFolderRevision is { } applied &&
        applied != IndustrialSampleLibrary.PreferenceRevision;

    private sealed record CameraAsset(string CameraId, string DisplayFile, string RelativePath);
    private sealed record AssetStamp(long Length, DateTime LastWrite, DateTime Created);
    private sealed record ConditionInputs(MachineProjectDocument Project, long Revision, string? Path, int SampleFolderRevision,
        CameraAsset[] Assets, AssetStamp?[] Stamps, MachineProjectRuntimeCompilationResult? Compilation,
        CameraAsset? InvalidAsset, bool Missing);

    internal RuntimeDefinitionApplicationWorkflow(
        ISimulationEngine engine,
        TimeSpan fixedStep, Func<string?>? getProjectPath = null, string? buildIdentity = null, Func<bool>? getUseVirtualGenerator = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _compiler = new MachineProjectRuntimeCompiler(fixedStep);
        _getProjectPath = getProjectPath;
        _buildIdentity = buildIdentity;
        _getUseVirtualGenerator = getUseVirtualGenerator;
    }

    /// <param name="recordedProject">실행 기록에 "당시 설정"으로 남길 문서. null이면 project. 저장 이미지 재실행은 카메라 입력만 바꾼 사본을 project로, 레시피 원본을 여기로 넘긴다.</param>
    internal async Task<RuntimeDefinitionApplicationResult> ApplyAsync(
        MachineProjectDocument? project, MachineProjectDocument? recordedProject = null)
    {
        var projectPath = _getProjectPath?.Invoke();
        int folderRevision = IndustrialSampleLibrary.PreferenceRevision;
        var compilation = ImageSetJudgmentPreparer.CompileProject(_compiler, project, projectPath, _buildIdentity, mockGenerator: _getUseVirtualGenerator?.Invoke() == true, recordedProject: recordedProject);
        if (!compilation.IsSuccess)
        {
            return new(
                RuntimeDefinitionApplicationOutcome.CompilationRejected,
                FormatCompilationErrors(compilation),
                null) { CompilationErrors = compilation.Errors };
        }

        var commandResult = await _engine.EnqueueCommandAsync(
            new ConfigureRuntimeCommand(compilation.Configuration!, project?.Id));
        if (commandResult.IsAccepted)
            _appliedSampleFolderRevision = project?.Devices.Any(device => IndustrialSampleLibrary.ActiveSelection(device.Camera) is not null) == true
                ? folderRevision : null;
        return commandResult.IsAccepted
            ? new(
                RuntimeDefinitionApplicationOutcome.Applied,
                null,
                commandResult)
            : new(
                RuntimeDefinitionApplicationOutcome.EngineRejected,
                null,
                commandResult);
    }

    /// <summary>실행 전 점검용: <see cref="ApplyAsync"/>와 같은 입력(저장 경로 · 이미지 세트 판정 · 높이 자산)으로 컴파일만 한다. 엔진에는 적용하지 않는다.</summary>
    internal MachineProjectRuntimeCompilationResult Compile(MachineProjectDocument? project) =>
        ImageSetJudgmentPreparer.CompileProject(_compiler, project, _getProjectPath?.Invoke(), _buildIdentity, mockGenerator: _getUseVirtualGenerator?.Invoke() == true);

    internal (SimulationRuntimeConfiguration? Configuration, string Error) CompileConditionTargets(
        MachineProjectDocument project, long revision, bool refreshAssets)
    {
        string? path = _getProjectPath?.Invoke();
        var previous = _conditionInputs;
        bool sameDocument = previous is not null && ReferenceEquals(previous.Project, project)
            && previous.Revision == revision && previous.SampleFolderRevision == IndustrialSampleLibrary.PreferenceRevision
            && string.Equals(previous.Path, path, StringComparison.OrdinalIgnoreCase);
        var assets = sameDocument ? previous!.Assets : ConditionAssets(project).Distinct().ToArray();
        var stamps = ReadAssetStamps(path, assets);
        // Selection changes only read file metadata. Opening the panel also checks asset contents and replaces the cached configuration.
        if (refreshAssets || !sameDocument || !stamps.SequenceEqual(previous!.Stamps))
        {
            var invalidIndex = Array.FindIndex(stamps, stamp => stamp is null);
            var invalid = invalidIndex < 0 ? null : assets[invalidIndex];
            bool missing = invalid is not null;
            MachineProjectRuntimeCompilationResult? compilation = null;
            if (invalid is null)
            {
                var judgments = ImageSetJudgmentPreparer.Prepare(project, path, recheckFiles: refreshAssets);
                var failed = judgments.FirstOrDefault(item => item.Judgment.NotMeasurableReason is
                    "Missing" or "Unreadable" or "PathInvalid" or "ContentChanged" or "DecodeFailed" or "FileTooLarge");
                if (failed is not null)
                {
                    invalid = assets.FirstOrDefault(item => item.CameraId == failed.CameraId && item.DisplayFile == failed.File);
                    missing = failed.Judgment.NotMeasurableReason == "Missing";
                }
                if (invalid is null)
                {
                    compilation = ImageSetJudgmentPreparer.CompileProject(_compiler, project, path, _buildIdentity,
                        mockGenerator: _getUseVirtualGenerator?.Invoke() == true, preparedJudgments: judgments);
                    if (compilation.Errors.FirstOrDefault() is { AssetFile: { } file } error)
                        invalid = new(error.TargetId!, Path.GetFileName(file), file);
                }
            }
            _conditionInputs = new(project, revision, path, IndustrialSampleLibrary.PreferenceRevision, assets, stamps, compilation, invalid, missing);
        }

        var current = _conditionInputs!;
        if (current.InvalidAsset is { } asset)
        {
            string name = RunResultSummaryViewModel.CameraName(project, asset.CameraId);
            return (null, string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(
                current.Missing ? "Sim.Conditions.AssetMissing" : "Sim.Conditions.AssetInvalid"), name, asset.DisplayFile));
        }
        return current.Compilation?.Errors.FirstOrDefault() is { } rejection
            ? (null, RuntimeDefinitionRejectionText.Reason(project, rejection, logged: false))
            : (current.Compilation?.Configuration, string.Empty);
    }

    private static IEnumerable<CameraAsset> ConditionAssets(MachineProjectDocument project)
    {
        foreach (var device in project.Devices.Where(device => device.Kind == DeviceKind.Camera && device.Camera is not null))
        {
            var camera = device.Camera!;
            if (camera.SingleImageSource is { } source)
                yield return new(device.Id, Path.GetFileName(source.SourceRelativePath), source.SourceRelativePath);
            if (!OpenVisionLab.Machine.Simulation.Engine.AcquisitionRuntime.IsAvailable || camera.ImageSetId is not { } setId) continue;
            var set = project.ImageSets?.FirstOrDefault(candidate => candidate?.Id == setId);
            if (set is null) continue;
            foreach (var item in set.GetRunItems(camera.ImageSetRunInput))
            {
                yield return new(device.Id, Path.GetFileName(item.File), $"{set.Folder}/{item.File}");
                if (set.Generation is not null && item.GenerationOutput?.Raster is { ValueKind: System.Text.Json.JsonValueKind.Object } raster
                    && raster.TryGetProperty("MaskFile", out var mask) && mask.ValueKind == System.Text.Json.JsonValueKind.String
                    && mask.GetString() is { Length: > 0 } maskFile)
                    yield return new(device.Id, Path.GetFileName(maskFile), $"{set.Folder}/{maskFile}");
            }
        }
    }

    private static AssetStamp?[] ReadAssetStamps(string? path, CameraAsset[] assets)
    {
        if (assets.Length == 0 || path is null) return new AssetStamp?[assets.Length];
        ProjectAssetPathResolver resolver;
        try { resolver = new(Path.GetDirectoryName(Path.GetFullPath(path))!); }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException)
        { return new AssetStamp?[assets.Length]; }

        return assets.Select(asset =>
        {
            try
            {
                var info = new FileInfo(resolver.ResolveExistingFile(asset.RelativePath).FullPath);
                return info.Exists ? new AssetStamp(info.Length, info.LastWriteTimeUtc, info.CreationTimeUtc) : null;
            }
            catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException)
            { return null; }
        }).ToArray();
    }

    private static string FormatCompilationErrors(
        MachineProjectRuntimeCompilationResult compilation) =>
        string.Join(
            "; ",
            compilation.Errors.Select(error =>
                $"{error.Code}({error.TargetId ?? "project"}): {error.Message}"));
}
