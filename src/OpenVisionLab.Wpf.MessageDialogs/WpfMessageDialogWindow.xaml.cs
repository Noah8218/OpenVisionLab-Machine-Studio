using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using OpenVisionLab;

namespace OpenVisionLab.Wpf.MessageDialogs;

public partial class WpfMessageDialogWindow : Window
{
    private readonly WpfMessageDialogResult _defaultResult;
    private readonly WpfMessageDialogOptions _options;

    public WpfMessageDialogWindow(WpfMessageDialogOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        EnsureThemeResources();
        InitializeComponent();

        Title =string.IsNullOrWhiteSpace(options.Title)
            ? OpenVisionLanguageService.T("MessageBox.Message", "메시지", "Message")
            : options.Title;
        TitleText.Text = Title;
        MessageText.Text = options.Message;
        if (!string.IsNullOrWhiteSpace(options.WarningMessage))
        {
            WarningText.Text = options.WarningMessage;
            WarningText.Visibility = Visibility.Visible;
            AutomationProperties.SetName(WarningText, options.WarningMessage);
        }
        _defaultResult = options.DefaultResult;
        ConfigureStepRows(options);

        ConfigureKind(options.Kind);
        ConfigureButton(
            PrimaryButton,
            options.PrimaryButtonText,
            OpenVisionLanguageService.T("MessageBox.OK", "확인", "OK"),
            options.DefaultResult is WpfMessageDialogResult.OK or WpfMessageDialogResult.Yes,
            isOptional: false);
        if (options.PrimaryIsDestructive) PrimaryButton.SetResourceReference(StyleProperty, "Ovl.Button.Danger");
        ConfigureButton(
            SecondaryButton,
            options.SecondaryButtonText,
            OpenVisionLanguageService.T("MessageBox.Cancel", "취소", "Cancel"),
            options.DefaultResult == WpfMessageDialogResult.No,
            isOptional: true);
        ConfigureButton(
            TertiaryButton,
            options.TertiaryButtonText,
            OpenVisionLanguageService.T("MessageBox.Cancel", "취소", "Cancel"),
            options.DefaultResult == WpfMessageDialogResult.Cancel,
            isOptional: true);

        // 단추 순서는 XAML에서 [셋째 · 둘째 · 첫째(주)]로 고정한다(시안: 주 단추가 오른쪽). 예전 기본([첫째 · 둘째 · 셋째])을 쓰던 호출부도
        // 같은 순서가 되며, ReverseButtonOrder = true가 만들던 순서가 곧 새 기본이라 그 옵션을 쓰는 호출부는 달라지지 않는다.
    }

    // 창의 모양 · 색은 앱 테마 자원(Ovl.*)을 DynamicResource로 읽는다. 예전에는 생성할 때 한 번 복사해(Dlg.*) 열린 뒤 바꾼 팔레트를 따르지 못했다.
    // 앱 자원에 테마가 없는 호스트(테마를 병합하지 않은 도구 · 시험)에서는 같은 테마 사전을 창 자원에 병합해 모양이 WPF 기본으로 떨어지지 않게 한다.
    private void EnsureThemeResources()
    {
        if (Application.Current?.TryFindResource("Ovl.Dialog.Card") is Style) return;
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/OpenVisionLab.Wpf.Theme;component/Theme/OpenVisionLab/OpenVisionLab.xaml", UriKind.Absolute)
        });
    }

    public WpfMessageDialogResult Result { get; private set; }

    private static void ConfigureButton(
        System.Windows.Controls.Button button,
        string configuredText,
        string fallbackText,
        bool isDefault,
        bool isOptional)
    {
        button.Content = string.IsNullOrWhiteSpace(configuredText) ? fallbackText : configuredText;
        button.Visibility = isOptional && string.IsNullOrWhiteSpace(configuredText)
            ? Visibility.Collapsed
            : Visibility.Visible;
        button.IsDefault = isDefault;
        AutomationProperties.SetName(button, button.Content.ToString() ?? fallbackText);
    }

    // 줄마다 [글 | 단추] 행을 만든다. 단추는 눌린 줄 번호를 기록하고 취소 결과로 닫는다.
    private void ConfigureStepRows(WpfMessageDialogOptions options)
    {
        if (options.StepRows is not { Count: > 0 } rows) return;

        for (var index = 0; index < rows.Count; index++)
        {
            var rowIndex = index;
            var row = new System.Windows.Controls.Grid { Margin = new Thickness(0, rowIndex == 0 ? 0 : 6, 0, 0) };
            row.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new System.Windows.Controls.ColumnDefinition { Width = GridLength.Auto });

            var text = new System.Windows.Controls.TextBlock
            {
                Text = rows[rowIndex],
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };
            text.SetResourceReference(StyleProperty, "Ovl.Text.Body");
            var button = new System.Windows.Controls.Button { Content = options.StepRowButtonText, Margin = new Thickness(6, 0, 0, 0) };
            button.SetResourceReference(StyleProperty, "Ovl.Button");
            System.Windows.Controls.Grid.SetColumn(button, 1);
            AutomationProperties.SetName(button, $"{options.StepRowButtonText} {rows[rowIndex]}");
            button.Click += (_, _) =>
            {
                _options.PressedStepRowIndex = rowIndex;
                CloseWithResult(WpfMessageDialogResult.Cancel);
            };

            row.Children.Add(text);
            row.Children.Add(button);
            StepRowsPanel.Children.Add(row);
        }

        StepRowsPanel.Visibility = Visibility.Visible;
    }

    private void ConfigureKind(WpfMessageDialogKind kind)
    {
        (string glyph, Color color) = kind switch
        {
            WpfMessageDialogKind.Warning => ("!", Color.FromRgb(245, 158, 11)),
            WpfMessageDialogKind.Question => ("?", Color.FromRgb(139, 92, 246)),
            _ => ("i", Color.FromRgb(59, 130, 246))
        };
        var brush = new SolidColorBrush(color);
        KindGlyph.Text = glyph;
        KindBadge.BorderBrush = brush;
        AccentBar.Background = brush;
    }

    private void OnPrimaryClicked(object sender, RoutedEventArgs e) =>
        CloseWithResult(_defaultResult == WpfMessageDialogResult.OK
            ? WpfMessageDialogResult.OK
            : WpfMessageDialogResult.Yes);

    private void OnSecondaryClicked(object sender, RoutedEventArgs e) =>
        CloseWithResult(WpfMessageDialogResult.No);

    private void OnTertiaryClicked(object sender, RoutedEventArgs e) =>
        CloseWithResult(WpfMessageDialogResult.Cancel);

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CloseWithResult(WpfMessageDialogResult.Cancel);
        }
    }

    private void CloseWithResult(WpfMessageDialogResult result)
    {
        Result = result;
        DialogResult = true;
        Close();
    }
}
