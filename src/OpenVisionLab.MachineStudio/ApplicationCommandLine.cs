using System.IO;
using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.MachineStudio.Model;

namespace OpenVisionLab.MachineStudio;

internal static class ApplicationCommandLine
{
    public static bool IsRequested(IReadOnlyList<string> args) =>
        args.Any(argument => argument.Equals("--build-identity-report", StringComparison.OrdinalIgnoreCase))
        || FindCommand(args).Command is not null;

    public static Task<int> RunAsync(IReadOnlyList<string> args)
    {
        var reportPath = GetArgumentValue(args, "--build-identity-report");
        if (!string.IsNullOrWhiteSpace(reportPath))
        {
            BuildIdentity.SaveReport(reportPath);
            Console.WriteLine($"Build identity report saved: {Path.GetFullPath(reportPath)}");
            return Task.FromResult(0);
        }

        var (command, catalog) = FindCommand(args);
        if (command is null)
        {
            Console.Error.WriteLine("Unknown command-line arguments.");
            return Task.FromResult(2);
        }

        // 모듈 명령은 화면 시작과 같은 모듈 목록으로 엔진을 돌린다.
        if (!ReferenceEquals(MachineModules.Current, catalog)) MachineModules.Use(catalog);
        return command.RunAsync(args);
    }

    /// <summary>시험처럼 모듈을 이미 등록했으면 그 목록을, 아니면 실행 폴더의 Modules를 읽은 목록을 쓴다.</summary>
    private static (IHeadlessCommand? Command, MachineModuleCatalog Catalog) FindCommand(IReadOnlyList<string> args)
    {
        if (!args.Any(argument => argument.StartsWith("--", StringComparison.Ordinal))) return (null, MachineModules.Current);
        var catalog = MachineModules.Current.IsFullEdition ? MachineModules.Current : StudioModuleHost.Load(AppContext.BaseDirectory);
        var command = catalog.GetAll<IHeadlessCommand>().FirstOrDefault(candidate =>
            args.Any(argument => candidate.Switches.Any(name => name.Equals(argument, StringComparison.OrdinalIgnoreCase))));
        return (command, catalog);
    }

    public static string? GetArgumentValue(IReadOnlyList<string> args, string key)
    {
        for (var index = 0; index < args.Count - 1; index++)
        {
            if (string.Equals(args[index], key, StringComparison.OrdinalIgnoreCase))
            {
                return args[index + 1];
            }
        }

        return null;
    }
}
