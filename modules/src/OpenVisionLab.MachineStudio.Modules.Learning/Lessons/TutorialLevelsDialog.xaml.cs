using System.Windows;

namespace OpenVisionLab.MachineStudio.Modules.Learning.Lessons;

/// <summary>따라 하기 레벨 번호와 표시 문구. 카탈로그 키와 호출자가 제공한 한국어 원문을 지원한다.</summary>
public sealed record TutorialLevelItem(int Number, string Title, string Detail, string Status)
{
    internal static IReadOnlyList<TutorialLevelItem> DefaultLevels { get; } =
    [
        new(1, "Tutorial.Level1Title", "Tutorial.Level1Detail", "Tutorial.NotStarted"),
        new(2, "Tutorial.Level2Title", "Tutorial.Level2Detail", "Tutorial.NotStarted"),
        new(3, "Tutorial.Level3Title", "Tutorial.Level3Detail", "Tutorial.NotStarted"),
        new(4, "Tutorial.Level4Title", "Tutorial.Level4Detail", "Tutorial.NotStarted"),
    ];

    public string NumberText => $"{Number}.";
    public string AutomationId => $"TutorialLevel{Number}Button";
    public string LocalizedTitle => Localize(Title);
    public string LocalizedStatus => Status.StartsWith("Tutorial.", StringComparison.Ordinal) ? OpenVisionLanguageService.T(Status) : Status;
    public string AutomationName => $"{NumberText} {LocalizedTitle}";

    public IReadOnlyList<string> DetailParts
    {
        get
        {
            var detail = Localize(Detail);
            var parts = detail.Split(" · ");
            return parts.Length >= 3 ? new[] { string.Join(" · ", parts[..^2]), parts[^2], parts[^1] } : new[] { detail };
        }
    }

    private static string Localize(string value) => value.StartsWith("Tutorial.", StringComparison.Ordinal)
        ? OpenVisionLanguageService.T(value) : OpenVisionLanguageService.Tr(value);
}

/// <summary>
/// 역할: "따라 하기" 창(시안 06). 레벨 4개를 보이고, 누르면 창을 닫으며 고른 번호를 SelectedLevel에 남긴다.
/// 흐름: 호출자는 Show(owner)로 열고 반환값(1~4 또는 취소 시 null)으로 선택 안내를 표시한다. Esc · [닫기]는 취소.
/// 상태: Levels는 DependencyProperty라 ViewModel이 레벨 문구 · 진행 상태("시작 전" | "진행 중" | "완료" | "과제 m/n부터")를 채울 수 있다. 기본값은 시안의 정적 값.
/// </summary>
public partial class TutorialLevelsDialog : Window
{
    public static IReadOnlyList<TutorialLevelItem> DefaultLevels => TutorialLevelItem.DefaultLevels;

    public static readonly DependencyProperty LevelsProperty = DependencyProperty.Register(
        nameof(Levels), typeof(IEnumerable<TutorialLevelItem>), typeof(TutorialLevelsDialog), new PropertyMetadata(DefaultLevels));

    public TutorialLevelsDialog() => InitializeComponent();

    public IEnumerable<TutorialLevelItem> Levels
    {
        get => (IEnumerable<TutorialLevelItem>)GetValue(LevelsProperty);
        set => SetValue(LevelsProperty, value);
    }

    /// <summary>고른 레벨 번호(1~4). 닫기 · Esc면 null.</summary>
    public int? SelectedLevel { get; private set; }

    /// <summary>창을 모달로 열고 고른 레벨 번호를 돌려준다(취소 시 null). levels가 null이면 기본 4개.</summary>
    public static int? Show(Window? owner, IEnumerable<TutorialLevelItem>? levels = null)
    {
        var dialog = new TutorialLevelsDialog();
        if (levels is not null) dialog.Levels = levels;
        if (owner is not null) { dialog.Owner = owner; dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner; }
        else dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        return dialog.ShowDialog() == true ? dialog.SelectedLevel : null;
    }

    private void OnLevelClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not TutorialLevelItem item) return;
        SelectedLevel = item.Number;
        DialogResult = true;
    }
}
