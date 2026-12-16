using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using OpenVisionLab;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Shell;

/// <summary>주 메뉴에서 표시 중인 항목을 읽고 검색 칸의 포커스와 키보드 이동을 처리한다.</summary>
public partial class CommandPaletteView : UserControl
{
    private ShellNavigationViewModel? _navigation;

    public CommandPaletteView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => AttachNavigation();
    }

    public MainMenuView? MenuSource { get; set; }
    public CommandPaletteViewModel Palette { get; } = new();
    public ObservableCollection<CommandPaletteEntry> Entries => Palette.Entries;
    public string SearchText { get => Palette.SearchText; set => Palette.SearchText = value; }

    private void AttachNavigation()
    {
        const string property = nameof(ShellNavigationViewModel.IsCommandPaletteOpen);
        if (_navigation is not null) PropertyChangedEventManager.RemoveHandler(_navigation, OnNavigationChanged, property);
        _navigation = (DataContext as MainViewModel)?.Navigation;
        if (_navigation is not null) PropertyChangedEventManager.AddHandler(_navigation, OnNavigationChanged, property);
    }

    private void OnNavigationChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ShellNavigationViewModel.IsCommandPaletteOpen) || _navigation is not { IsCommandPaletteOpen: true }) return;
        if (DataContext is not MainViewModel main) return;
        var menu = MenuSource ?? FindMenu(Window.GetWindow(this));
        if (menu is null) return;
        var entries = new List<CommandPaletteEntry>();
        var sectionStyle = menu.Resources["R24MenuSectionStyle"];
        var themes = new List<CommandPaletteEntry>();
        MenuItem? section = null;
        // 시안 목록은 메뉴의 잎 항목 전부(Command 없는 "준비 중" 항목과 체크 항목 포함)이며 구역 머리글 줄만 뺀다.
        foreach (var item in Descendants(menu).OfType<MenuItem>())
        {
            if (ReferenceEquals(item, menu.DockingPanelsMenuItem))
            {
                entries.AddRange(CommandPaletteViewModel.DockEntries(main.Navigation, TopHeader(item)));
                continue;
            }
            if (item.DataContext is WorkspaceDockPaneMenuItem) continue;
            if (IsHiddenInMenu(item)) continue; // 모듈이 없어 메뉴에서 숨긴 기능(숨긴 상위 메뉴의 하위 항목 포함)은 팔레트에도 두지 않는다.
            if (item.Items.Count > 0 || item.Header is not string label) continue;
            if (ReferenceEquals(item.Style, sectionStyle)) { section = item; continue; }
            if (section is not null && ReferenceEquals(section, menu.LanguageMenuItem)) continue; // 언어 옵션 2개는 아래에서 "언어 / Language" 한 항목으로 둔다.
            var command = item.Command ?? ClickCommand(item);
            if (section is not null && ReferenceEquals(section, menu.ThemeMenuItem))
                themes.Add(new(label, string.Empty, item.IsEnabled, command, item.CommandParameter, section.Header as string ?? string.Empty));
            else
                entries.Add(new(label, item.InputGestureText ?? string.Empty, item.IsEnabled, command, item.CommandParameter, TopHeader(item))
                {
                    MenuPath = MenuPath(item)
                });
        }
        Palette.Open(main, entries, themes);
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => SearchBox.Focus());
    }

    /// <summary>Command가 없는 메뉴 항목을 팔레트에서 실행하는 명령. 체크 항목은 값을 뒤집고(바인딩이 원본에 전달), 나머지는 항목의 Click을 일으킨다(준비 중 알림 · 연동 마법사 등).</summary>
    private static ICommand ClickCommand(MenuItem item) => new RelayCommand(_ =>
    {
        if (item.IsCheckable) item.IsChecked = !item.IsChecked;
        else item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
    }, useCommandManagerRequery: false);

    /// <summary>항목이 속한 최상위 메뉴의 머리글(그룹 이름). 문자열이 아니면 빈 문자열.</summary>
    private static string MenuPath(MenuItem item)
    {
        var path = new Stack<string>();
        while (LogicalTreeHelper.GetParent(item) is MenuItem parent)
        {
            if (parent.Header is string title) path.Push(title);
            item = parent;
        }
        return string.Join(" › ", path);
    }

    private static string TopHeader(MenuItem item)
    {
        var top = item;
        while (LogicalTreeHelper.GetParent(top) is MenuItem parent) top = parent;
        return top.Header as string ?? string.Empty;
    }

    private static MainMenuView? FindMenu(DependencyObject? parent)
    {
        if (parent is null) return null;
        if (parent is MainMenuView found) return found;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            if (FindMenu(VisualTreeHelper.GetChild(parent, i)) is { } hit) return hit;
        }
        return null;
    }

    // 항목 자신이나 상위 메뉴가 접혀 있으면 메뉴에서 볼 수 없다. 메뉴 항목의 논리 부모는 상위 MenuItem이다.
    private static bool IsHiddenInMenu(MenuItem item)
    {
        for (DependencyObject? node = item; node is MenuItem menuItem; node = LogicalTreeHelper.GetParent(menuItem))
            if (menuItem.Visibility == Visibility.Collapsed) return true;
        return false;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    internal bool ExecuteSelected() => Execute(EntryList.SelectedItem as CommandPaletteEntry ?? Palette.Selected);

    internal bool Execute(CommandPaletteEntry? entry)
    {
        if (!Palette.ExecuteEntryCommand.CanExecute(entry)) return false;
        Palette.ExecuteEntryCommand.Execute(entry);
        return true;
    }

    internal void Close() => _navigation?.CloseCommandPaletteCommand.Execute(null);

    /// <summary>Esc 닫기 · Enter 실행 · 위/아래 선택 이동. 처리했으면 true.</summary>
    internal bool HandleKey(Key key)
    {
        switch (key)
        {
            case Key.Escape: Close(); return true;
            case Key.Enter: ExecuteSelected(); return true;
            case Key.Down or Key.Up:
                var enabled = Entries.Where(e => e.IsEnabled).ToList();
                if (enabled.Count == 0) return true;
                var at = enabled.IndexOf((EntryList.SelectedItem as CommandPaletteEntry)!);
                var next = key == Key.Down ? (at + 1) % enabled.Count : (at <= 0 ? enabled.Count - 1 : at - 1);
                EntryList.SelectedItem = enabled[next];
                EntryList.ScrollIntoView(enabled[next]);
                return true;
            default: return false;
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ShortcutSettings.IsKeyboardFocusWithin &&
            (e.Key != Key.Escape || ShortcutTarget.IsDropDownOpen || ShortcutGesture.IsDropDownOpen)) return;
        if (e.Key == Key.Enter && e.OriginalSource is Button) return;
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (Palette.ToggleFavoriteCommand.CanExecute(Palette.Selected))
                Palette.ToggleFavoriteCommand.Execute(Palette.Selected);
            e.Handled = true;
            return;
        }
        e.Handled = HandleKey(e.Key);
    }

    private void OnBackdropMouseDown(object sender, MouseButtonEventArgs e) => Close();

    private void OnPanelMouseDown(object sender, MouseButtonEventArgs e) => e.Handled = true;

    private void OnListMouseUp(object sender, MouseButtonEventArgs e)
    {
        for (var d = e.OriginalSource as DependencyObject; d is not null; d = VisualTreeHelper.GetParent(d))
        {
            if (d is Button) return;
            if (d is ListBoxItem { DataContext: CommandPaletteEntry entry })
            {
                e.Handled = Execute(entry);
                return;
            }
        }
    }
}
