using OpenVisionLab.Machine.Core.Devices;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 역할: 시작 화면 "저장한 레시피" 목록의 한 줄(이름, 둘째 줄 글, 파일 있음 여부)을 보여 준다.
/// 흐름: MainViewModel이 목록을 채울 때 File.Exists와 실행 기록 수를 한 번 확인해 만들고, 화면은 읽기만 한다.
///       시작 화면이 다시 보일 때와 언어를 바꿀 때 MainViewModel이 목록을 새로 만든다(둘째 줄 글은 만들 때의 언어).
/// 상태: 불변 값이며 해제할 자원이 없다.
/// 연관 클래스: MainViewModel(RecentRecipes 컬렉션, OpenRecentRecipeCommand 매개변수).
/// </summary>
public sealed record RecentRecipeItemViewModel(string Name, string Path, bool Exists, int? RunCount = null)
{
    internal RecentRecipeItemViewModel(string name, string path, bool exists, int? runCount,
        IReadOnlyList<CameraInspectionProvider>? inspectionProviders) : this(name, path, exists, runCount)
    {
        if (!exists || inspectionProviders is not { Count: > 0 }) return;

        string Label(CameraInspectionProvider provider) => OpenVisionLanguageService.T(provider switch
        {
            CameraInspectionProvider.BuiltIn => "RecipeStart.Internal",
            CameraInspectionProvider.External2D => "RecipeStart.External2D",
            CameraInspectionProvider.External3D => "RecipeStart.External3D",
            CameraInspectionProvider.None => "V26Vis.CaptureOnly",
            _ => throw new ArgumentOutOfRangeException(nameof(inspectionProviders))
        });
        var inspection = inspectionProviders.Count == 1 ? Label(inspectionProviders[0])
            : OpenVisionLanguageService.T("RecipeStart.Mixed");
        Detail = Detail.Length > 0 ? $"{Detail} · {inspection}" : inspection;
        var modes = string.Join(", ", inspectionProviders.Select(Label));
        Hint = string.Format(OpenVisionLanguageService.T("Camera.InspectionSummary.Format"), modes);
        if (inspectionProviders.Any(p => p is CameraInspectionProvider.External2D or CameraInspectionProvider.External3D))
            Hint += Environment.NewLine + OpenVisionLanguageService.T("RecipeStart.ExternalHint");
        Hint += Environment.NewLine + Path;
    }

    public string Hint { get; } = Path;

    /// <summary>
    /// 이름 아래 줄. 파일이 있으면 실행 기록 수와 확인할 수 있는 판정 설정, 파일이 없으면 경로.
    /// 표시할 값이 없으면 화면은 그 줄을 숨긴다.
    /// </summary>
    public string Detail { get; } = !Exists ? Path
        : RunCount is int count ? string.Format(OpenVisionLanguageService.T("RecipeStart.SavedRuns"), count)
        : string.Empty;
}
