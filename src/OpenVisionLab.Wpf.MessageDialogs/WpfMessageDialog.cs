using System.Windows;

namespace OpenVisionLab.Wpf.MessageDialogs;

public enum WpfMessageDialogResult
{
    None,
    OK,
    Cancel,
    Yes,
    No
}

public enum WpfMessageDialogKind
{
    Info,
    Warning,
    Question
}

public sealed class WpfMessageDialogOptions
{
    public string Title { get; set; } = string.Empty;

    public string Message { get; set; } = string.Empty;

    public WpfMessageDialogKind Kind { get; set; } = WpfMessageDialogKind.Info;

    public WpfMessageDialogResult DefaultResult { get; set; } = WpfMessageDialogResult.OK;

    public string PrimaryButtonText { get; set; } = string.Empty;

    public string SecondaryButtonText { get; set; } = string.Empty;

    public string TertiaryButtonText { get; set; } = string.Empty;

    /// <summary>null 또는 빈 값이 아니면 본문 아래에 경고 색(State.Fault) 문단으로 따로 보인다. 기본 null은 기존 동작 그대로다.</summary>
    public string? WarningMessage { get; set; }

    /// <summary>true면 단추를 셋째 · 둘째 · 첫째(강조) 순서로 왼쪽에서 오른쪽으로 놓는다. 결과값 매핑은 그대로다.</summary>
    public bool ReverseButtonOrder { get; set; }

    /// <summary>true면 첫째(오른쪽) 단추를 강조색 대신 위험색(Ovl.x-danger-bg)으로 그린다. 지우거나 덮어쓰는 동작을 한 번 더 확인할 때 쓴다.</summary>
    public bool PrimaryIsDestructive { get; set; }

    /// <summary>비어 있지 않으면 본문 아래에 줄마다 [글 | 줄 단추] 행을 보인다. 기본 빈 목록은 기존 동작 그대로다.</summary>
    public IReadOnlyList<string> StepRows { get; set; } = [];

    /// <summary>StepRows 줄 단추의 문구.</summary>
    public string StepRowButtonText { get; set; } = string.Empty;

    /// <summary>줄 단추로 닫힌 줄의 번호(0부터). 대화상자가 닫힐 때 창이 채우며, 누르지 않았으면 -1이다. 이때 결과는 Cancel이다.</summary>
    public int PressedStepRowIndex { get; set; } = -1;
}

public static class WpfMessageDialog
{
    public static WpfMessageDialogResult Show(Window? owner, WpfMessageDialogOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var window = new WpfMessageDialogWindow(options);
        if (owner is { IsVisible: true })
        {
            window.Owner = owner;
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }

        return window.ShowDialog() == true
            ? window.Result
            : WpfMessageDialogResult.None;
    }
}
