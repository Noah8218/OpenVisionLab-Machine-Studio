using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenVisionLab.MachineStudio.Theme;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Diagnostics;

/// <summary>컨트롤 모음의 칸 하나. Control은 화면 글이 아닌 고정 이름(시험 · 자동화 ID용), Target은 상태를 받은 요소다.</summary>
public sealed record ThemeGalleryCell(string Control, ThemeGalleryState State, FrameworkElement Target);

/// <summary>
/// 역할: 테마 컨트롤 모음 창(설계 TC-3 · 6절). 모든 테마 컨트롤을 상태마다 한 칸씩 지금 팔레트로 보인다. 개발판에서만 도움말 메뉴로 연다.
/// 흐름: 생성 → Build가 시안(?view=gallery) 순서대로 단추 · 고르기와 탭 · 입력 · 속성 줄과 묶음 · 목록과 트리 · 표 · 메뉴 · 글자를 만든다.
///   올림 · 누름 · 키보드 포커스는 ovl:OvlPreview.State로 고정해 마우스 없이 보인다. 꺼짐은 IsEnabled, 고름은 IsChecked · IsSelected,
///   바꾼 값은 OvlPropertyRow.IsDirty, 오류는 Validation 오류(빨간 기본 장식 없이), 읽기 전용은 IsReadOnly다.
///   첫 그리기 뒤 RefreshPreviewNotes가 스타일 · 템플릿에 OvlPreview.State 트리거가 없는 칸을 찾아 그 칸 아래와 맨 아래 목록에 적는다(테마에서 빠진 상태를 바로 알 수 있게).
/// 언어: 글은 LocalizationCatalog(ThemeGallery.*)에서 읽고, 언어가 바뀌면 다시 만든다. 팔레트: 위쪽 견본(ThemeGalleryViewModel), 닫으면 연 때의 팔레트로 되돌린다.
/// 연관: ThemeGalleryViewModel, OpenVisionLab.Wpf.Theme(Controls\*, Themes\Generic.xaml, Theme\OpenVisionLab\*.xaml), StudioStatusBarView(도움말 메뉴 항목).
/// </summary>
public partial class ThemeGalleryWindow : Window
{
    private static ThemeGalleryWindow? _open;

    private readonly ThemeGalleryViewModel _viewModel;
    private readonly List<ThemeGalleryCell> _cells = [];
    private readonly List<(ThemeGalleryCell Cell, TextBlock Note)> _notes = [];
    private readonly List<string> _unsupported = [];
    private readonly List<(Image Image, Func<bool, FrameworkElement> Make)> _popupImages = [];
    private TextBlock? _unsupportedSummary;

    /// <summary>도움말 메뉴 [테마 컨트롤 모음…]의 명령. 이미 열려 있으면 그 창을 앞으로 가져온다.</summary>
    public static ICommand OpenCommand { get; } = new RelayCommand(_ => Open(Application.Current?.MainWindow), _ => ThemeGalleryViewModel.IsAvailable, useCommandManagerRequery: false);

    /// <summary>메뉴 항목의 보임 여부: 개발판이면 Visible, 공개판이면 Collapsed.</summary>
    public static Visibility MenuVisibility => ThemeGalleryViewModel.IsAvailable ? Visibility.Visible : Visibility.Collapsed;

    public ThemeGalleryWindow() : this(new ThemeGalleryViewModel())
    {
    }

    internal ThemeGalleryWindow(ThemeGalleryViewModel viewModel)
    {
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = viewModel;
        Build();
        OpenVisionLanguageService.LanguageChanged += OnLanguageChanged;
        OvlTheme.PaletteChanged += OnPaletteChanged;
        ContentRendered += (_, _) => RefreshPreviewNotes();
        Closed += OnClosed;
    }

    public ThemeGalleryViewModel ViewModel => _viewModel;

    /// <summary>만든 칸 전부(상태 격자 · 목록 · 메뉴). 시험이 "형식 × 상태"를 센다.</summary>
    public IReadOnlyList<ThemeGalleryCell> Cells => _cells;

    /// <summary>OvlPreview.State 트리거가 없어 고정 모양이 나오지 않는 칸("형식 · 상태"). RefreshPreviewNotes 뒤에 채워진다.</summary>
    public IReadOnlyList<string> UnsupportedPreviews => _unsupported;

