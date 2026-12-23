using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Project;

public partial class EquipmentOutlineView : UserControl
{
    private MachineLayoutViewModel? _layout;
    private readonly EquipmentOutlineViewModel _outline;

    private static void FocusArrayHeader(Expander panel)
    {
        if (panel.IsVisible && !panel.IsExpanded && panel.Template?.FindName("HeaderSite", panel) is Control header)
            header.Focus();
    }

    private void OnArrayCollapsed(object sender, RoutedEventArgs e)
    {
        if (sender is Expander { IsKeyboardFocusWithin: true } panel)
            Dispatcher.InvokeAsync(() => FocusArrayHeader(panel), System.Windows.Threading.DispatcherPriority.Input);
    }

    public EquipmentOutlineView()
    {
        _outline = new EquipmentOutlineViewModel(ShowInsertPosition);
        InitializeComponent();
        // 화면이 내려간 뒤에도 뷰모델이 이 뷰를 붙잡지 않도록 Loaded에서 걸고 Unloaded에서 푼다. 이전 구독을 먼저 풀어 이중 구독이 없다.
        DataContextChanged += (_, _) => { if (IsLoaded) AttachLayout(); };
        Loaded += (_, _) => AttachLayout();
        Unloaded += (_, _) => DetachLayout();
    }

    private void AttachLayout()
    {
        DetachLayout();
        var main = DataContext as MainViewModel;
        _layout = main?.Layout;
        _outline.Connect(main);
        if (_layout is not null) _layout.PropertyChanged += OnLayoutPropertyChanged;
    }

    private void DetachLayout()
    {
        if (_layout is not null) _layout.PropertyChanged -= OnLayoutPropertyChanged;
        _outline.Connect(null);
        _layout = null;
    }

