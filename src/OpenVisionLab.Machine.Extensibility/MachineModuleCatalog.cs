using OpenVisionLab.Machine.Sequence.Extensions;
using OpenVisionLab.Machine.Simulation.Camera;
using OpenVisionLab.Machine.Simulation.Engine;
using OpenVisionLab.Machine.Simulation.History;
using OpenVisionLab.Machine.Simulation.Readiness;
using OpenVisionLab.Machine.Simulation.Workpieces;

namespace OpenVisionLab.Machine.Extensibility;

/// <summary>
/// 역할: 올린 모듈의 결과 목록과 기여(확장 지점 구현)를 가진다. 기여는 등록 순서를 유지한다.
/// 흐름: 로더(<see cref="MachineModuleLoader"/>) 또는 시험이 <see cref="Activate"/>로 모듈을 등록한다 → 앱이 <see cref="MachineModules.Use"/>로 현재 목록으로 정한다.
/// 상태: 등록은 앱 시작 때 한 스레드에서만 한다. 등록이 끝난 뒤의 읽기는 여러 스레드에서 해도 된다(잠금으로 보호).
/// 모듈이 하나도 없으면 공개판(코어)이다. 이때 모든 확장 지점이 비어 있고, 화면은 해당 기능을 숨긴다.
/// </summary>
public sealed class MachineModuleCatalog
{
    private readonly object _sync = new();
    private readonly List<(string ModuleId, object Contribution)> _contributions = [];
    private readonly List<MachineModuleLoadResult> _results = [];

    public IReadOnlyList<MachineModuleLoadResult> Results
    {
        get { lock (_sync) return _results.ToArray(); }
    }

    public IReadOnlyList<MachineModuleLoadResult> Loaded => Results.Where(result => result.Status == MachineModuleLoadStatus.Loaded).ToArray();

    public IReadOnlyList<MachineModuleLoadResult> Problems => Results.Where(result => result.Status != MachineModuleLoadStatus.Loaded).ToArray();

    /// <summary>모듈이 하나라도 올라왔으면 전체판으로 본다.</summary>
    public bool IsFullEdition => Loaded.Count > 0;

    /// <summary>먼저 등록된 기여 하나. 없으면 null.</summary>
    public T? Get<T>() where T : class
    {
        lock (_sync) return _contributions.Select(item => item.Contribution).OfType<T>().FirstOrDefault();
    }

    public IReadOnlyList<T> GetAll<T>() where T : class
    {
        lock (_sync) return _contributions.Select(item => item.Contribution).OfType<T>().ToArray();
    }

    public bool Has<T>() where T : class => Get<T>() is not null;

    /// <summary>
    /// 모듈 하나를 직접 등록한다(로더와 시험이 쓴다). 계약 판이 맞지 않거나 같은 ID가 이미 있으면 올리지 않는다.
    /// Register가 던진 예외는 여기서 받아 Failed로 기록하고, 그 모듈이 등록하던 기여는 버린다.
    /// </summary>
    public MachineModuleLoadResult Activate(IMachineModule module, string folder = "", IEnumerable<object>? dataContributions = null)
    {
        ArgumentNullException.ThrowIfNull(module);
        string id;
        try
        {
            id = module.Id;
            if (string.IsNullOrWhiteSpace(id)) return Record(new(string.Empty, folder, MachineModuleLoadStatus.Rejected, "Module.Reason.ManifestInvalid"));
            if (!MachineModuleContract.IsCompatible(module.ContractVersion))
                return Record(new(id, folder, MachineModuleLoadStatus.Rejected, "Module.Reason.ContractMismatch",
                    [module.ContractVersion ?? string.Empty, MachineModuleContract.Version], ModuleVersion: module.ModuleVersion, DisplayNameKey: module.DisplayNameKey));
            if (Loaded.Any(result => string.Equals(result.Id, id, StringComparison.OrdinalIgnoreCase)))
                return Record(new(id, folder, MachineModuleLoadStatus.Rejected, "Module.Reason.DuplicateId", ModuleVersion: module.ModuleVersion, DisplayNameKey: module.DisplayNameKey));

            var staging = new StagingRegistry(id, folder);
            foreach (var item in dataContributions ?? []) staging.Add(item);
            module.Register(staging);
            return Commit(staging, new(id, folder, MachineModuleLoadStatus.Loaded, ModuleVersion: module.ModuleVersion, DisplayNameKey: module.DisplayNameKey));
        }
        catch (Exception exception)
        {
            return Record(new(SafeId(module), folder, MachineModuleLoadStatus.Failed, "Module.Reason.RegisterFailed",
                Detail: exception.GetType().Name + ": " + exception.Message));
        }
    }

