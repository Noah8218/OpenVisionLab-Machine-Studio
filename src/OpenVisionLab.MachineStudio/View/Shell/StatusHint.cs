using System.Windows;
using OpenVisionLab.MachineStudio.Extensibility;

namespace OpenVisionLab.MachineStudio.View.Shell;

/// <summary>
/// 시안 v26 R05 · V11의 상태 줄 도움말. 모듈 화면도 같은 줄에 글을 보일 수 있도록 동작은 확장 계약(<see cref="StudioStatusHint"/>)에 있고,
/// 이 형식은 셸 XAML의 기존 이름을 유지한다.
/// </summary>
public static class StatusHint
{
    public static readonly DependencyProperty TextProperty = StudioStatusHint.TextProperty.AddOwner(typeof(StatusHint));

    public static StudioStatusHintState Current => StudioStatusHint.Current;

    public static string? GetText(DependencyObject element) => StudioStatusHint.GetText(element);

    public static void SetText(DependencyObject element, string? value) => StudioStatusHint.SetText(element, value);
}