    // 장면 등 어디서 골랐든 고른 장치 줄(펼친 인라인 폼 포함)이 목록에 보이도록 올린다(spec5:654). 폼이 펼쳐진 높이로 맞추려고 레이아웃이 끝난 뒤에 올린다.
    private void OnLayoutPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MachineLayoutViewModel.SelectedItems) or nameof(MachineLayoutViewModel.EquipmentOutlineDevices))
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(UpdateSelectedStub));
        if (e.PropertyName != nameof(MachineLayoutViewModel.SelectedItems)) return;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() =>
        {
            if (_layout?.SelectedItem is not { } selected) return;
            var part = OutlineDeviceList.Items.OfType<EquipmentOutlinePartItem>().FirstOrDefault(item => ReferenceEquals(item.Item, selected));
            if (part is not null && OutlineDeviceList.ItemContainerGenerator.ContainerFromItem(part) is FrameworkElement row) row.BringIntoView();
        }));
    }

    // 장치 행 우클릭: 메뉴가 열리기 전에 선택을 맞춘다(선택 밖이면 그 장치만, 선택 안이면 유지).
    private void OnDeviceRowRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: EquipmentOutlinePartItem part, Tag: MainViewModel main })
            main.SelectDeviceForContextMenuCommand.Execute(part.Item);
    }

    // 메뉴를 열 때 선택 개수에 따라 달라지는 머리글(이름 바꾸기 · 유닛 전체 선택)을 채운다.
    private void OnDeviceMenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu { DataContext: EquipmentOutlinePartItem part, Tag: MainViewModel main } menu) return;
        var state = new EquipmentDeviceMenu(main, part.Item);
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            if (item.Name == "DeviceRenameItem") item.Header = state.RenameText;
            else if (item.Name == "DeviceSelectUnitItem") item.Header = state.SelectUnitText;
            else if (item.Name == "DeviceGroupItem") item.IsEnabled = state.CanGroup;
            else if (item.Name == "DeviceUngroupItem") item.IsEnabled = state.CanUngroup;
            else if (item.Name == "DeviceGroupRenameItem") item.IsEnabled = state.CanRenameGroup;
            else if (item.Name == "DeviceInsertStepItem")
            {
                item.IsEnabled = state.CanInsertStep;
                item.ToolTip = state.InsertStepHint;
                ToolTipService.SetShowOnDisabled(item, state.InsertStepHint is not null);
            }
        }
    }

    public ICommand InsertStepCommand => _outline.InsertStepCommand;

    private void ShowInsertPosition(StepInsertPositionViewModel position)
    {
        if (Window.GetWindow(this) is { } owner)
            OpenVisionLab.Machine.Extensibility.MachineModules.Current.Get<ISequenceEditingShellModule>()?.OpenStepInsertPosition(owner, position);
    }

    // 장면은 ShellWindow의 창 이름 범위에 선언돼 있어 F 키(ShellKeyboardCommandBehavior)와 같이 FindName으로 찾는다.
    private View.Scene.SceneDocumentView? FindSceneDocument() => Window.GetWindow(this)?.FindName("SceneDocumentView") as View.Scene.SceneDocumentView;

    private void OnInsertStepMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Parent: ContextMenu { DataContext: EquipmentOutlinePartItem part, Tag: MainViewModel main } })
            FindSceneDocument()?.OpenStepInsert(main, part.Item);
    }

    // 우클릭한 장치가 이미 선택돼 있으므로 F 키와 같은 경로(선택 장치에 맞춤)를 부른다.
    private void OnFitViewMenuClick(object sender, RoutedEventArgs e) => FindSceneDocument()?.FitSelectionOrAll();

    private void OnGroupRenameMenuClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Parent: ContextMenu { Tag: MainViewModel main } menu }) View.Dialogs.TextInputDialog.RenameActiveLayoutGroup(main, menu.PlacementTarget);
    }

    // ---- 시안 v26 L01 · L04: 고른 행 ↔ 속성 열 연결 ----

    /// <summary>
    /// 셸의 연결 층(ShellWindow.EquipmentLink)이 속성 열과 붙여 그릴 요소. 고른 장치가 한 대이고 그 행이 목록에 보이면 그 행,
    /// 스크롤로 가려졌으면 위 · 아래 가장자리의 축약 줄, 그 밖에는 null이다.
    /// </summary>
    internal FrameworkElement? LinkedRowElement
    {
        get
        {
            if (OutlineSelectedStubTop.Visibility == Visibility.Visible) return OutlineSelectedStubTop;
            if (OutlineSelectedStubBottom.Visibility == Visibility.Visible) return OutlineSelectedStubBottom;
            return FindSelectedRow() is { } row && IsRowInViewport(row) ? row : null;
        }
    }

    private void OnOutlineListScrollChanged(object sender, ScrollChangedEventArgs e) => UpdateSelectedStub();

    private void OnSelectedStubClick(object sender, RoutedEventArgs e) => FindSelectedRow()?.BringIntoView();

    /// <summary>고른 행이 목록 보이는 범위 위 · 아래로 완전히 벗어났으면 그쪽 가장자리에 축약 줄(아이콘 · 이름 · 태그)을 보인다.</summary>
    internal void UpdateSelectedStub()
    {
        var row = _layout?.SelectionCount == 1 ? FindSelectedRow() : null;
        bool above = false, below = false;
        if (row is not null && OutlineListScrollViewer.ViewportHeight > 0)
        {
            var bounds = row.TransformToAncestor(OutlineListScrollViewer).TransformBounds(new Rect(row.RenderSize));
            above = bounds.Bottom <= 1;
            below = bounds.Top >= OutlineListScrollViewer.ViewportHeight - 1;
        }
        if ((above || below) && row?.DataContext is EquipmentOutlinePartItem part)
        {
            var stub = above ? OutlineSelectedStubTop : OutlineSelectedStubBottom;
            if (!ReferenceEquals(stub.Tag, part)) { stub.Tag = part; stub.Content = BuildStubContent(part); }
            stub.ToolTip = part.DisplayName;
        }
        SetVisible(OutlineSelectedStubTop, above);
        SetVisible(OutlineSelectedStubBottom, below);
    }

    private static void SetVisible(UIElement element, bool visible)
    {
        var value = visible ? Visibility.Visible : Visibility.Collapsed;
        if (element.Visibility != value) element.Visibility = value;
    }

    private static object BuildStubContent(EquipmentOutlinePartItem part)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        var icon = new OpenVisionLab.MachineStudio.Theme.OvlIcon { Kind = part.Icon, Size = 14, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(OpenVisionLab.MachineStudio.Theme.OvlIcon.ForegroundProperty, "Ovl.n6");
        panel.Children.Add(icon);
        panel.Children.Add(new TextBlock { Text = part.DisplayName, FontSize = 13, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        // 태그가 없는 종류(조명 · 프레임 · 제품)는 빈 칸의 여백도 남기지 않는다.
        var tag = new TextBlock { Text = part.DisplayTag, FontSize = 11, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            Visibility = part.DisplayTag.Length > 0 ? Visibility.Visible : Visibility.Collapsed };
        tag.SetResourceReference(TextBlock.ForegroundProperty, "Ovl.muted");
        panel.Children.Add(tag);
        return panel;
    }

    private bool IsRowInViewport(FrameworkElement row)
    {
        if (!row.IsVisible || OutlineListScrollViewer.ViewportHeight <= 0) return false;
        var bounds = row.TransformToAncestor(OutlineListScrollViewer).TransformBounds(new Rect(row.RenderSize));
        return bounds.Bottom > 1 && bounds.Top < OutlineListScrollViewer.ViewportHeight - 1;
    }

    /// <summary>목록 안에서 고른 장치 한 대의 행 단추(OutlineDeviceRowStyle). 축약 줄은 빼고 찾는다.</summary>
    private FrameworkElement? FindSelectedRow()
    {
        if (_layout is not { SelectionCount: 1, SelectedItem: { } selected }) return null;
        return FindRow(OutlineListScrollViewer, selected);
    }

    private static FrameworkElement? FindRow(DependencyObject root, object selected)
    {
        int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < count; index++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, index);
            if (child is Button { DataContext: EquipmentOutlinePartItem part } button && ReferenceEquals(part.Item, selected) && button.Command is not null) return button;
            if (FindRow(child, selected) is { } found) return found;
        }
        return null;
    }
}