    /// <summary>코드 없는 모듈(예제 팩 · 문구만)을 등록한다.</summary>
    internal MachineModuleLoadResult ActivateData(MachineModuleManifest manifest, string folder, IReadOnlyList<object> contributions)
    {
        if (Loaded.Any(result => string.Equals(result.Id, manifest.Id, StringComparison.OrdinalIgnoreCase)))
            return Record(new(manifest.Id, folder, MachineModuleLoadStatus.Rejected, "Module.Reason.DuplicateId", ModuleVersion: manifest.Version, DisplayNameKey: manifest.DisplayNameKey));
        var staging = new StagingRegistry(manifest.Id, folder);
        foreach (var item in contributions) staging.Add(item);
        return Commit(staging, new(manifest.Id, folder, MachineModuleLoadStatus.Loaded, ModuleVersion: manifest.Version, DisplayNameKey: manifest.DisplayNameKey));
    }

    internal MachineModuleLoadResult Record(MachineModuleLoadResult result)
    {
        lock (_sync) _results.Add(result);
        return result;
    }

    private MachineModuleLoadResult Commit(StagingRegistry staging, MachineModuleLoadResult result)
    {
        lock (_sync)
        {
            // Reject the whole registration. A conflicting provider must not leave behind its other commands or views.
            var keys = new HashSet<object>();
            foreach (var existing in _contributions)
                if (ProviderKey(existing.Contribution) is { } key) keys.Add(key);
            foreach (var contribution in staging.Items)
                if (ProviderKey(contribution) is { } key && !keys.Add(key))
                    return Record(result with { Status = MachineModuleLoadStatus.Rejected, ReasonKey = "Module.Reason.DuplicateProvider", Detail = key.ToString() });
            foreach (var item in staging.Items) _contributions.Add((staging.ModuleId, item));
            _results.Add(result);
        }
        return result;
    }

    private static object? ProviderKey(object contribution) => contribution switch
    {
        ISequenceStepHandler step => step.Action,
        IGenerationResponderHost => typeof(IGenerationResponderHost),
        IRunRecordStoreFactory => typeof(IRunRecordStoreFactory),
        IRunHistoryProvider => typeof(IRunHistoryProvider),
        IWaitSignalExtension => typeof(IWaitSignalExtension),
        ICameraPixelReader => typeof(ICameraPixelReader),
        IAcquisitionRuntimeProvider => typeof(IAcquisitionRuntimeProvider),
        IExternalInspectionProvider => typeof(IExternalInspectionProvider),
        IMaterialFlowRuntimeProvider => typeof(IMaterialFlowRuntimeProvider),
        IExecutionConditionProvider => typeof(IExecutionConditionProvider),
        ICaptureFitValues => typeof(ICaptureFitValues),
        IRunCheckFixProvider => typeof(IRunCheckFixProvider),
        _ => null
    };

    private static string SafeId(IMachineModule module)
    {
        try { return module.Id ?? string.Empty; }
        catch (Exception) { return string.Empty; }
    }

    private sealed class StagingRegistry(string moduleId, string folder) : IMachineModuleRegistry
    {
        public List<object> Items { get; } = [];
        public string ModuleId { get; } = moduleId;
        public string ModuleFolder { get; } = folder;

        public void Add<TContribution>(TContribution contribution) where TContribution : class
        {
            ArgumentNullException.ThrowIfNull(contribution);
            Items.Add(contribution);
        }
    }
}
