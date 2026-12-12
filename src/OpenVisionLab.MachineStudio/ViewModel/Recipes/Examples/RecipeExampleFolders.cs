using System.IO;
using OpenVisionLab.Machine.Extensibility;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>예제 레시피가 있는 폴더. 앱에 든 예제 폴더를 먼저 보고, 확장 모듈의 예제 팩 폴더를 그 뒤에 잇는다.</summary>
internal static class RecipeExampleFolders
{
    internal static string Bundled => Path.Combine(AppContext.BaseDirectory, "Samples", "SemiconductorRecipes");

    internal static IReadOnlyList<string> All =>
        MachineModules.Current.GetAll<RecipeExamplePack>().Select(pack => pack.RootFolder).Prepend(Bundled).ToArray();

    /// <summary>이름이 같은 예제가 여러 폴더에 있으면 앞 폴더의 것. 없으면 null.</summary>
    internal static string? Find(string fileName) =>
        fileName == Path.GetFileName(fileName) ? All.Select(folder => Path.Combine(folder, fileName)).FirstOrDefault(File.Exists) : null;
}
