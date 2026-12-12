using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;

namespace OpenVisionLab.Machine.Extensibility;

/// <summary>
/// 역할: 앱 실행 폴더의 Modules\&lt;폴더&gt;\module.json을 읽어 모듈을 올린다.
/// 흐름: 폴더마다 설명 파일 읽기 → 계약 판 확인 → 예제 팩 · 문구 같은 데이터 기여 준비 → 어셈블리가 있으면 모듈 전용 로드 문맥에 올려
/// <see cref="IMachineModule"/>을 만들고 <see cref="MachineModuleCatalog.Activate"/>로 등록한다.
/// 실패 격리: 폴더 하나의 실패(설명 파일 없음 · 형식 오류 · 계약 판 불일치 · 어셈블리 오류 · 등록 예외)는 그 폴더의 결과로만 기록하고 다음 폴더로 넘어간다.
/// 이 메서드는 예외를 던지지 않는다. Modules 폴더가 없으면 빈 목록(공개판)을 돌려준다.
/// 로드 문맥은 내리지 않는다(collectible 아님). 모듈 형식이 앱이 끝날 때까지 쓰이기 때문이며, 프로세스 종료가 해제를 맡는다.
/// </summary>
public static class MachineModuleLoader
{
    public const string FolderName = "Modules";

    public static MachineModuleCatalog Load(string modulesRoot)
    {
        var catalog = new MachineModuleCatalog();
        string[] folders;
        try
        {
            if (string.IsNullOrWhiteSpace(modulesRoot) || !Directory.Exists(modulesRoot)) return catalog;
            folders = Directory.GetDirectories(modulesRoot).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            catalog.Record(new(string.Empty, modulesRoot, MachineModuleLoadStatus.Failed, "Module.Reason.FolderUnreadable", Detail: exception.Message));
            return catalog;
        }

        var shared = folders.FirstOrDefault(folder =>
            string.Equals(Path.GetFileName(folder), "Shared", StringComparison.OrdinalIgnoreCase));
        if (shared is not null)
        {
            try
            {
                foreach (var file in Directory.GetFiles(shared, "*.dll").Order(StringComparer.OrdinalIgnoreCase))
                {
                    try
                    {
                        AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(file));
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or BadImageFormatException)
                    {
                        catalog.Record(new("Shared", shared, MachineModuleLoadStatus.Failed, "Module.Reason.LoadError",
                            Detail: Path.GetFileName(file) + ": " + exception.Message));
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                catalog.Record(new("Shared", shared, MachineModuleLoadStatus.Failed, "Module.Reason.FolderUnreadable",
                    Detail: exception.GetType().Name + ": " + exception.Message));
            }
        }

        var pending = new List<(string Folder, MachineModuleManifest Manifest)>();
        foreach (var folder in folders)
        {
            if (folder == shared) continue;
            try
            {
                if (ReadManifest(catalog, folder) is { } manifest) pending.Add((folder, manifest));
            }
            catch (Exception exception)
            {
                catalog.Record(new(Path.GetFileName(folder), folder, MachineModuleLoadStatus.Failed, "Module.Reason.LoadError",
                    Detail: exception.GetType().Name + ": " + exception.Message));
            }
        }
        var available = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (pending.Count > 0)
        {
            int index = pending.FindIndex(item => item.Manifest.Requires.All(available.Contains));
            if (index < 0) break;
            var (folder, manifest) = pending[index];
            pending.RemoveAt(index);
            try
            {
                LoadOne(catalog, folder, manifest);
                if (manifest.Assembly is not null && catalog.Loaded.Any(item => item.Folder == folder))
                    available.Add(manifest.Id);
            }
            catch (Exception exception)
            {
                catalog.Record(new(manifest.Id, folder, MachineModuleLoadStatus.Failed, "Module.Reason.LoadError",
                    Detail: exception.GetType().Name + ": " + exception.Message));
            }
        }
        foreach (var (folder, manifest) in pending)
            catalog.Record(new(manifest.Id, folder, MachineModuleLoadStatus.Rejected, "Module.Reason.DependencyMissing",
                Detail: string.Join(", ", manifest.Requires.Where(name => !available.Contains(name))),
                ModuleVersion: manifest.Version, DisplayNameKey: manifest.DisplayNameKey));
        return catalog;
    }

    private static MachineModuleManifest? ReadManifest(MachineModuleCatalog catalog, string folder)
    {
        string folderName = Path.GetFileName(folder);
        var manifestPath = Path.Combine(folder, MachineModuleManifest.FileName);
        if (!File.Exists(manifestPath))
        {
            catalog.Record(new(folderName, folder, MachineModuleLoadStatus.Failed, "Module.Reason.ManifestMissing"));
            return null;
        }

        MachineModuleManifest manifest;
        try
        {
            manifest = MachineModuleManifest.Read(manifestPath);
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            catalog.Record(new(folderName, folder, MachineModuleLoadStatus.Failed, "Module.Reason.ManifestInvalid", Detail: exception.Message));
            return null;
        }

        if (!MachineModuleContract.IsCompatible(manifest.Contract))
        {
            catalog.Record(new(manifest.Id, folder, MachineModuleLoadStatus.Rejected, "Module.Reason.ContractMismatch",
                [manifest.Contract, MachineModuleContract.Version], ModuleVersion: manifest.Version, DisplayNameKey: manifest.DisplayNameKey));
            return null;
        }

        return manifest;
    }

    private static void LoadOne(MachineModuleCatalog catalog, string folder, MachineModuleManifest manifest)
    {
        var data = new List<object>();
        try
        {
            if (manifest.Examples is { } examples)
            {
                var root = MachineModuleManifest.Inside(folder, examples);
                if (!Directory.Exists(root))
                {
                    catalog.Record(new(manifest.Id, folder, MachineModuleLoadStatus.Failed, "Module.Reason.FilesMissing", [examples], ModuleVersion: manifest.Version, DisplayNameKey: manifest.DisplayNameKey));
                    return;
                }
                data.Add(new RecipeExamplePack(manifest.Id, manifest.DisplayNameKey, root));
            }

            if (manifest.Localization is { } localization)
            {
                var path = MachineModuleManifest.Inside(folder, localization);
                if (!File.Exists(path))
                {
                    catalog.Record(new(manifest.Id, folder, MachineModuleLoadStatus.Failed, "Module.Reason.FilesMissing", [localization], ModuleVersion: manifest.Version, DisplayNameKey: manifest.DisplayNameKey));
                    return;
                }
                data.Add(new ModuleCatalogText(manifest.Id, File.ReadAllText(path)));
            }
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            catalog.Record(new(manifest.Id, folder, MachineModuleLoadStatus.Failed, "Module.Reason.ManifestInvalid", Detail: exception.Message, ModuleVersion: manifest.Version, DisplayNameKey: manifest.DisplayNameKey));
            return;
        }

        if (manifest.Assembly is null)
        {
            catalog.ActivateData(manifest, folder, data);
            return;
        }

        string assemblyPath;
        try
        {
            assemblyPath = MachineModuleManifest.Inside(folder, manifest.Assembly);
        }
        catch (InvalidDataException exception)
        {
            catalog.Record(new(manifest.Id, folder, MachineModuleLoadStatus.Failed, "Module.Reason.ManifestInvalid", Detail: exception.Message, ModuleVersion: manifest.Version, DisplayNameKey: manifest.DisplayNameKey));
            return;
        }
        if (!File.Exists(assemblyPath))
        {
            catalog.Record(new(manifest.Id, folder, MachineModuleLoadStatus.Failed, "Module.Reason.FilesMissing", [manifest.Assembly], ModuleVersion: manifest.Version, DisplayNameKey: manifest.DisplayNameKey));
            return;
        }

        IMachineModule[] modules;
        try
        {
            var context = new ModuleLoadContext(assemblyPath);
            var assembly = context.LoadFromAssemblyPath(assemblyPath);
            // Resolve contracts before registration through the module's normal lookup.
            // Shared contracts come from Default, while module-local SDKs stay isolated.
            foreach (var reference in assembly.GetReferencedAssemblies())
                if (reference.Name?.EndsWith(".Contracts", StringComparison.Ordinal) == true)
                    context.LoadFromAssemblyName(reference);
            modules = assembly.GetExportedTypes()
                .Where(type => type is { IsClass: true, IsAbstract: false } && typeof(IMachineModule).IsAssignableFrom(type) && type.GetConstructor(Type.EmptyTypes) is not null)
                .OrderBy(type => type.FullName, StringComparer.Ordinal)
                .Select(type => (IMachineModule)Activator.CreateInstance(type)!)
                .ToArray();
        }
        catch (Exception exception) when (exception is BadImageFormatException or FileLoadException or FileNotFoundException or ReflectionTypeLoadException
            or TypeLoadException or TargetInvocationException or MissingMethodException or InvalidCastException or IOException)
        {
            catalog.Record(new(manifest.Id, folder, MachineModuleLoadStatus.Failed, "Module.Reason.LoadError",
                Detail: exception.GetType().Name + ": " + exception.Message, ModuleVersion: manifest.Version, DisplayNameKey: manifest.DisplayNameKey));
            return;
        }

        var entry = modules.FirstOrDefault(module => string.Equals(module.Id, manifest.Id, StringComparison.Ordinal));
        if (entry is null)
        {
            catalog.Record(new(manifest.Id, folder, MachineModuleLoadStatus.Rejected, "Module.Reason.NoEntry", ModuleVersion: manifest.Version, DisplayNameKey: manifest.DisplayNameKey));
            return;
        }
        if (manifest.Version is not null && manifest.Version != entry.ModuleVersion)
        {
            catalog.Record(new(manifest.Id, folder, MachineModuleLoadStatus.Rejected, "Module.Reason.VersionMismatch",
                Detail: manifest.Version + " / " + entry.ModuleVersion, ModuleVersion: manifest.Version, DisplayNameKey: manifest.DisplayNameKey));
            return;
        }
        catalog.Activate(entry, folder, data);
    }

    /// <summary>
    /// 모듈 전용 로드 문맥. 앱이 이미 가진 어셈블리(계약 · 코어 · 프레임워크)는 기본 문맥의 것을 쓴다.
    /// 그래야 모듈이 구현한 계약 형식이 앱이 찾는 형식과 같은 형식이 된다. 모듈만 가진 의존성은 모듈 폴더에서 읽는다.
    /// </summary>
    private sealed class ModuleLoadContext : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver _resolver;
        private readonly string _folder;

        public ModuleLoadContext(string assemblyPath) : base("module:" + Path.GetFileNameWithoutExtension(assemblyPath), isCollectible: false)
        {
            _resolver = new AssemblyDependencyResolver(assemblyPath);
            _folder = Path.GetDirectoryName(assemblyPath)!;
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (IsHostAssembly(assemblyName)) return null;
            var path = _resolver.ResolveAssemblyToPath(assemblyName);
            if (path is null && assemblyName.Name is { } name)
            {
                var candidate = Path.Combine(_folder, name + ".dll");
                if (File.Exists(candidate)) path = candidate;
            }
            return path is null ? null : LoadFromAssemblyPath(path);
        }

        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
        {
            var path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
            return path is null ? IntPtr.Zero : LoadUnmanagedDllFromPath(path);
        }

        private static bool IsHostAssembly(AssemblyName assemblyName)
        {
            if (assemblyName.Name is not { Length: > 0 } name) return false;
            if (Default.Assemblies.Any(assembly => string.Equals(assembly.GetName().Name, name, StringComparison.OrdinalIgnoreCase))) return true;
            return File.Exists(Path.Combine(AppContext.BaseDirectory, name + ".dll"));
        }
    }
}
