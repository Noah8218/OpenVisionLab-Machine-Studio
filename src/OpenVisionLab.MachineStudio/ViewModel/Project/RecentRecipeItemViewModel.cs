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
    /// <summary>
    /// 이름 아래 줄. 파일이 있으면 "실행 기록 N개"(실행 기록 화면과 같은 보관 수 기준), 파일이 없으면 어느 파일이 없는지 알 수 있게 경로.
    /// 레시피 ID나 실행 기록 폴더를 읽지 못하면 빈 글이고 화면은 그 줄을 숨긴다.
    /// </summary>
    public string Detail { get; } = !Exists ? Path
        : RunCount is int count ? string.Format(OpenVisionLanguageService.T("RecipeStart.SavedRuns"), count)
        : string.Empty;
}
