using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.Machine.Modules.Conditions;
using OpenVisionLab.Machine.Simulation.FaultScenarios;

if (args is not ["--fault-project", _, "--fault-scenario", _]
    and not ["--fault-project", _, "--fault-scenario", _, "--fault-report", _])
{
    Console.Error.WriteLine("Expected --fault-project <path> --fault-scenario <path> [--fault-report <path>].");
    return 1;
}

var catalog = new MachineModuleCatalog();
var registration = catalog.Activate(new ExecutionConditionsModule());
if (registration.Status != MachineModuleLoadStatus.Loaded)
{
    Console.Error.WriteLine($"Cannot load execution conditions: {registration.Status}");
    return 1;
}
MachineModules.Use(catalog);

var runner = new DeterministicFaultScenarioHeadlessRunner();
var report = await runner.RunAsync(args[1], args[3], args.Length == 6 ? args[5] : null);
if (!report.IsSuccess)
{
    Console.Error.WriteLine($"Fault-scenario replay failed: {report.FailureReason}");
    foreach (var error in report.CompilationErrors) Console.Error.WriteLine(error);
    return 1;
}

Console.WriteLine($"Replayed {report.ReplayResult!.PlannedActions} fault actions in {report.ReplayResult.ExecutedTicks} ticks.");
return 0;