    public static ThemeGalleryWindow Open(Window? owner)
    {
        if (_open is { } existing)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return existing;
        }
        var window = new ThemeGalleryWindow();
        if (owner is { IsVisible: true } && !ReferenceEquals(owner, window)) window.Owner = owner;
        else window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        // 팝업 점검 P2-12: 기본 크기(1600 × 1000)가 앱 창(예: 1600 × 900)보다 크면 CenterOwner가 창을 화면 왼쪽 위 밖에 둔다.
        // 작업 영역과 소유 창 안에 들어가게(가장자리 16씩 남김) 줄인 뒤 가운데에 연다. 최소 크기(900 × 500)보다는 줄이지 않는다.
        var area = window.Owner is { IsLoaded: true } host
            ? Dialogs.WindowWorkArea.LogicalSize(Dialogs.WindowWorkArea.MonitorPixels(new System.Windows.Interop.WindowInteropHelper(host).Handle), VisualTreeHelper.GetDpi(host))
            : SystemParameters.WorkArea.Size;
        window.MinWidth = Math.Min(window.MinWidth, area.Width);
        window.MinHeight = Math.Min(window.MinHeight, area.Height);
        double maxWidth = area.Width - 32, maxHeight = area.Height - 32;
        if (window.Owner is { ActualWidth: > 0, ActualHeight: > 0 } ownerWindow)
        {
            maxWidth = Math.Min(maxWidth, ownerWindow.ActualWidth - 32);
            maxHeight = Math.Min(maxHeight, ownerWindow.ActualHeight - 32);
        }
        window.Width = Math.Max(window.MinWidth, Math.Min(window.Width, maxWidth));
        window.Height = Math.Max(window.MinHeight, Math.Min(window.Height, maxHeight));
        _open = window;
        window.Show();
        return window;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        OpenVisionLanguageService.LanguageChanged -= OnLanguageChanged;
        OvlTheme.PaletteChanged -= OnPaletteChanged;
        _viewModel.Dispose();
        if (ReferenceEquals(_open, this)) _open = null;
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnLanguageChanged(sender, e)));
            return;
        }
        Build();
        if (IsLoaded) Dispatcher.BeginInvoke(new Action(RefreshPreviewNotes), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    // 떠 있는 창 안의 컨트롤(ToolTip · ContextMenu)은 일반 패널에 넣을 수 없다(WPF가 Popup 밖 부모를 거부). 트리 밖에서 실제 테마 스타일로 배치해 그림으로 옮긴다.
    // 트리 밖 요소는 자원 변경 알림을 받지 않으므로 팔레트가 바뀌면 다시 만들어 그린다.
    private void OnPaletteChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnPaletteChanged(sender, e)));
            return;
        }
        foreach (var (image, make) in _popupImages) RenderPopup(image, make(false));
    }

    private Image PopupImage(Func<bool, FrameworkElement> make)
    {
        var image = new Image { Stretch = Stretch.Fill, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, SnapsToDevicePixels = true };
        _popupImages.Add((image, make));
        RenderPopup(image, make(true));
        return image;
    }

    private static void RenderPopup(Image image, FrameworkElement element)
    {
        const double scale = 3; // 2–3배 확대 조각에서도 흐리지 않게 3배로 그린다.
        element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        element.Arrange(new Rect(element.DesiredSize));
        element.UpdateLayout();
        var width = Math.Max(1, element.ActualWidth);
        var height = Math.Max(1, element.ActualHeight);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(width * scale), (int)Math.Ceiling(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bitmap.Render(element);
        bitmap.Freeze();
        image.Source = bitmap;
        image.Width = width;
        image.Height = height;
    }

    // ===== 만들기 =====

    private void Build()
    {
        _cells.Clear();
        _notes.Clear();
        _unsupported.Clear();
        _popupImages.Clear();
        Sections.Children.Clear();

        BuildButtons();
        BuildChoices();
        BuildInputs();
        BuildPropertyRows();
        BuildLists();

        _unsupportedSummary = Text(string.Empty, "Ovl.Text.Caption");
        _unsupportedSummary.Margin = new Thickness(0, 24, 0, 0);
        _unsupportedSummary.TextWrapping = TextWrapping.Wrap;
        _unsupportedSummary.Visibility = Visibility.Collapsed;
        AutomationProperties.SetAutomationId(_unsupportedSummary, "ThemeGallery.UnsupportedPreviews");
        Sections.Children.Add(_unsupportedSummary);
    }

    private static readonly ThemeGalleryState[] Columns =
        [ThemeGalleryState.Normal, ThemeGalleryState.Hover, ThemeGalleryState.Pressed, ThemeGalleryState.Focused, ThemeGalleryState.Disabled, ThemeGalleryState.Selected, ThemeGalleryState.Error, ThemeGalleryState.ReadOnly];

    private void BuildButtons()
    {
        AddHeading(T("Buttons", "단추", "Buttons"),
            T("Buttons.Why", "색과 상태는 테마만 정한다. 화면은 종류(기본 · 주 · 약한 · 위험 · 아이콘 · 링크)와 크기(작게 24 · 보통 28 · 크게 32)만 고른다.",
                "Only the theme decides colors and states. A screen picks the kind (default, primary, subtle, danger, icon, link) and the size (small 24, medium 28, large 32)."));
        var grid = StateGrid(SelectedHeader());
        var cancel = T("Sample.Discard", "변경 취소", "Discard changes");
        AddRow(grid, "Button", T("Row.Button", "기본 단추", "Default button"), Implicit("Button"),
            s => s is ThemeGalleryState.Selected ? null : Apply(new Button { Content = cancel }, s), PressStates);
        AddRow(grid, "Button.Primary", T("Row.Primary", "주 단추", "Primary button"), "Ovl.Button.Primary",
            s => Apply(Styled(new Button { Content = T("Sample.Apply", "변경 적용", "Apply changes") }, "Ovl.Button.Primary"), s), PressStates);
        var fit = T("Sample.Fit", "전체 맞춤", "Fit all");
        // 고름 칸은 켜고 끄는 약한 단추(Ovl.ToggleButton.Subtle)다. 단추(Button)에는 고름 상태가 없다.
        AddRow(grid, "Button.Subtle", T("Row.Subtle", "약한 단추", "Subtle button"), "Ovl.Button.Subtle",
            s => s is ThemeGalleryState.Selected
                ? Apply(Styled(new ToggleButton { Content = fit, ToolTip = "Ovl.ToggleButton.Subtle" }, "Ovl.ToggleButton.Subtle"), s)
                : Apply(Styled(new Button { Content = fit }, "Ovl.Button.Subtle"), s), [.. PressStates, ThemeGalleryState.Selected]);
        AddRow(grid, "Button.Danger", T("Row.Danger", "위험 단추", "Danger button"), "Ovl.Button.Danger",
            s => Apply(Styled(new Button { Content = T("Sample.Delete", "삭제", "Delete") }, "Ovl.Button.Danger"), s), PressStates);
        AddRow(grid, "OvlIconButton", T("Row.IconButton", "아이콘 단추", "Icon button"), "OvlIconButton",
            s => Apply(new OvlIconButton { Content = "⋯", ToolTip = T("Sample.More", "더 보기", "More") }, s), PressStates);
        AddRow(grid, "ToggleButton", T("Row.Toggle", "켜고 끄는 단추", "Toggle button"), Implicit("ToggleButton"),
            s => Apply(new ToggleButton { Content = T("Sample.View3D", "3D 보기", "3D view") }, s), [.. PressStates, ThemeGalleryState.Selected]);
        AddRow(grid, "RepeatButton", T("Row.Repeat", "누르는 동안 반복", "Repeat button"), Implicit("RepeatButton"),
            s => Apply(new RepeatButton { Content = "+0.1" }, s), PressStates);
        AddRow(grid, "Button.Link", T("Row.Link", "링크", "Link"), "Ovl.Button.Link",
            s => Apply(Styled(new Button { Content = T("Sample.Uses", "사용하는 스텝 3개", "3 steps use this") }, "Ovl.Button.Link"), s),
            [ThemeGalleryState.Normal, ThemeGalleryState.Hover, ThemeGalleryState.Focused, ThemeGalleryState.Disabled]);
        Sections.Children.Add(Surface(grid));

        var sizes = Row();
        var add = T("Sample.Add", "추가", "Add");
        sizes.Children.Add(Sized(new Button { Content = T("Size.Small24", "작게 24", "Small 24") }, OvlControlSize.Small));
        sizes.Children.Add(Sized(new Button { Content = T("Size.Medium28", "보통 28", "Medium 28") }, OvlControlSize.Medium));
        sizes.Children.Add(Sized(new Button { Content = T("Size.Large32", "크게 32", "Large 32") }, OvlControlSize.Large));
        sizes.Children.Add(Sized(Styled(new Button { Content = T("Size.Small", "작게", "Small") }, "Ovl.Button.Primary"), OvlControlSize.Small));
        sizes.Children.Add(Sized(Styled(new Button { Content = T("Size.Medium", "보통", "Medium") }, "Ovl.Button.Primary"), OvlControlSize.Medium));
        sizes.Children.Add(Sized(Styled(new Button { Content = T("Size.Large", "크게", "Large") }, "Ovl.Button.Primary"), OvlControlSize.Large));
        var smallIcon = new OvlIconButton { Icon = "studio.plus", ToolTip = add };
        smallIcon.SetResourceReference(WidthProperty, "Ovl.Size.Control.Small");
        smallIcon.SetResourceReference(HeightProperty, "Ovl.Size.Control.Small");
        sizes.Children.Add(smallIcon);
        sizes.Children.Add(new OvlIconButton { Icon = "studio.plus", ToolTip = add });
        var withIcon = new StackPanel { Orientation = Orientation.Horizontal };
        withIcon.Children.Add(new OvlIcon { Kind = "studio.plus", Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
        withIcon.Children.Add(new TextBlock { Text = add, VerticalAlignment = VerticalAlignment.Center });
        sizes.Children.Add(new Button { Content = withIcon });
        Sections.Children.Add(Box(T("Sizes", "크기", "Sizes"), sizes, top: 10));
    }

    private void BuildChoices()
    {
        AddHeading(T("Choices", "고르기 · 탭", "Choices · tabs"),
            T("Choices.Why", "둘 · 셋 중 하나는 세그먼트, 화면 전환은 탭 막대. 둘 다 채운 막대 안에서 고른 칸만 흰 칸으로 올린다(작업 탭 A안 · 세그먼트 D6과 같은 모양).",
                "Use a segmented control to pick one of two or three and a tab strip to switch views. Both raise only the chosen cell as a white cell inside a filled track (same look as work tabs plan A and segment D6)."));
        var grid = StateGrid(SelectedHeader());
        var basic = T("Sample.Basic", "기본", "Basic");
        var all = T("Sample.All", "전체", "All");
        AddRow(grid, "OvlSegmented", T("Row.Segmented", "세그먼트", "Segmented"), "OvlSegmented", s =>
        {
            var first = new OvlSegmentedItem { Content = basic };
            var second = new OvlSegmentedItem { Content = all };
            var strip = new OvlSegmented();
            strip.Items.Add(first);
            strip.Items.Add(second);
            strip.SelectedItem = s is ThemeGalleryState.Selected ? first : second;
            Apply(first, s);
            return (strip, first);
        }, [.. PressStates, ThemeGalleryState.Selected]);
        var process = T("Sample.Process", "공정", "Process");
        AddRow(grid, "OvlTabStrip", T("Row.TabStrip", "탭 막대", "Tab strip"), "OvlTabStrip", s =>
        {
            var item = new OvlTabStripItem { Content = process };
            OvlItem.SetLeading(item, "2");
            var strip = new OvlTabStrip();
            strip.Items.Add(item);
            if (s is ThemeGalleryState.Selected) strip.SelectedItem = item;
            Apply(item, s);
            return (strip, item);
        }, [.. PressStates, ThemeGalleryState.Selected]);
        var flow = T("Sample.Flow", "흐름", "Flow");
        var table = T("Sample.Table", "표", "Table");
        AddRow(grid, "TabControl", T("Row.TabControl", "내용 탭", "Content tabs"), Implicit("TabControl · TabItem"), s =>
        {
            var first = new TabItem { Header = flow };
            var second = new TabItem { Header = table };
            var tabs = new TabControl { HorizontalAlignment = HorizontalAlignment.Left };
            tabs.Items.Add(first);
            tabs.Items.Add(second);
            tabs.SelectedItem = s is ThemeGalleryState.Selected ? first : second;
            Apply(first, s);
            return (tabs, first);
        }, [.. PressStates, ThemeGalleryState.Selected]);
        AddRow(grid, "CheckBox", T("Row.CheckBox", "체크 상자", "Check box"), Implicit("CheckBox"),
            s => Apply(new CheckBox { Content = T("Sample.Continuous", "연속 입력", "Continuous input") }, s), FieldChoiceStates);
        AddRow(grid, "RadioButton", T("Row.Radio", "라디오 단추", "Radio button"), Implicit("RadioButton"),
            s => Apply(new RadioButton { Content = T("Sample.Once", "한 번만", "Once only"), GroupName = "ThemeGallery." + s }, s), FieldChoiceStates);
        Sections.Children.Add(Surface(grid));

        var extras = Row();
        var work = new OvlTabStrip();
        AddTab(work, "1", T("Sample.Layout", "장비 배치", "Equipment layout"), null);
        AddTab(work, "2", process, null);
        AddTab(work, "3", T("Sample.Vision", "비전 설정", "Vision setup"), null);
        AddTab(work, "4", T("Sample.Verify", "검증", "Verification"), null);
        work.SelectedIndex = 0;
        extras.Children.Add(Box(T("WorkTabs", "작업 탭 막대 (셸)", "Work tabs (shell)"), work));
        var panel = new OvlTabStrip();
        AddTab(panel, null, T("Sample.Devices", "장치", "Devices"), "12");
        AddTab(panel, null, T("Sample.Alarms", "알람", "Alarms"), "0");
        AddTab(panel, null, T("Sample.Log", "기록", "Log"), null);
        panel.SelectedIndex = 0;
        extras.Children.Add(Box(T("PanelTabs", "패널 탭 (개수 표시)", "Panel tabs (with counts)"), panel));
        var segments = Row(gap: 12);
        segments.Children.Add(Segments(1, T("Sample.Release", "해제", "Release"), "ON", "OFF"));
        segments.Children.Add(Segments(1, "×1", "×2", "×4"));
        extras.Children.Add(Box(T("ThreeSegments", "세그먼트 3칸", "Three-cell segments"), segments));
        extras.Margin = new Thickness(0, 10, 0, 0);
        Sections.Children.Add(extras);
    }

    private void BuildInputs()
    {
        AddHeading(T("Inputs", "입력", "Inputs"),
            T("Inputs.Why", "바꾼 값은 강조색 바탕, 오류는 빨간 테두리로 보인다. 오류 문구는 속성 줄이 입력 칸 바로 아래에 한 줄로 보인다(아래 속성 줄 묶음). 입력 칸 기본 모양(채움 · 테두리)은 결정 2를 따른다.",
                "A changed value shows an accent background and an error shows a red border. The property row shows the error message on one line right below the field (see property rows below). The default field look (filled or outlined) follows decision 2."));
        var headers = new[]
        {
            T("State.Normal", "평소", "Normal"), T("State.Hover", "마우스 올림", "Hover"), "—", T("State.Focus", "포커스", "Focus"),
            T("State.Disabled", "꺼짐", "Disabled"), T("State.Changed", "바꾼 값", "Changed"), T("State.Error", "오류", "Error"), T("State.ReadOnly", "읽기 전용", "Read-only"),
        };
        var grid = StateGrid(headers);
        var conveyor = T("Sample.Conveyor", "컨베이어 1", "Conveyor 1");
        AddRow(grid, "TextBox", T("Row.TextBox", "글 입력", "Text"), Implicit("TextBox"),
            s => Apply(new TextBox { Text = conveyor, Width = 150 }, s), FieldStates);
        AddRow(grid, "PasswordBox", T("Row.Password", "암호 입력", "Password"), Implicit("PasswordBox"),
            s => Apply(new PasswordBox { Password = "12345678", Width = 150 }, s),
            [ThemeGalleryState.Normal, ThemeGalleryState.Hover, ThemeGalleryState.Focused, ThemeGalleryState.Disabled]);
        var find = T("Sample.FindName", "이름 찾기", "Find by name");
        var servo = T("Sample.Servo", "서보", "Servo");
        AddRow(grid, "OvlSearchBox", T("Row.Search", "검색 입력", "Search"), "OvlSearchBox",
            s => Apply(new OvlSearchBox { Placeholder = find, Text = s is ThemeGalleryState.Focused ? servo : string.Empty, Width = 150, ClearButtonText = T("Sample.Clear", "지우기", "Clear") }, s),
            [ThemeGalleryState.Normal, ThemeGalleryState.Hover, ThemeGalleryState.Focused, ThemeGalleryState.Disabled]);
        AddRow(grid, "OvlNumericBox", T("Row.Numeric", "숫자 입력", "Number"), "OvlNumericBox", s =>
        {
            var box = new OvlNumericBox { Unit = "mm/s", Decimals = 1, Minimum = 0, Maximum = 1000, Width = 150 };
            if (s is ThemeGalleryState.Error) box.Text = "-5.0";
            else box.Value = 120;
            return Apply(box, s);
        }, FieldStates);
        var topCamera = T("Sample.TopCamera", "상면 카메라", "Top camera");
        AddRow(grid, "ComboBox", T("Row.Combo", "콤보 상자", "Combo box"), Implicit("ComboBox"), s =>
        {
            var combo = new ComboBox { Width = 150 };
            combo.Items.Add(topCamera);
            combo.SelectedIndex = 0;
            return Apply(combo, s);
        }, FieldStates);
        AddRow(grid, "Slider", T("Row.Slider", "슬라이더", "Slider"), Implicit("Slider"),
            s => Apply(new Slider { Minimum = 0, Maximum = 100, Value = 55, Width = 120 }, s),
            [ThemeGalleryState.Normal, ThemeGalleryState.Hover, ThemeGalleryState.Focused, ThemeGalleryState.Disabled]);
        Sections.Children.Add(Surface(grid));
    }

    private void BuildPropertyRows()
    {
        AddHeading(T("Rows", "속성 줄 · 묶음", "Property rows · sections"),
            T("Rows.Why", "이름 | 값 한 줄. 이름 40%, 값은 남은 폭 전부, 숫자는 오른쪽 맞춤이고 단위 자리는 폭이 같아 숫자 끝이 한 줄로 맞는다. 묶음 머리는 작은 굵은 글 한 줄이고 상자 · 선이 없다.",
                "One name | value line. The name takes 40% and the value the rest; numbers are right-aligned and the unit column has one width so number ends line up. A section header is one line of small bold text with no box or line."));
        var row = Row();

        var motion = new OvlSection { Header = T("Sample.Motion", "이동", "Motion") };
        motion.Items.Add(Property("OvlPropertyRow", ThemeGalleryState.Normal, T("Sample.Stroke", "스트로크", "Stroke"), Number(300, "mm", 1)));
        var speed = Property("OvlPropertyRow", ThemeGalleryState.Changed, T("Sample.Speed", "속도", "Speed"), Number(150, "mm/s", 1));
        speed.IsDirty = true;
        motion.Items.Add(speed);
        motion.Items.Add(Property(null, ThemeGalleryState.Normal, T("Sample.Accel", "가속 시간", "Acceleration time"), Number(0.2, "s", 2)));
        var home = Property("OvlPropertyRow", ThemeGalleryState.Error, T("Sample.Home", "원점 위치", "Home position"), Number(320, "mm", 1));
        home.ErrorText = T("Sample.HomeError", "스트로크 300.0 mm 안의 값을 넣으세요.", "Enter a value within the 300.0 mm stroke.");
        motion.Items.Add(home);
        var connect = new OvlSection { Header = T("Sample.Connection", "연결", "Connection") };
        var done = new ComboBox();
        done.Items.Add(T("Sample.InPosition", "X축 정위치", "X-axis in position"));
        done.SelectedIndex = 0;
        connect.Items.Add(Property(null, ThemeGalleryState.Normal, T("Sample.DoneSignal", "완료 신호", "Done signal"), done));
        connect.Items.Add(Property(null, ThemeGalleryState.Normal, T("Sample.Direction", "방향", "Direction"),
            Segments(0, T("Sample.Forward", "정방향", "Forward"), T("Sample.Reverse", "역방향", "Reverse"))));
        connect.Items.Add(Property("OvlPropertyRow", ThemeGalleryState.ReadOnly, T("Sample.ScreenTag", "화면 태그", "Screen tag"), new TextBox { Text = "AX-01", IsReadOnly = true }));
        var sectionStack = new StackPanel();
        sectionStack.Children.Add(motion);
        sectionStack.Children.Add(connect);
        Register("OvlSection", ThemeGalleryState.Normal, motion);
        var sectionBox = Box("OvlSection + OvlPropertyRow", sectionStack);
        sectionBox.Width = 340;
        row.Children.Add(sectionBox);

        var right = new StackPanel();
        var badges = Row(gap: 8);
        badges.Children.Add(Badge("AX-01", OvlBadgeTone.Neutral));
        badges.Children.Add(Badge(T("Sample.Ok", "정상", "OK"), OvlBadgeTone.Ok));
        badges.Children.Add(Badge(T("Sample.Warn2", "경고 2", "Warning 2"), OvlBadgeTone.Warn));
        badges.Children.Add(Badge("NG", OvlBadgeTone.Bad));
        badges.Children.Add(Badge(T("Sample.Draft", "초안", "Draft"), OvlBadgeTone.Info));
        badges.Children.Add(Badge(T("Sample.Changed", "바뀜", "Changed"), OvlBadgeTone.Accent));
        var disabledBadge = Badge(T("Sample.Off", "꺼짐", "Off"), OvlBadgeTone.Neutral);
        disabledBadge.IsEnabled = false;
        Register("OvlBadge", ThemeGalleryState.Disabled, disabledBadge);
        badges.Children.Add(disabledBadge);
        var dot = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        dot.Children.Add(Styled(new Border { Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center }, "Ovl.StatusDot.Ok"));
        dot.Children.Add(Text(T("Sample.Saved", "저장됨", "Saved"), "Ovl.Text.Body"));
        badges.Children.Add(dot);
        right.Children.Add(Caption(T("Badges", "배지 (네모, 알약 모양 아님) · 상태 점", "Badges (square, not pill) · status dot")));
        right.Children.Add(badges);

        // 카드 세 장 모두 고르는 카드(Ovl.Card.Selectable): 평소 · 올림(미리 보기) · 고름(목록 안에서 고른 줄). 시안 .card / .card.h / .card.on.
        right.Children.Add(Caption(T("Cards", "카드 (평소 · 올림 · 고름)", "Cards (normal · hover · selected)"), 16));
        var cards = Row(gap: 12);
        var normalCard = Card(T("Sample.Vision2D", "2D 비전 검사", "2D vision inspection"), T("Sample.Vision2DSub", "컨베이어 · 카메라 1대", "Conveyor · 1 camera"), "Ovl.Card.Selectable");
        Register("Card.Selectable", ThemeGalleryState.Normal, normalCard);
        cards.Children.Add(normalCard);
        var hoverCard = Card(T("Sample.Height3D", "3D 높이 검사", "3D height inspection"), T("Sample.Height3DSub", "갠트리 · 프로파일 센서", "Gantry · profile sensor"), "Ovl.Card.Selectable");
        cards.Children.Add(Cell("Card.Selectable", ThemeGalleryState.Hover, Apply(hoverCard, ThemeGalleryState.Hover)));
        var cardList = new ListBox { Background = null, Padding = new Thickness(0) };
        cardList.SetResourceReference(StyleProperty, "Ovl.ListBox.Plain");
        // 카드를 담는 칸은 바탕 · 고른 칸을 그리지 않는다(앱 화면과 같은 Ovl.ListBoxItem.Card). 고른 모양은 카드 테두리(cta-bg)만 보인다.
        cardList.ItemContainerStyle = (Style)FindResource("Ovl.ListBoxItem.Card");
        var cardItem = new ListBoxItem { Content = Card(T("Sample.Tray", "트레이 분류", "Tray sorting"), T("Sample.TraySub", "로봇 · 배출 위치 3곳", "Robot · 3 exit positions"), "Ovl.Card.Selectable"), Padding = new Thickness(0) };
        cardList.Items.Add(cardItem);
        cardList.SelectedItem = cardItem;
        Register("Card.Selectable", ThemeGalleryState.Selected, cardItem);
        cards.Children.Add(cardList);
        right.Children.Add(cards);

        right.Children.Add(Caption(T("Feedback", "도움말 · 진행 막대 · 스크롤 막대", "Tooltip · progress bar · scroll bar"), 16));
        var feedback = Row(gap: 16);
        feedback.Children.Add(TipSample(T("Sample.Tip", "저장된 원점 위치로 이동합니다", "Moves to the saved home position")));
        var progress = new ProgressBar { Minimum = 0, Maximum = 100, Value = 62, Width = 150, VerticalAlignment = VerticalAlignment.Center };
        Register("ProgressBar", ThemeGalleryState.Normal, progress);
        feedback.Children.Add(progress);
        foreach (var state in new[] { ThemeGalleryState.Normal, ThemeGalleryState.Hover, ThemeGalleryState.Pressed })
        {
            var bar = new ScrollBar { Orientation = Orientation.Vertical, Height = 110, Minimum = 0, Maximum = 100, ViewportSize = 40, Value = 10 };
            feedback.Children.Add(Cell("ScrollBar", state, Apply(bar, state)));
        }
        right.Children.Add(feedback);
        row.Children.Add(Box(null, right));

        var folding = new StackPanel { Width = 300 };
        var expander = new Expander { Header = T("Sample.Advanced", "고급", "Advanced"), IsExpanded = true };
        var retry = new StackPanel();
        retry.Children.Add(Property(null, ThemeGalleryState.Normal, T("Sample.Retry", "재시도 횟수", "Retry count"), Number(3, null, 0)));
        expander.Content = retry;
        Register("Expander", ThemeGalleryState.Normal, expander);
        folding.Children.Add(expander);
        var group = new GroupBox { Header = T("Sample.Homing", "원점 복귀", "Homing"), Margin = new Thickness(0, 12, 0, 0) };
        group.Content = new CheckBox { Content = T("Sample.HomeOnStart", "시작할 때 원점 복귀", "Home on start"), IsChecked = true };
        Register("GroupBox", ThemeGalleryState.Normal, group);
        folding.Children.Add(group);
        row.Children.Add(Box(T("Folding", "접는 묶음 · 묶음 상자", "Expander · group box"), folding));
        Sections.Children.Add(row);
    }

    private void BuildLists()
    {
        AddHeading(T("Lists", "목록 · 트리 · 표 · 메뉴", "Lists · tree · table · menu"),
            T("Lists.Why", "목록 줄은 아이콘 + 이름 + 옅은 보조 줄. 목록 바탕은 채운 회색, 고른 줄만 흰 칸. 줄 사이 선은 두지 않는다. 표는 머리 아래와 줄 아래 1px 선만 둔다.",
                "A list row is an icon, a name and a faint second line. The list has a filled gray background and only the chosen row is white, with no lines between rows. A table has only a 1px line under the header and under each row."));
        var row = Row();

        // 트리: 시안 .tree 순서(평소 · 올림 · 고름 · 키보드 포커스 · 꺼짐) + 접힌 묶음.
        var tree = new TreeView { Width = 270 };
        var transfer = new TreeViewItem { Header = GroupHeader(T("Sample.TransferUnit", "이송 유닛", "Transfer unit"), "4"), IsExpanded = true };
        transfer.Items.Add(TreeRow(ThemeGalleryState.Normal, "studio.axis", T("Sample.XServo", "X축 서보", "X-axis servo"), T("Sample.XServoSub", "AX-01 · 스트로크 300 mm", "AX-01 · stroke 300 mm")));
        transfer.Items.Add(TreeRow(ThemeGalleryState.Hover, "studio.cylinder", T("Sample.Stopper", "정지 실린더", "Stopper cylinder"), "CY-01 · " + StateName(ThemeGalleryState.Hover)));
        transfer.Items.Add(TreeRow(ThemeGalleryState.Selected, "studio.camera2d", topCameraName(), "CAM-01 · " + StateName(ThemeGalleryState.Selected)));
        transfer.Items.Add(TreeRow(ThemeGalleryState.Focused, "studio.sensor", T("Sample.Arrival", "도착 센서", "Arrival sensor"), "PS-02 · " + StateName(ThemeGalleryState.Focused)));
        transfer.Items.Add(TreeRow(ThemeGalleryState.Disabled, "studio.sensor", T("Sample.ExitSensor", "배출 센서", "Exit sensor"), "PS-03 · " + StateName(ThemeGalleryState.Disabled)));
        tree.Items.Add(transfer);
        tree.Items.Add(new TreeViewItem { Header = GroupHeader(T("Sample.InspectUnit", "검사 유닛", "Inspection unit"), "3") });
        var treeStack = new StackPanel();
        treeStack.Children.Add(tree);
        treeStack.Children.Add(Caption("OvlItemRow · TreeView · TreeViewItem (" + T("Implicit", "암시적", "implicit") + ")", 6));
        row.Children.Add(treeStack);

        // 목록: ListBoxItem 상태 6개(누름 = 고른 모양 미리 보임). 담는 칸 여백 0 → 줄 여백 · 포커스 고리는 OvlItemRow가 칸 가장자리에 맞춘다.
        var list = new ListBox { Width = 270 };
        var itemStyle = new Style(typeof(ListBoxItem), (Style)FindResource(typeof(ListBoxItem)));
        itemStyle.Setters.Add(new Setter(PaddingProperty, new Thickness(0)));
        itemStyle.Setters.Add(new Setter(MarginProperty, new Thickness(0, 0, 0, 2)));
        list.ItemContainerStyle = itemStyle;
        var rows = new (ThemeGalleryState State, string Icon, string Title, string Tag)[]
        {
            (ThemeGalleryState.Normal, "studio.axis", T("Sample.XServo", "X축 서보", "X-axis servo"), "AX-01"),
            (ThemeGalleryState.Hover, "studio.cylinder", T("Sample.Stopper", "정지 실린더", "Stopper cylinder"), "CY-01"),
            (ThemeGalleryState.Pressed, "studio.conveyor", T("Sample.Conveyor2", "이송 컨베이어", "Transfer conveyor"), "CV-01"),
            (ThemeGalleryState.Focused, "studio.sensor", T("Sample.Arrival", "도착 센서", "Arrival sensor"), "PS-02"),
            (ThemeGalleryState.Disabled, "studio.sensor", T("Sample.ExitSensor", "배출 센서", "Exit sensor"), "PS-03"),
            (ThemeGalleryState.Selected, "studio.camera2d", topCameraName(), "CAM-01"),
        };
        foreach (var (state, icon, title, tag) in rows)
        {
            var itemRow = new OvlItemRow { Icon = icon, Title = title, Subtitle = tag + " · " + StateName(state) };
            var container = new ListBoxItem { Content = itemRow };
            list.Items.Add(container);
            switch (state)
            {
                case ThemeGalleryState.Hover: OvlPreview.SetState(container, OvlPreviewState.Hover); break;
                case ThemeGalleryState.Pressed: OvlPreview.SetState(container, OvlPreviewState.Pressed); break;
                case ThemeGalleryState.Focused: OvlPreview.SetState(itemRow, OvlPreviewState.Focused); break;
                case ThemeGalleryState.Disabled: container.IsEnabled = false; break;
                case ThemeGalleryState.Selected: list.SelectedItem = container; break;
            }
            Register("ListBoxItem", state, state is ThemeGalleryState.Focused ? itemRow : container);
            Register("OvlItemRow", state, itemRow);
        }
        var listStack = new StackPanel();
        listStack.Children.Add(list);
        listStack.Children.Add(Caption("OvlItemRow · ListBox · ListBoxItem (" + T("Implicit", "암시적", "implicit") + ")", 6));
        row.Children.Add(listStack);

        // 표: 머리 · 줄 아래 1px 선, 03 고름.
        var grid = new DataGrid { AutoGenerateColumns = false, IsReadOnly = true, HeadersVisibility = DataGridHeadersVisibility.Column, CanUserAddRows = false, MinWidth = 330, HorizontalAlignment = HorizontalAlignment.Left };
        grid.Columns.Add(new DataGridTextColumn { Header = T("Col.Order", "순서", "No."), Binding = new Binding(nameof(StepRow.Order)) });
        grid.Columns.Add(new DataGridTextColumn { Header = T("Col.Step", "스텝", "Step"), Binding = new Binding(nameof(StepRow.Step)) });
        grid.Columns.Add(new DataGridTextColumn { Header = T("Col.Target", "대상", "Target"), Binding = new Binding(nameof(StepRow.Target)) });
        grid.Columns.Add(new DataGridTextColumn { Header = T("Col.Time", "시간", "Time"), Binding = new Binding(nameof(StepRow.Time)) });
        var steps = new[]
        {
            new StepRow("01", T("Sample.Feed", "제품 투입", "Product feed"), T("Sample.FeedPos", "투입 위치", "Feed position"), "0.40 s"),
            new StepRow("02", T("Sample.StopperExtend", "정지 실린더 전진", "Stopper cylinder extend"), T("Sample.Stopper", "정지 실린더", "Stopper cylinder"), "0.25 s"),
            new StepRow("03", T("Sample.Capture", "촬영", "Capture"), topCameraName(), "0.12 s"),
            new StepRow("04", T("Sample.Exit", "배출", "Exit"), T("Sample.ExitPos", "배출 위치", "Exit position"), "0.60 s"),
        };
        grid.ItemsSource = steps;
        grid.SelectedIndex = 2;
        Register("DataGrid", ThemeGalleryState.Selected, grid);
        row.Children.Add(Box(T("Table", "표 (DataGrid)", "Table (DataGrid)"), StackOf(grid, Caption(T("Table.Caption", "평소 · 고름(03)", "Normal · selected (03)"), 6))));

        // 메뉴: ContextMenu를 띄우지 않고 펼친 모양을 그림으로 보인다. 복제 = 올림, 사용하는 스텝 없음 = 꺼짐.
        var menu = MenuSample(T("Sample.InsertStep", "스텝 삽입", "Insert step"), T("Sample.Duplicate", "복제", "Duplicate"), T("Sample.TestMotion", "동작 시험", "Test motion"),
            T("Sample.NoSteps", "사용하는 스텝 없음", "No steps use this"), T("Sample.Delete", "삭제", "Delete"));
        row.Children.Add(StackOf(menu, Caption("ContextMenu · MenuItem (" + T("Implicit", "암시적", "implicit") + ")", 6)));

        var type = new StackPanel();
        type.Children.Add(TypeLine(T("Type.Title", "화면 제목", "Screen title"), "Ovl.Text.Title", "Ovl.Text.Title 16/600"));
        type.Children.Add(TypeLine(T("Type.Section", "묶음 이름", "Section name"), "Ovl.Text.Section", "Ovl.Text.Section 12.5/600"));
        type.Children.Add(TypeLine(T("Type.Body", "본문 · 값", "Body · value"), "Ovl.Text.Body", "Ovl.Text.Body 12.5"));
        type.Children.Add(TypeLine(T("Type.Label", "이름표 · 보조", "Label · secondary"), "Ovl.Text.Label", "Ovl.Text.Label 12"));
        type.Children.Add(TypeLine(T("Type.Caption", "작은 글", "Small text"), "Ovl.Text.Caption", "Ovl.Text.Caption 11"));
        type.Children.Add(TypeLine("120.000", "Ovl.Text.Mono", "Ovl.Text.Mono 12"));
        row.Children.Add(Box(T("Type", "글자", "Text"), type));
        Sections.Children.Add(row);
        Sections.Children.Add(BuildFrame());

        string topCameraName() => T("Sample.TopCamera", "상면 카메라", "Top camera");
    }

    // 창 틀 컨트롤(이름표 · 칸 나누기 · 상태 줄). 모두 암시적 스타일이다. 칸 나누기 올림은 OvlPreview.State로 고정한다.
    private FrameworkElement BuildFrame()
    {
        var row = Row();
        row.Margin = new Thickness(0, 12, 0, 0);

        var labels = new StackPanel();
        foreach (var state in new[] { ThemeGalleryState.Normal, ThemeGalleryState.Disabled })
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            var box = new TextBox { Text = T("Sample.Conveyor", "컨베이어 1", "Conveyor 1"), Width = 150 };
            var label = Apply(new Label { Content = T("Sample.Name", "이름", "Name"), Target = box, MinWidth = 60 }, state);
            box.IsEnabled = label.IsEnabled;
            Register("Label", state, label);
            line.Children.Add(label);
            line.Children.Add(box);
            labels.Children.Add(line);
        }
        row.Children.Add(Box(T("Frame.Label", "이름표 (Label, 암시적) · 평소 · 꺼짐", "Label (implicit) · normal · disabled"), labels));

        // 칸 나누기: [칸 | 나누기(평소) | 칸 | 나누기(올림) | 칸]. 나누기 폭 · 색은 암시적 GridSplitter 스타일이 정한다.
        var split = new Grid { Width = 300, Height = 64 };
        for (var i = 0; i < 5; i++) split.ColumnDefinitions.Add(new ColumnDefinition { Width = i % 2 == 0 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
        for (var i = 0; i < 3; i++)
        {
            var pane = new Border { CornerRadius = new CornerRadius(4) };
            pane.SetResourceReference(Border.BackgroundProperty, "Ovl.list-bg");
            Grid.SetColumn(pane, i * 2);
            split.Children.Add(pane);
        }
        foreach (var (state, column) in new[] { (ThemeGalleryState.Normal, 1), (ThemeGalleryState.Hover, 3) })
        {
            var splitter = Apply(new GridSplitter { HorizontalAlignment = HorizontalAlignment.Stretch, ResizeBehavior = GridResizeBehavior.PreviousAndNext, Margin = new Thickness(4, 0, 4, 0) }, state);
            Grid.SetColumn(splitter, column);
            Register("GridSplitter", state, splitter);
            split.Children.Add(splitter);
        }
        row.Children.Add(Box(T("Frame.Splitter", "칸 나누기 (GridSplitter, 암시적) · 평소 · 마우스 올림", "Splitter (GridSplitter, implicit) · normal · hover"), split));

        var status = new StatusBar { Width = 420 };
        var ready = new StackPanel { Orientation = Orientation.Horizontal };
        ready.Children.Add(Styled(new Border { Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center }, "Ovl.StatusDot.Ok"));
        ready.Children.Add(new TextBlock { Text = T("Sample.Ready", "준비", "Ready") });
        status.Items.Add(new StatusBarItem { Content = ready });
        status.Items.Add(new StatusBarItem { Content = T("Sample.RunAt", "실행 #12 · 14:02", "Run #12 · 14:02") });
        status.Items.Add(new StatusBarItem { Content = T("Sample.Devices12", "장치 12개", "12 devices") });
        Register("StatusBar", ThemeGalleryState.Normal, status);
        row.Children.Add(Box(T("Frame.StatusBar", "상태 줄 (StatusBar, 암시적)", "Status bar (StatusBar, implicit)"), status));

        var section = new StackPanel();
        var heading = Caption(T("Frame", "이름표 · 칸 나누기 · 상태 줄", "Label · splitter · status bar"), 16);
        section.Children.Add(heading);
        section.Children.Add(row);
        return section;
    }

    // ===== 미리 보기 지원 확인 =====

    /// <summary>
    /// 올림 · 누름 · 포커스 칸마다 그 요소의 스타일(BasedOn 포함) · 템플릿에 OvlPreview.State 트리거가 있는지 본다. 없으면 칸 아래에 "고정 미리 보기 없음"을 보이고 맨 아래 목록에 적는다.
    /// 템플릿이 붙은 뒤(첫 그리기 · 배치 뒤)에 부른다. 시험은 배치 뒤 직접 부른다.
    /// </summary>
    public void RefreshPreviewNotes()
    {
        _unsupported.Clear();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var cell in _cells)
        {
            if (cell.State is not (ThemeGalleryState.Hover or ThemeGalleryState.Pressed or ThemeGalleryState.Focused)) continue;
            var supported = SupportsPreview(cell.Target, ToPreview(cell.State));
            foreach (var (noted, note) in _notes)
                if (ReferenceEquals(noted, cell)) note.Visibility = supported ? Visibility.Collapsed : Visibility.Visible;
            var label = cell.Control + " · " + StateName(cell.State);
            if (!supported && seen.Add(label)) _unsupported.Add(label);
        }
        if (_unsupportedSummary is null) return;
        _unsupportedSummary.Text = _unsupported.Count == 0
            ? string.Empty
            : T("Unsupported", "고정 미리 보기가 없는 칸(테마 스타일에 ovl:OvlPreview.State 트리거 없음):", "Cells without a fixed preview (no ovl:OvlPreview.State trigger in the theme style):") + " " + string.Join(", ", _unsupported);
        _unsupportedSummary.Visibility = _unsupported.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    internal static bool SupportsPreview(FrameworkElement element, OvlPreviewState state)
    {
        if (element is Control { Template: { } template } && TriggersMention(template.Triggers, state)) return true;
        for (var style = element.Style; style is not null; style = style.BasedOn)
            if (TriggersMention(style.Triggers, state)) return true;
        return false;
    }

    private static bool TriggersMention(TriggerCollection triggers, OvlPreviewState state)
    {
        foreach (var trigger in triggers)
        {
            switch (trigger)
            {
                case Trigger single when single.Property == OvlPreview.StateProperty && Equals(single.Value, state):
                    return true;
                case MultiTrigger multi when multi.Conditions.Any(c => c.Property == OvlPreview.StateProperty && Equals(c.Value, state)):
                    return true;
            }
        }
        return false;
    }

    private static OvlPreviewState ToPreview(ThemeGalleryState state) => state switch
    {
        ThemeGalleryState.Hover => OvlPreviewState.Hover,
        ThemeGalleryState.Pressed => OvlPreviewState.Pressed,
        ThemeGalleryState.Focused => OvlPreviewState.Focused,
        _ => OvlPreviewState.None,
    };

    // ===== 상태 적용 =====

    private static readonly ThemeGalleryState[] PressStates =
        [ThemeGalleryState.Normal, ThemeGalleryState.Hover, ThemeGalleryState.Pressed, ThemeGalleryState.Focused, ThemeGalleryState.Disabled];

    private static readonly ThemeGalleryState[] FieldChoiceStates =
        [ThemeGalleryState.Normal, ThemeGalleryState.Hover, ThemeGalleryState.Focused, ThemeGalleryState.Disabled, ThemeGalleryState.Selected];

    private static readonly ThemeGalleryState[] FieldStates =
        [ThemeGalleryState.Normal, ThemeGalleryState.Hover, ThemeGalleryState.Focused, ThemeGalleryState.Disabled, ThemeGalleryState.Changed, ThemeGalleryState.Error, ThemeGalleryState.ReadOnly];

    private static T Apply<T>(T element, ThemeGalleryState state) where T : FrameworkElement
    {
        switch (state)
        {
            case ThemeGalleryState.Hover: OvlPreview.SetState(element, OvlPreviewState.Hover); break;
            case ThemeGalleryState.Pressed: OvlPreview.SetState(element, OvlPreviewState.Pressed); break;
            case ThemeGalleryState.Focused: OvlPreview.SetState(element, OvlPreviewState.Focused); break;
            case ThemeGalleryState.Disabled: element.IsEnabled = false; break;
            case ThemeGalleryState.Selected when element is ToggleButton toggle: toggle.IsChecked = true; break;
            case ThemeGalleryState.Selected when element is ListBoxItem item: item.IsSelected = true; break;
            case ThemeGalleryState.Changed: OvlPropertyRow.SetIsDirty(element, true); break;
            case ThemeGalleryState.Error: MarkError(element); break;
            case ThemeGalleryState.ReadOnly when element is TextBoxBase text: text.IsReadOnly = true; break;
            case ThemeGalleryState.ReadOnly when element is ComboBox combo: combo.IsReadOnly = true; break;
        }
        return element;
    }

    // Validation 오류를 직접 만든다(Tag에 고정 값을 묶고 그 묶음을 오류로 표시). 테마 템플릿의 Validation.HasError 트리거가 오류 모양을 그리고,
    // WPF 기본 빨간 상자 장식은 끈다(ErrorTemplate null). 실제 화면의 오류 문구는 OvlPropertyRow.ErrorText가 맡는다(속성 줄 묶음 참고).
    private static void MarkError(FrameworkElement element)
    {
        Validation.SetErrorTemplate(element, null);
        var expression = BindingOperations.SetBinding(element, TagProperty, new Binding { Source = nameof(ThemeGalleryState.Error), Mode = BindingMode.OneTime });
        Validation.MarkInvalid(expression, new ValidationError(new ExceptionValidationRule(), expression, nameof(ThemeGalleryState.Error), null));
    }

    // ===== 격자 =====

    private string[] SelectedHeader() =>
    [
        T("State.Normal", "평소", "Normal"), T("State.Hover", "마우스 올림", "Hover"), T("State.Pressed", "누름", "Pressed"), T("State.KeyFocus", "키보드 포커스", "Keyboard focus"),
        T("State.Disabled", "꺼짐", "Disabled"), T("State.Selected", "고름 · 켜짐", "Selected · on"), T("State.Error", "오류", "Error"), T("State.ReadOnly", "읽기 전용", "Read-only"),
    ];

    private Grid StateGrid(string[] headers)
    {
        var grid = new Grid { Margin = new Thickness(12, 6, 12, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        for (var i = 0; i < Columns.Length; i++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 92 });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, MinHeight = 26 });
        var head = Text(T("Col.Control", "컨트롤", "Control"), "Ovl.Text.Caption");
        head.SetResourceReference(TextBlock.FontWeightProperty, "Ovl.FontWeight.TableHeader");
        head.VerticalAlignment = VerticalAlignment.Center;
        head.Margin = new Thickness(6, 0, 6, 0);
        grid.Children.Add(head);
        for (var i = 0; i < headers.Length; i++)
        {
            var label = Text(headers[i], "Ovl.Text.Caption");
            label.SetResourceReference(TextBlock.FontWeightProperty, "Ovl.FontWeight.TableHeader");
            label.VerticalAlignment = VerticalAlignment.Center;
            label.Margin = new Thickness(6, 0, 6, 0);
            Grid.SetColumn(label, i + 1);
            grid.Children.Add(label);
        }
        return grid;
    }

    private void AddRow(Grid grid, string control, string name, string key, Func<ThemeGalleryState, FrameworkElement?> factory, ThemeGalleryState[] states, ThemeGalleryState[]? notInTheme = null) =>
        AddRow(grid, control, name, key, s => factory(s) is { } e ? (e, e) : ((FrameworkElement, FrameworkElement)?)null, states, notInTheme);

    private void AddRow(Grid grid, string control, string name, string key, Func<ThemeGalleryState, (FrameworkElement Shown, FrameworkElement Target)?> factory, ThemeGalleryState[] states, ThemeGalleryState[]? notInTheme = null)
    {
        var rowIndex = grid.RowDefinitions.Count;
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto, MinHeight = 44 });
        var rule = new Border { BorderThickness = new Thickness(0, 1, 0, 0) };
        rule.SetResourceReference(Border.BorderBrushProperty, "Ovl.line");
        Grid.SetRow(rule, rowIndex);
        Grid.SetColumnSpan(rule, Columns.Length + 1);
        grid.Children.Add(rule);

        var title = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6) };
        title.Children.Add(Text(name, "Ovl.Text.Label"));
        var keyText = Text(key, "Ovl.Text.Caption");
        keyText.SetResourceReference(TextBlock.FontFamilyProperty, "Ovl.Font.MonoDisplay");
        keyText.TextWrapping = TextWrapping.Wrap;
        title.Children.Add(keyText);
        Grid.SetRow(title, rowIndex);
        grid.Children.Add(title);

        for (var column = 0; column < Columns.Length; column++)
        {
            var state = Columns[column];
            if (column == 5 && states.Contains(ThemeGalleryState.Changed)) state = ThemeGalleryState.Changed;
            FrameworkElement content;
            if (notInTheme?.Contains(state) == true) content = Marker(T("NotInTheme", "테마에 없음", "Not in theme"), "Ovl.warn");
            else if (states.Contains(state) && factory(state) is { } made) content = Cell(control, state, made.Shown, made.Target);
            else content = Marker(T("NotApplicable", "해당 없음", "N/A"), "Ovl.dis-fg");
            content.Margin = new Thickness(6);
            content.VerticalAlignment = VerticalAlignment.Center;
            content.HorizontalAlignment = HorizontalAlignment.Left;
            Grid.SetRow(content, rowIndex);
            Grid.SetColumn(content, column + 1);
            grid.Children.Add(content);
        }
    }

    // 칸 = 컨트롤 + (미리 보기가 없을 때만 보이는) 짧은 안내. 등록한 칸은 Cells에 들어간다.
    private FrameworkElement Cell(string control, ThemeGalleryState state, FrameworkElement shown, FrameworkElement? target = null)
    {
        var cell = Register(control, state, target ?? shown);
        var stack = new StackPanel();
        stack.Children.Add(shown);
        if (state is ThemeGalleryState.Hover or ThemeGalleryState.Pressed or ThemeGalleryState.Focused)
        {
            var note = Marker(T("NoPreview", "고정 미리 보기 없음", "No fixed preview"), "Ovl.warn");
            note.Margin = new Thickness(0, 3, 0, 0);
            note.Visibility = Visibility.Collapsed;
            stack.Children.Add(note);
            _notes.Add((cell, note));
        }
        return stack;
    }

    private ThemeGalleryCell Register(string control, ThemeGalleryState state, FrameworkElement target)
    {
        var cell = new ThemeGalleryCell(control, state, target);
        _cells.Add(cell);
        if (string.IsNullOrEmpty(AutomationProperties.GetAutomationId(target)))
            AutomationProperties.SetAutomationId(target, "ThemeGallery." + control + "." + state);
        return cell;
    }

    // ===== 작은 조립 도우미(배치 값만 정한다. 색 · 글자는 테마 스타일) =====

    private void AddHeading(string title, string why)
    {
        var heading = Text(title, "Ovl.Text.Emphasis");
        heading.Margin = new Thickness(0, Sections.Children.Count == 0 ? 0 : 28, 0, 4);
        Sections.Children.Add(heading);
        var text = Text(why, "Ovl.Text.Label");
        text.SetResourceReference(TextBlock.ForegroundProperty, "Ovl.muted");
        text.TextWrapping = TextWrapping.Wrap;
        text.MaxWidth = 980;
        text.HorizontalAlignment = HorizontalAlignment.Left;
        text.Margin = new Thickness(0, 0, 0, 12);
        Sections.Children.Add(text);
    }

    private static TextBlock Text(string text, string style)
    {
        var block = new TextBlock { Text = text };
        block.SetResourceReference(StyleProperty, style);
        return block;
    }

    private static TextBlock Caption(string text, double top = 0)
    {
        var block = Text(text, "Ovl.Text.Caption");
        block.SetResourceReference(TextBlock.FontWeightProperty, "Ovl.FontWeight.Strong");
        block.Margin = new Thickness(0, top, 0, 10);
        return block;
    }

    private static TextBlock Marker(string text, string brush)
    {
        var block = Text(text, "Ovl.Text.Caption");
        block.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return block;
    }

    private static T Styled<T>(T element, string style) where T : FrameworkElement
    {
        element.SetResourceReference(StyleProperty, style);
        return element;
    }

    private static T Sized<T>(T element, OvlControlSize size) where T : FrameworkElement
    {
        OvlControl.SetSize(element, size);
        element.VerticalAlignment = VerticalAlignment.Center;
        return element;
    }

    private static WrapPanel Row(double gap = 12) => new GapPanel(gap);

    // WrapPanel에는 간격 속성이 없어 자식이 붙을 때 오른쪽 · 아래 여백(gap)을 준다(시안 .row gap).
    private sealed class GapPanel(double gap) : WrapPanel
    {
        protected override void OnVisualChildrenChanged(DependencyObject visualAdded, DependencyObject visualRemoved)
        {
            base.OnVisualChildrenChanged(visualAdded, visualRemoved);
            if (visualAdded is FrameworkElement element)
                element.Margin = new Thickness(element.Margin.Left, element.Margin.Top, gap, Math.Max(element.Margin.Bottom, gap));
        }
    }

    private static StackPanel StackOf(params UIElement[] children)
    {
        var stack = new StackPanel();
        foreach (var child in children) stack.Children.Add(child);
        return stack;
    }

    // 상태 격자 바탕: 흰 칸(Ovl.panel) · 반경 8(시안 .grid).
    private static Border Surface(UIElement content)
    {
        var surface = new Border { CornerRadius = new CornerRadius(8), Child = content };
        surface.SetResourceReference(Border.BackgroundProperty, "Ovl.panel");
        return surface;
    }

    private static Border Box(string? title, UIElement content, double top = 0)
    {
        var stack = new StackPanel();
        if (title is not null) stack.Children.Add(Caption(title));
        stack.Children.Add(content);
        var box = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 14, 16, 14), Margin = new Thickness(0, top, 0, 0), Child = stack, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        box.SetResourceReference(Border.BackgroundProperty, "Ovl.panel");
        return box;
    }

    private static void AddTab(OvlTabStrip strip, string? leading, string text, string? count)
    {
        var item = new OvlTabStripItem { Content = text };
        if (leading is not null) OvlItem.SetLeading(item, leading);
        if (count is not null) OvlItem.SetCount(item, count);
        strip.Items.Add(item);
    }

    private static OvlSegmented Segments(int selected, params string[] items)
    {
        var strip = new OvlSegmented();
        foreach (var text in items) strip.Items.Add(new OvlSegmentedItem { Content = text });
        strip.SelectedIndex = selected;
        return strip;
    }

    private OvlPropertyRow Property(string? control, ThemeGalleryState state, string name, FrameworkElement editor)
    {
        var row = new OvlPropertyRow { Header = name, Content = editor };
        if (control is not null) Register(control, state, row);
        return row;
    }

    private static OvlNumericBox Number(double value, string? unit, int decimals) => new() { Value = value, Unit = unit, Decimals = decimals, Minimum = 0, Maximum = 10000 };

    private OvlBadge Badge(string text, OvlBadgeTone tone)
    {
        var badge = new OvlBadge { Content = text, Tone = tone };
        Register("OvlBadge", ThemeGalleryState.Normal, badge);
        return badge;
    }

    private static Border Card(string title, string subtitle, string style)
    {
        var stack = new StackPanel();
        var head = Text(title, "Ovl.Text.Section");
        head.Margin = new Thickness(0, 0, 0, 2);
        stack.Children.Add(head);
        stack.Children.Add(Text(subtitle, "Ovl.Text.Caption"));
        var card = new Border { Width = 230, Child = stack };
        card.SetResourceReference(StyleProperty, style);
        return card;
    }

    // ToolTip · ContextMenu: 펼친 모양을 그림으로 보인다(PopupImage). 스타일은 앱 자원의 암시적 스타일을 직접 붙인다(트리 밖 요소라 자동 조회가 되지 않음).
    private FrameworkElement TipSample(string text) => PopupImage(register =>
    {
        var tip = new ToolTip { Content = text, Style = (Style)FindResource(typeof(ToolTip)) };
        if (register) Register("ToolTip", ThemeGalleryState.Normal, tip);
        return tip;
    });

    private FrameworkElement MenuSample(string insert, string duplicateText, string test, string noSteps, string delete) => PopupImage(register =>
    {
        var itemStyle = (Style)FindResource(typeof(MenuItem));
        MenuItem Item(string header, string? gesture = null) => new() { Header = header, InputGestureText = gesture ?? string.Empty, Style = itemStyle };
        var menu = new ContextMenu { Style = (Style)FindResource(typeof(ContextMenu)), MinWidth = 190 };
        menu.Items.Add(Item(insert, "Insert"));
        var duplicate = Item(duplicateText, "Ctrl+D");
        OvlPreview.SetState(duplicate, OvlPreviewState.Hover);
        menu.Items.Add(duplicate);
        menu.Items.Add(Item(test));
        var none = Item(noSteps);
        none.IsEnabled = false;
        menu.Items.Add(none);
        menu.Items.Add(new Separator { Style = (Style)FindResource(typeof(Separator)) });
        menu.Items.Add(Item(delete, "Del"));
        if (register)
        {
            Register("ContextMenu", ThemeGalleryState.Normal, menu);
            Register("MenuItem", ThemeGalleryState.Hover, duplicate);
            Register("MenuItem", ThemeGalleryState.Disabled, none);
        }
        return menu;
    });

    private static StackPanel GroupHeader(string name, string count)
    {
        var header = new StackPanel { Orientation = Orientation.Horizontal };
        header.Children.Add(Text(name, "Ovl.Text.Section"));
        var small = Text(count, "Ovl.Text.Caption");
        small.Margin = new Thickness(6, 0, 0, 0);
        small.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(small);
        return header;
    }

    private TreeViewItem TreeRow(ThemeGalleryState state, string icon, string title, string subtitle)
    {
        var row = new OvlItemRow { Icon = icon, Title = title, Subtitle = subtitle };
        // 줄 안쪽 여백은 OvlItemRow가 정한다(목록 줄과 같이 담는 칸 여백 0, 시안 .tr padding 4 8).
        var item = new TreeViewItem { Header = row, Padding = new Thickness(0) };
        switch (state)
        {
            case ThemeGalleryState.Hover: OvlPreview.SetState(item, OvlPreviewState.Hover); break;
            case ThemeGalleryState.Focused: OvlPreview.SetState(row, OvlPreviewState.Focused); break;
            case ThemeGalleryState.Disabled: item.IsEnabled = false; break;
            case ThemeGalleryState.Selected: item.IsSelected = true; break;
        }
        Register("TreeViewItem", state, state is ThemeGalleryState.Focused ? row : item);
        return item;
    }

    private static FrameworkElement TypeLine(string sample, string style, string key)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        line.Children.Add(Text(sample, style));
        var small = Text(key, "Ovl.Text.Caption");
        small.SetResourceReference(TextBlock.FontFamilyProperty, "Ovl.Font.MonoDisplay");
        small.Margin = new Thickness(10, 0, 0, 0);
        small.VerticalAlignment = VerticalAlignment.Bottom;
        line.Children.Add(small);
        return line;
    }

    private static string Implicit(string type) => type + " (" + T("Implicit", "암시적", "implicit") + ")";

    private static string StateName(ThemeGalleryState state) => state switch
    {
        ThemeGalleryState.Normal => T("State.Normal", "평소", "Normal"),
        ThemeGalleryState.Hover => T("State.Hover", "마우스 올림", "Hover"),
        ThemeGalleryState.Pressed => T("State.Pressed", "누름", "Pressed"),
        ThemeGalleryState.Focused => T("State.KeyFocus", "키보드 포커스", "Keyboard focus"),
        ThemeGalleryState.Disabled => T("State.Disabled", "꺼짐", "Disabled"),
        ThemeGalleryState.Selected => T("State.Chosen", "고름", "Selected"),
        ThemeGalleryState.Changed => T("State.Changed", "바꾼 값", "Changed"),
        ThemeGalleryState.Error => T("State.Error", "오류", "Error"),
        _ => T("State.ReadOnly", "읽기 전용", "Read-only"),
    };

    private static string T(string key, string korean, string english) => OpenVisionLanguageService.T("ThemeGallery." + key, korean, english);

    private sealed record StepRow(string Order, string Step, string Target, string Time);
}
