using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using OpenVisionLab;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Dialogs;

/// <summary>
/// 역할: 이름 한 줄을 받는 가장 작은 모달 창(확인 · 취소). 값 검사는 호출부가 한다.
/// 흐름: Enter = 확인, Esc = 취소. 확인이면 Ask가 입력 문자열을, 취소면 null을 돌려준다.
/// </summary>
internal sealed class TextInputDialog : Window
{
    private readonly TextBox _box = new() { MinWidth = 280, Padding = new Thickness(4, 3, 4, 3) };

    private TextInputDialog(string title, string text)
    {
        Title = title;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(FontFamilyProperty, "Ovl.Font.Base");
        FontSize = 13;
        SetResourceReference(BackgroundProperty, "Ovl.panel");
        SetResourceReference(ForegroundProperty, "Ovl.text");
        _box.Text = text;
        var ok = new Button { Content = OpenVisionLanguageService.Tr("확인"), IsDefault = true, MinWidth = 72, Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = OpenVisionLanguageService.Tr("취소"), IsCancel = true, MinWidth = 72 };
        ok.Click += (_, _) => DialogResult = true;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(_box);
        panel.Children.Add(buttons);
        Content = panel;
        AutomationProperties.SetName(_box, title);
        Loaded += (_, _) => { _box.Focus(); _box.SelectAll(); };
    }

    public static string? Ask(Window? owner, string title, string text)
    {
        var dialog = new TextInputDialog(title, text);
        if (owner is { IsLoaded: true }) dialog.Owner = owner;
        return dialog.ShowDialog() == true ? dialog._box.Text : null;
    }

    /// <summary>[그룹 이름 바꾸기…] 공용 흐름(장면 · 왼쪽 목록 메뉴). 입력 기본값은 현재 그룹 이름이다.</summary>
    public static void RenameActiveLayoutGroup(MainViewModel main, DependencyObject? anchor)
    {
        if (main.Layout.ActiveLayoutGroupId is null) return;
        var title = OpenVisionLanguageService.T("Layout.GroupRenameTitle", "그룹 이름 바꾸기", "Rename group");
        var input = Ask(anchor is null ? null : Window.GetWindow(anchor), title, main.Layout.ActiveLayoutGroupName);
        if (input is not null) main.TryRenameActiveLayoutGroup(input);
    }
}
