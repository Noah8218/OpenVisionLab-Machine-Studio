using System.IO;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Compilation;
using OpenVisionLab.Specimens;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// Owns the guarded transaction that validates and applies an authored
/// project to the live simulation runtime. MainViewModel supplies only the
/// shell-state callbacks and keeps project presentation ownership.
/// </summary>
internal sealed class ProjectRuntimeApplicationWorkflow
{
    private readonly RuntimeDefinitionApplicationWorkflow _runtimeDefinitionApplicationWorkflow;
    private readonly Action<bool> _onApplyingStateChanged;
    private readonly Action<RuntimeDefinitionApplicationResult> _onRejected;
    private readonly Action<MachineProjectDocument> _onApplied;
    private readonly Func<bool, string?>? _reconnectSamples;
    private int _isApplying;

    internal ProjectRuntimeApplicationWorkflow(
        RuntimeDefinitionApplicationWorkflow runtimeDefinitionApplicationWorkflow,
        Action<bool> onApplyingStateChanged,
        Action<RuntimeDefinitionApplicationResult> onRejected,
        Action<MachineProjectDocument> onApplied,
        Func<bool, string?>? reconnectSamples = null)
    {
        _runtimeDefinitionApplicationWorkflow = runtimeDefinitionApplicationWorkflow
            ?? throw new ArgumentNullException(nameof(runtimeDefinitionApplicationWorkflow));
        _onApplyingStateChanged = onApplyingStateChanged
            ?? throw new ArgumentNullException(nameof(onApplyingStateChanged));
        _onRejected = onRejected ?? throw new ArgumentNullException(nameof(onRejected));
        _onApplied = onApplied ?? throw new ArgumentNullException(nameof(onApplied));
        _reconnectSamples = reconnectSamples;
    }

    internal bool IsApplying => Volatile.Read(ref _isApplying) != 0;

    internal async Task<bool> ApplyAsync(MachineProjectDocument project)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (Interlocked.CompareExchange(ref _isApplying, 1, 0) != 0)
        {
            return false;
        }

        try
        {
            _onApplyingStateChanged(true);
            var result = await _runtimeDefinitionApplicationWorkflow.ApplyAsync(project);
            if (result.CompilationErrors.Count > 0 && result.CompilationErrors.All(error => error.IsSampleLibraryError)
                && _reconnectSamples?.Invoke(result.CompilationErrors.Any(error => error.Code == MachineProjectRuntimeCompilationErrorCode.CameraSampleMismatch)) is { } folder)
                result = await ReconnectAsync(project, folder, result);
            if (!result.IsAccepted)
            {
                if (result.CompilationErrors.FirstOrDefault() is { IsSampleLibraryError: true } issue)
                    result = result with { CompilationDetail = RuntimeDefinitionRejectionText.Reason(project, issue, logged: false) };
                _onRejected(result);
                return false;
            }

            _onApplied(project);
            return true;
        }
        finally
        {
            Volatile.Write(ref _isApplying, 0);
            _onApplyingStateChanged(false);
        }
    }

    private async Task<RuntimeDefinitionApplicationResult> ReconnectAsync(MachineProjectDocument project, string folder,
        RuntimeDefinitionApplicationResult rejection)
    {
        try
        {
            var selections = IndustrialSampleRequirement.Capture(project);
            var error = await Task.Run(() => IndustrialSampleRequirement.CheckFolder(new SpecimenCatalog(folder), selections));
            if (error is not null)
                return rejection with { CompilationErrors = [error] };
            var previous = IndustrialSampleLibrary.PreferredRoot;
            IndustrialSampleLibrary.SavePreference(folder);
            var accepted = false;
            try
            {
                var result = await _runtimeDefinitionApplicationWorkflow.ApplyAsync(project);
                accepted = result.IsAccepted;
                return result;
            }
            finally
            {
                if (!accepted) IndustrialSampleLibrary.SavePreference(previous);
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return rejection with { CompilationDetail = error.Message };
        }
    }
}
