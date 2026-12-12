using System.Windows;
using System.Windows.Media;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

/// <summary>상태 대화상자 4행 값(시안 A1 D2). 문구는 호출자(MainViewModel)가 현재 상태에서 만든다.</summary>
public sealed record ProjectStateRows(string Draft, string Working, string LastSaved, string RunSettings);

/// <summary>[닫기] · [현재 작업 복구 파일 저장] · [다시 저장] 중 사용자가 고른 것.</summary>
public enum ProjectStateChoice { Close, SaveRecovery, Resave }

/// <summary>
/// 역할: 제목 줄 저장 상태 칩이 여는 "편집·저장·실행 상태" 창(시안 A1 D2). 상태를 보여 주고 고른 단추만 Choice로 돌려준다.
/// 흐름: MainViewModel.ProjectStatePrompt(ShellWindow가 연결) → ShowDialog → 단추를 누르면 Choice를 정하고 닫는다. 저장 동작은 호출자가 한다.
/// 상태: 값은 만들 때 한 번만 채운다(열려 있는 동안 갱신하지 않는다). 배율은 만들 때 받은 한 번의 값.
/// 연관 클래스: ShellWindow(창 띄우기), MainViewModel(OpenProjectStateCommand), RenameRecipeDialog(같은 틀).
/// </summary>
public partial class ProjectStateDialog : Window
{
    public ProjectStateChoice Choice { get; private set; } = ProjectStateChoice.Close;

    public ProjectStateDialog(ProjectStateRows rows, double scale)
    {
        InitializeComponent();
        ScaleRoot.LayoutTransform = new ScaleTransform(scale, scale);
        DraftText.Text = rows.Draft;
        WorkingText.Text = rows.Working;
        SavedText.Text = rows.LastSaved;
        RunText.Text = rows.RunSettings;
    }

    private void OnRecoveryClick(object sender, RoutedEventArgs e) { Choice = ProjectStateChoice.SaveRecovery; DialogResult = true; }

    private void OnResaveClick(object sender, RoutedEventArgs e) { Choice = ProjectStateChoice.Resave; DialogResult = true; }
}
