using System.Globalization;
using System.IO;
using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.MachineStudio.Extensibility;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.Model;

/// <summary>
/// 역할: 앱 시작 때 실행 폴더의 Modules 폴더에서 확장 모듈을 올리고, 모듈 문구를 언어 서비스에 더하고, 결과를 앱 로그에 남긴다.
/// 흐름: App이 MainViewModel을 만들기 전에 <see cref="LoadAndUse"/>를 한 번 부른다 → 셸이 뜬 뒤 <see cref="ProblemToast"/>로 실패한 모듈을 알린다.
/// 실패 격리: 로더는 예외를 던지지 않는다. 여기서도 예상하지 못한 예외는 기록만 하고 모듈 없는 목록(공개판)으로 계속 뜬다.
/// 화면 글에는 모듈 ID · 경로를 쓰지 않는다. 이름은 모듈 문구의 이름 키로, 이름을 모르면 폴더 이름으로 보인다. 원문(예외)은 [자세히]와 로그에만 둔다.
/// </summary>
internal static class StudioModuleHost
{
    private static readonly bool IsCommunity = typeof(StudioModuleHost).Assembly
        .GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
        .Cast<System.Reflection.AssemblyMetadataAttribute>()
        .Any(entry => entry.Key == "OpenVisionLab.MachineStudio.Edition" && entry.Value == "Community");
    private static MachineModuleCatalog? _loaded;
    private static string? _loadedFrom;

    /// <summary>Modules 폴더를 한 번만 읽는다. 명령줄 판별(ApplicationCommandLine)이 먼저 읽어도 화면 시작은 같은 목록을 쓴다.</summary>
    internal static MachineModuleCatalog Load(string baseDirectory)
    {
        if (_loaded is not null && string.Equals(_loadedFrom, baseDirectory, StringComparison.OrdinalIgnoreCase)) return _loaded;
        MachineModuleCatalog catalog;
        try
        {
            catalog = MachineModuleLoader.Load(Path.Combine(baseDirectory, MachineModuleLoader.FolderName));
        }
        catch (Exception exception)
        {
            StudioLog.Write("ERROR", "Module loader failed · " + exception);
            catalog = new MachineModuleCatalog();
        }

        _loadedFrom = baseDirectory;
        return _loaded = catalog;
    }

    internal static MachineModuleCatalog LoadAndUse(string baseDirectory)
    {
        var catalog = Load(baseDirectory);

        MachineModules.Use(catalog);
        foreach (var text in catalog.GetAll<ModuleCatalogText>()) OpenVisionLanguageService.AddModuleEntries(text.Tsv);
        foreach (var text in catalog.GetAll<IModuleLocalization>()) OpenVisionLanguageService.AddModuleEntries(text.CatalogTsv);

        var edition = IsCommunity ? "community" : catalog.IsFullEdition ? "full" : "core";
        StudioLog.Write("MODULE", string.Create(CultureInfo.InvariantCulture,
            $"edition={edition} contract={MachineModuleContract.Version} loaded={catalog.Loaded.Count} problems={catalog.Problems.Count}"));
        foreach (var result in catalog.Results)
        {
            StudioLog.Write(result.Status == MachineModuleLoadStatus.Loaded ? "MODULE" : "WARN", string.Create(CultureInfo.InvariantCulture,
                $"{result.Status} id={result.Id} version={result.ModuleVersion ?? "-"} folder={result.Folder} reason={result.ReasonKey ?? "-"} {result.Detail}"));
        }
        return catalog;
    }

    /// <summary>판 이름 한 줄. 공개판 / 전체판 · 모듈 N개.</summary>
    internal static string EditionText(MachineModuleCatalog catalog)
    {
        if (!IsCommunity && !catalog.IsFullEdition) return OpenVisionLanguageService.T("Module.EditionCore");
        var key = IsCommunity ? "Module.EditionCommunity" : "Module.EditionFull";
        return string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T(key), catalog.Loaded.Count);
    }

    /// <summary>실패한 모듈이 있으면 알림 한 건(본문 · 자세히). 없으면 null.</summary>
    internal static (string Text, string Detail)? ProblemToast(MachineModuleCatalog catalog)
    {
        var problems = catalog.Problems;
        if (problems.Count == 0) return null;
        var first = problems[0];
        var text = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Module.LoadFailed"), NameOf(first), ReasonOf(first));
        if (problems.Count > 1)
            text += " · " + string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("Module.LoadFailedMore"), problems.Count - 1);
        var detail = string.Join(Environment.NewLine, problems.Select(problem =>
            $"{NameOf(problem)} · {ReasonOf(problem)}{(problem.Detail is { Length: > 0 } raw ? " · " + raw : string.Empty)}"));
        return (text, detail);
    }

    internal static string NameOf(MachineModuleLoadResult result)
    {
        if (result.DisplayNameKey is { Length: > 0 } key)
        {
            var name = OpenVisionLanguageService.T(key);
            if (!string.Equals(name, key, StringComparison.Ordinal)) return name;
        }
        var folder = Path.GetFileName(result.Folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return string.IsNullOrEmpty(folder) ? OpenVisionLanguageService.T("Module.UnknownName") : folder;
    }

    internal static string ReasonOf(MachineModuleLoadResult result)
    {
        if (result.ReasonKey is not { Length: > 0 } key) return string.Empty;
        var arguments = result.Arguments.Cast<object>().ToArray();
        var format = OpenVisionLanguageService.T(key);
        try
        {
            return arguments.Length == 0 ? format : string.Format(CultureInfo.CurrentCulture, format, arguments);
        }
        catch (FormatException)
        {
            return format;
        }
    }
}
