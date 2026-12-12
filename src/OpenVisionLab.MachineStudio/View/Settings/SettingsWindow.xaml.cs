using System.Windows;
using System.Windows.Input;
using OpenVisionLab.MachineStudio.Extensibility;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Settings;

/// <summary>
/// 역할: 통합 설정 창(시안 v20)을 앱 창 위에 가득 덮어 표시하고, Esc·Ctrl+,·Ctrl+F를 처리한다.
/// 흐름: ShellWindow가 Ctrl+, 명령으로 만들어 ShowDialog → 분류·행은 StudioSettingsViewModel이 정한다 → 닫기 요청(CloseRequested)이 오면 닫는다.
/// 상태: 값은 StudioSettingsViewModel에만 있다. 연동 마법사는 이 창을 Owner로 띄워 설정 창 위에 나타나게 한다.
/// 연관 클래스: StudioSettingsViewModel, IStudioInspectionLink(연동 마법사 열기), ShellWindow(창 띄우기).
/// </summary>
public partial class SettingsWindow : Window
{
    public SettingsWindow(MainViewModel main, Window owner, string categoryId)
    {
        var settings = main.Settings;
        InitializeComponent();
        Owner = owner;
        DataContext = settings;
        MatchOwnerBounds(owner);
        settings.OpenCommand.Execute(categoryId);
        settings.CloseRequested += OnCloseRequested;
        settings.IntegrationWizardRequested += ShowIntegrationWizard;
        Loaded += (_, _) => { SearchBox.Focus(); };
        Closed += (_, _) =>
        {
            settings.CloseRequested -= OnCloseRequested;
            settings.IntegrationWizardRequested -= ShowIntegrationWizard;
        };
        PreviewKeyDown += OnPreviewKeyDown;
    }

    private void ShowIntegrationWizard(IStudioInspectionLink link) => link.OpenWizard(this);

    private void OnCloseRequested(object? sender, EventArgs e) => Close();

    // 앱 창의 화면 좌표를 DIP로 바꿔 같은 영역을 덮는다(최대화·다른 DPI 모니터에서도 맞는다).
    private void MatchOwnerBounds(Window owner)
    {
        var source = PresentationSource.FromVisual(owner);
        var topLeft = owner.PointToScreen(new Point(0, 0));
        var toDip = source?.CompositionTarget?.TransformFromDevice ?? System.Windows.Media.Matrix.Identity;
        var origin = toDip.Transform(topLeft);
        Left = origin.X; Top = origin.Y;
        Width = owner.ActualWidth; Height = owner.ActualHeight;
        // 대화상자 공통 배율(ShellScale.OnDialogWindowLoaded)은 크기가 고정된 창의 크기도 배율만큼 키운다. 이 창은 이미 앱 창과 같은 크기라
        // 그대로 두면 1.15배로 화면 밖까지 넘친다(닫기 단추가 잘림). 내용 배율만 직접 걸어 공통 처리가 건너뛰게 한다.
        double scale = OpenVisionLab.MachineStudio.View.Shell.ShellScale.GetScale(owner.ActualWidth, owner.ActualHeight);
        if (scale != 1 && Content is FrameworkElement content)
            content.LayoutTransform = new System.Windows.Media.ScaleTransform(scale, scale);
    }

    private static bool IsInOpenComboBox(DependencyObject? source)
    {
        // 펼친 목록은 Popup 안이라 시각 트리가 끊긴다. 논리 · 시각 부모를 함께 따라가며 펼쳐진 ComboBox를 찾는다.
        for (var node = source; node is not null; node = System.Windows.Media.VisualTreeHelper.GetParent(node) ?? LogicalTreeHelper.GetParent(node))
        {
            if (node is System.Windows.Controls.ComboBox { IsDropDownOpen: true }) return true;
            if (node is System.Windows.Controls.Primitives.Popup { PlacementTarget: { } target } && target is System.Windows.Controls.ComboBox { IsDropDownOpen: true }) return true;
            if (node is System.Windows.Controls.ComboBoxItem item && System.Windows.Controls.ItemsControl.ItemsControlFromItemContainer(item) is System.Windows.Controls.ComboBox { IsDropDownOpen: true }) return true;
        }
        return false;
    }

    // 색상 팔레트 견본: 방향키로 포커스만 옮긴다(끝에서 처음으로 돈다). 고르는 것은 Space · 마우스다.
    // 견본을 고르면 앱 전체 색을 바로 바꾸므로 방향키마다 적용하지 않는다. 바깥 ScrollViewer가 방향키를 스크롤로 먼저 쓰지 않게 여기서 처리한다.
    private void OnSwatchKeyDown(object sender, KeyEventArgs e)
    {
        int step = e.Key switch { Key.Left or Key.Up => -1, Key.Right or Key.Down => 1, _ => 0 };
        if (step == 0 || sender is not DependencyObject list) return;
        var swatches = Descendants(list).OfType<System.Windows.Controls.RadioButton>().ToList();
        int index = swatches.FindIndex(swatch => swatch.IsKeyboardFocused);
        if (index < 0 || swatches.Count == 0) return;
        swatches[(index + step + swatches.Count) % swatches.Count].Focus();
        e.Handled = true;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        // 펼친 선택 상자에서 누른 Esc는 목록만 닫아야 한다. 창까지 닫으면 사용자가 고르던 값을 잃는다.
        if (e.Key == Key.Escape && IsInOpenComboBox(e.OriginalSource as DependencyObject)) return;
        if (e.Key == Key.Escape || (ctrl && e.Key == Key.OemComma)) { e.Handled = true; Close(); }
        else if (ctrl && e.Key == Key.F) { e.Handled = true; SearchBox.Focus(); SearchBox.SelectAll(); }
    }
}
