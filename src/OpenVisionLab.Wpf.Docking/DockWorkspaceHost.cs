using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml;
using System.Xml.Linq;
using AvalonDock;
using AvalonDock.Layout;
using AvalonDock.Layout.Serialization;
using AvalonDock.Themes;

namespace OpenVisionLab.Wpf.Docking;

/// <summary>Composes caller-owned views into one native AvalonDock layout per workspace.</summary>
/// <remarks>
/// 칸 뷰(<see cref="UIElement"/>인 <see cref="DockPane.Content"/>)는 처음 받을 때 이 호스트의 논리 자식이 되어 <see cref="Dispose"/>까지 남는다.
/// AvalonDock 배치에는 뷰 대신 <see cref="DockPaneSlot"/>이 들어가고, 뷰는 배치를 대입한 뒤 그 자리에 시각적으로만 붙는다.
/// 그래서 작업 영역을 바꿀 때 무거운 뷰의 논리 부모가 바뀌지 않는다(2026-12-05 탭 전환 측정: 전환 한 번 460~555 ms의 85~90%가 이 비용).
/// 뷰는 예전처럼 DockingManager에서 상속 값 · 자원을 받아야 하므로, 호스트가 DockingManager의 자원 사전과 글자색을 같이 갖는다.
/// </remarks>
public sealed class DockWorkspaceHost : UserControl, IDisposable
{
    private readonly Dictionary<string, string> _layouts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, LayoutContent> _items = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _visibility = new(StringComparer.Ordinal);
    private readonly Dictionary<string, IInputElement> _focusedElements = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DockSide> _lastSides = new(StringComparer.Ordinal);
    private readonly Dictionary<UIElement, DockPaneSlot> _slots = new();
    private readonly List<UIElement> _ownedViews = [];
    private DockPane[] _panes = [];
    private bool _changingLayout;
    private bool _disposed;
    private Window? _owner;
    private LayoutRoot? _observedLayout;
    private bool _placementNotificationPending;
    private string? _placementSignature;

    public DockWorkspaceHost()
    {
        Manager = new DockingManager
        {
            Theme = new GenericTheme(),
            AllowMixedOrientation = true,
            IsVirtualizingDocument = false,
            IsVirtualizingAnchorable = false,
            GridSplitterWidth = 5,
            GridSplitterHeight = 5
        };
        // 2026-12-05 C 룩 카드: 칸 사이 간격(분할선 폭)과 바깥 여백 · 바탕은 룩 토큰이다. 토큰이 없으면(앱 테마 없이 쓸 때) 위 5 px 분할선 · 여백 없음 그대로다.
        Manager.SetResourceReference(DockPaneChrome.PaneGapProperty, "Ovl.Look.Pane.Gap");
        SetResourceReference(PaddingProperty, "Ovl.Look.Pane.Inset");
        SetResourceReference(BackgroundProperty, "Ovl.pane-gap");
        Content = Manager;
        // 앱이 이 호스트 바깥에 배율(LayoutTransform)을 걸어도 칸 경계를 놓은 자리가 커서와 같게 한다.
        DockSplitterScale.Attach(Manager);
        Manager.LayoutFloatingWindowControlCreated += (_, e) =>
        {
            e.LayoutFloatingWindowControl.Resources.MergedDictionaries.Add(Manager.Resources);
            e.LayoutFloatingWindowControl.ShowInTaskbar = false;
            e.LayoutFloatingWindowControl.Style = (Style)Manager.Resources[e.LayoutFloatingWindowControl is AvalonDock.Controls.LayoutAnchorableFloatingWindowControl ? "DockFloatingTools" : "DockFloatingDocuments"];
        };
        Manager.LayoutChanged += OnLayoutChanged;
        OnLayoutChanged(Manager, EventArgs.Empty);
        Loaded += OnLoaded;
        Manager.ContentFloating += (_, e) => RememberFocus(e.Content);
        Manager.ContentDocking += (_, e) => RememberFocus(e.Content);
        Manager.ContentFloated += (_, e) =>
        {
            foreach (var window in Manager.FloatingWindows) window.ShowInTaskbar = false;
            if (_focusedElements.TryGetValue(e.Content.ContentId, out var focus)) RestoreFocus(focus);
        };
        Manager.ContentDocked += (_, e) =>
        {
            e.Content.IsSelected = true;
            e.Content.IsActive = true;
            if (_focusedElements.TryGetValue(e.Content.ContentId, out var focus)) RestoreFocus(focus);
        };
        SetTheme(false);
        SetChromeLabels("Hide", "Auto-hide", "Close");
        // 칸 뷰의 논리 부모는 이 호스트다. 뷰가 예전처럼 도킹 테마 자원(Dock.* · SystemColors 덮어쓰기)을 찾도록 같은 사전을 둔다.
        Resources.MergedDictionaries.Add(Manager.Resources);
    }

    public event EventHandler<DockPaneVisibilityChangedEventArgs>? PaneVisibilityChanged;
    public event EventHandler? LayoutPlacementChanged;
    public DockingManager Manager { get; }
    public string? WorkspaceId { get; private set; }
    public string? LayoutRestoreError { get; private set; }

    /// <summary>칸이 보이는 뷰. 호스트가 넣은 자리(<see cref="DockPaneSlot"/>)이면 그 안의 뷰를, 아니면 내용 그대로를 돌려준다.</summary>
    public static object? PaneView(LayoutContent item) => item.Content is DockPaneSlot slot ? slot.View : item.Content;

    /// <summary>
    /// 지금 작업 영역에서 칸 <paramref name="id"/>에 넣는 AvalonDock 내용: 호스트가 만든 자리이고, 자리를 쓰지 않는 칸(뷰가 아닌 내용)이면 받은 내용 그대로다.
    /// 칸 내용을 잠시 다른 곳으로 옮겼다 되돌리는 쪽은 뷰가 아니라 이 값을 되돌려 넣는다. 칸이 없으면 null.
    /// </summary>
    public object? GetPaneContent(string id)
    {
        VerifyAccess();
        return _panes.FirstOrDefault(p => p.Id == id) is { } pane ? ContentFor(pane) : null;
    }

    public void SetWorkspace(string workspaceId, IEnumerable<DockPane> panes) => SetWorkspace(workspaceId, panes, null);

    /// <summary>
    /// 작업 영역을 바꾸고 배치를 한 번만 대입한다. <paramref name="layout"/>(셸이 저장한 사용자 배치)을 먼저 복원하고, 없거나 복원하지 못하면
    /// 이 호스트가 그 작업 영역에서 마지막으로 본 배치를, 그것도 없거나 실패하면 기본 배치를 만든다.
    /// </summary>
    /// <returns><paramref name="layout"/>을 복원했으면 true. 복원하지 못한 이유는 <see cref="LayoutRestoreError"/>에 남는다.</returns>
    public bool SetWorkspace(string workspaceId, IEnumerable<DockPane> panes, string? layout)
    {
        VerifyAccess();
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceId);
        var incoming = ValidatePanes(panes);

        DrainFloatingCreation();
        if (WorkspaceId is not null) _layouts[WorkspaceId] = SaveLayout();
        var hasLayout = !string.IsNullOrWhiteSpace(layout);
        // 저장한 배치를 복원할 때만 포커스를 되돌린다(예전 RestoreLayout과 같은 조건).
        var focus = hasLayout ? Keyboard.FocusedElement : null;
        var restored = false;
        _changingLayout = true;
        try
        {
            ReleaseContent();
            _focusedElements.Clear();
            _lastSides.Clear();
            WorkspaceId = workspaceId;
            UsePanes(incoming);
            string? error = null;
            if (hasLayout)
            {
                restored = RestoreCore(layout!);
                error = LayoutRestoreError;
            }
            if (!restored && !(_layouts.TryGetValue(workspaceId, out var remembered) && RestoreCore(remembered))) BuildDefaultLayout();
            if (error is not null) LayoutRestoreError = error;
            AttachViews();
        }
        finally { _changingLayout = false; }
        if (focus is not null) RestoreFocus(focus);
        PublishVisibility();
        return restored;
    }

    public bool IsPaneVisible(string id)
    {
        VerifyAccess();
        return _items.TryGetValue(id, out var item) && (item is LayoutAnchorable tool ? tool.IsVisible : item.Parent is not null);
    }

    public DockSide? GetPaneSide(string id)
    {
        VerifyAccess();
        if (!_items.TryGetValue(id, out var item) || item is not LayoutAnchorable tool || tool.IsFloating || tool.FindParent<LayoutDocumentPane>() is not null) return null;
        if (tool.IsAutoHidden)
        {
            var side = tool.FindParent<LayoutAnchorSide>();
            if (ReferenceEquals(side, Manager.Layout.LeftSide)) return DockSide.Left;
            if (ReferenceEquals(side, Manager.Layout.RightSide)) return DockSide.Right;
            if (ReferenceEquals(side, Manager.Layout.TopSide)) return DockSide.Top;
            if (ReferenceEquals(side, Manager.Layout.BottomSide)) return DockSide.Bottom;
        }
        var document = Manager.Layout.Descendents().OfType<LayoutDocumentPane>().FirstOrDefault(p => p.FindParent<LayoutFloatingWindow>() is null);
        for (ILayoutElement branch = tool; branch.Parent is { } parent; branch = parent)
        {
            if (parent is not LayoutPanel panel || document is null) continue;
            ILayoutElement documentBranch = document;
            while (documentBranch.Parent is not null && !ReferenceEquals(documentBranch.Parent, panel)) documentBranch = documentBranch.Parent;
            if (!ReferenceEquals(documentBranch.Parent, panel) || ReferenceEquals(documentBranch, branch)) continue;
            var beforeDocument = panel.Children.ToList().IndexOf((ILayoutPanelElement)branch) < panel.Children.ToList().IndexOf((ILayoutPanelElement)documentBranch);
            return panel.Orientation == Orientation.Horizontal ? (beforeDocument ? DockSide.Left : DockSide.Right) : (beforeDocument ? DockSide.Top : DockSide.Bottom);
        }
        return _lastSides.TryGetValue(id, out var remembered) ? remembered : _panes.FirstOrDefault(p => p.Id == id)?.Side;
    }

    public void SetPaneVisible(string id, bool visible)
    {
        VerifyAccess();
        if (!_items.TryGetValue(id, out var item)) return;
        DrainFloatingCreation();
        if (item is LayoutAnchorable tool)
        {
            if (visible && tool.IsHidden) tool.Show();
            else if (!visible && !tool.IsHidden) tool.Hide();
        }
        else if (visible && item.Parent is null) DocumentPane().Children.Add((LayoutDocument)item);
        else if (!visible) item.Parent?.RemoveChild(item);
        if (visible)
        {
            item.IsSelected = true;
            item.IsActive = true;
        }
        PublishVisibility();
    }

    /// <summary>
    /// Resizes a docked tool after its pane already exists. <see cref="DockPane.Size"/> is read only when the
    /// default layout is built, so a size the user changes later must be pushed here. Floating, auto-hidden,
    /// hidden and tabbed-document tools keep their own size and are left alone.
    /// </summary>
    public void SetPaneSize(string id, double size)
    {
        VerifyAccess();
        if (!double.IsFinite(size) || size <= 0) throw new ArgumentOutOfRangeException(nameof(size));
        if (!_items.TryGetValue(id, out var item) || item is not LayoutAnchorable { IsFloating: false, IsAutoHidden: false, IsHidden: false } tool
            || tool.Parent is not LayoutAnchorablePane pane || GetPaneSide(id) is not { } side) return;
        var length = new GridLength(size);
        if (side is DockSide.Top or DockSide.Bottom) pane.DockHeight = length;
        else
        {
            pane.DockWidth = length;
            // Side tools sit in a vertical column group whose width decides the column.
            if (pane.Parent is LayoutAnchorablePaneGroup column) column.DockWidth = length;
        }
    }

    public void ActivatePane(string id)
    {
        SetPaneVisible(id, true);
        if (_items.TryGetValue(id, out var item)) item.IsActive = true;
    }

    /// <summary>The tool is folded into an edge tab (AvalonDock auto-hide).</summary>
    public bool IsPaneAutoHidden(string id)
    {
        VerifyAccess();
        return _items.TryGetValue(id, out var item) && item is LayoutAnchorable { IsAutoHidden: true };
    }

    /// <summary>
    /// Folds a docked tool into an edge tab or puts it back where it was. The whole tab group of the tool moves
    /// together (AvalonDock auto-hide). Hidden and floating tools are left alone so a narrow window never shows a
    /// pane the user closed.
    /// </summary>
    public void SetPaneAutoHidden(string id, bool autoHidden)
    {
        VerifyAccess();
        if (!_items.TryGetValue(id, out var item) || item is not LayoutAnchorable tool || tool.IsFloating) return;
        if (autoHidden ? tool.IsAutoHidden || tool.IsHidden : !tool.IsAutoHidden) return;
        DrainFloatingCreation();
        if (autoHidden && tool.Parent is LayoutAnchorablePane pane)
        {
            // The flyout opens at AutoHideWidth (AvalonDock default is narrow), so every tab in the group keeps its docked width.
            foreach (var sibling in pane.Children)
            {
                var spec = _panes.FirstOrDefault(p => ReferenceEquals(_items.GetValueOrDefault(p.Id), sibling));
                var width = pane.DockWidth.IsAbsolute ? pane.DockWidth.Value : spec?.Size ?? sibling.AutoHideWidth;
                if (double.IsFinite(width) && width > 0) sibling.AutoHideWidth = width;
            }
        }
        tool.ToggleAutoHide();
        PublishVisibility();
    }

    /// <summary>
    /// Opens a folded tool over the document, the same as pressing its edge tab. AvalonDock keeps the opening method
    /// internal, so the press is sent to the public edge tab control. Returns false when the tool is not folded or
    /// its tab is not on screen yet.
    /// </summary>
    public bool ShowAutoHiddenPane(string id)
    {
        VerifyAccess();
        if (!_items.TryGetValue(id, out var item) || item is not LayoutAnchorable { IsAutoHidden: true } tool) return false;
        Manager.UpdateLayout();
        if (FindAnchorTab(Manager, tool) is not { } tab) return false;
        tab.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left) { RoutedEvent = UIElement.MouseDownEvent, Source = tab });
        return true;
    }

    private static AvalonDock.Controls.LayoutAnchorControl? FindAnchorTab(DependencyObject root, LayoutAnchorable tool)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is AvalonDock.Controls.LayoutAnchorControl tab && ReferenceEquals(tab.Model, tool)) return tab;
            if (FindAnchorTab(child, tool) is { } found) return found;
        }
        return null;
    }

    public void MovePane(string id, DockSide side)
    {
        VerifyAccess();
        if (!_items.TryGetValue(id, out var item) || item is not LayoutAnchorable tool) return;
        DrainFloatingCreation();
        var focus = Keyboard.FocusedElement;
        if (tool.IsHidden) tool.Show();
        if (tool.IsAutoHidden) tool.ToggleAutoHide();
        tool.Parent?.RemoveChild(tool);
        var spec = _panes.First(p => p.Id == id) with { Side = side };
        AddTool(tool, spec);
        Manager.Layout.CollectGarbage();
        tool.IsActive = true;
        RestoreFocus(focus);
        PublishVisibility();
    }

    public string SaveLayout()
    {
        VerifyAccess();
        using var text = new StringWriter(CultureInfo.InvariantCulture);
        new XmlLayoutSerializer(Manager).Serialize(text);
        // Closed documents are absent from AvalonDock XML; remember their visibility separately.
        var xml = XDocument.Parse(text.ToString());
        xml.Root!.Add(new XElement("HostClosedDocuments", _items.Where(p => p.Value is LayoutDocument && p.Value.Parent is null).Select(p => new XElement("Pane", new XAttribute("Id", p.Key)))));
        xml.Root.Add(new XElement("HostPaneSides", _items.Keys.Select(id => (Id: id, Side: GetPaneSide(id) ?? (_lastSides.TryGetValue(id, out var side) ? side : (DockSide?)null))).Where(p => p.Side is not null).Select(p => new XElement("Pane", new XAttribute("Id", p.Id), new XAttribute("Side", p.Side!)))));
        return xml.ToString(SaveOptions.DisableFormatting);
    }

    public bool RestoreLayout(string? layout)
    {
        VerifyAccess();
        if (string.IsNullOrWhiteSpace(layout)) return false;
        DrainFloatingCreation();
        var before = SaveLayout();
        var focus = Keyboard.FocusedElement;
        _changingLayout = true;
        bool restored;
        try
        {
            restored = RestoreCore(layout);
            if (!restored)
            {
                var error = LayoutRestoreError;
                if (!RestoreCore(before)) BuildDefaultLayout();
                LayoutRestoreError = error;
            }
            AttachViews();
        }
        finally { _changingLayout = false; }
        RestoreFocus(focus);
        PublishVisibility();
        return restored;
    }

    public void ResetLayout()
    {
        VerifyAccess();
        DrainFloatingCreation();
        _changingLayout = true;
        try
        {
            if (WorkspaceId is not null) _layouts.Remove(WorkspaceId);
            ReleaseContent();
            BuildDefaultLayout();
            AttachViews();
        }
        finally { _changingLayout = false; }
        PublishVisibility();
    }

    /// <summary>
    /// 지금 작업 영역의 칸 정의를 <paramref name="panes"/>로 바꾸고 기본 배치로 되돌린다. 기억한 배치는 버린다.
    /// <see cref="SetWorkspace(string, IEnumerable{DockPane})"/> 뒤에 <see cref="ResetLayout()"/>를 부르는 것과 결과가 같고 배치 대입은 한 번이다.
    /// </summary>
    public void ResetLayout(IEnumerable<DockPane> panes)
    {
        VerifyAccess();
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (WorkspaceId is null) throw new InvalidOperationException("SetWorkspace must be called before ResetLayout(panes).");
        var incoming = ValidatePanes(panes);
        DrainFloatingCreation();
        _changingLayout = true;
        try
        {
            _layouts.Remove(WorkspaceId);
            ReleaseContent();
            _focusedElements.Clear();
            _lastSides.Clear();
            UsePanes(incoming);
            BuildDefaultLayout();
            AttachViews();
        }
        finally { _changingLayout = false; }
        PublishVisibility();
    }

    /// <summary>칸 경계 가운데 손잡이 줄을 보일지(시안 v24 13차). 단계마다 호스트를 쓰는 쪽이 정한다.</summary>
    public bool ShowsResizeGrips
    {
        get => Manager.Resources["Dock.GripVisibility"] is Visibility.Visible;
        set => Manager.Resources["Dock.GripVisibility"] = value ? Visibility.Visible : Visibility.Collapsed;
    }

    public void SetTheme(bool isDark)
    {
        VerifyAccess();
        DockChromeTheme.Apply(Manager, isDark);
        // 칸 뷰는 이 호스트에서 글자색을 상속한다. 예전처럼 DockingManager의 글자색을 받도록 같은 값을 둔다.
        Foreground = Manager.Foreground;
    }

    public void SetChromeLabels(string hide, string autoHide, string close)
    {
        VerifyAccess();
        Manager.Resources["Dock.HideLabel"] = hide;
        Manager.Resources["Dock.AutoHideLabel"] = autoHide;
        Manager.Resources["Dock.CloseLabel"] = close;
    }

    public void Dispose()
    {
        VerifyAccess();
        if (_disposed) return;
        DrainFloatingCreation();
        _changingLayout = true;
        Loaded -= OnLoaded;
        if (_owner is not null) _owner.Closing -= OnOwnerClosing;
        ReleaseContent();
        Manager.Layout = new LayoutRoot();
        _items.Clear();
        _layouts.Clear();
        _focusedElements.Clear();
        _lastSides.Clear();
        Manager.LayoutChanged -= OnLayoutChanged;
        if (_observedLayout is not null) _observedLayout.Updated -= OnLayoutUpdated;
        _panes = [];
        // 받은 뷰를 돌려준다: 호출한 쪽이 뷰를 다른 곳에 다시 쓸 수 있어야 한다.
        foreach (var view in _ownedViews)
            if (ReferenceEquals(LogicalTreeHelper.GetParent(view), this)) RemoveLogicalChild(view);
        _ownedViews.Clear();
        _slots.Clear();
        Content = null;
        _disposed = true;
    }

    /// <remarks>
    /// 칸 뷰를 DockingManager보다 먼저 돌려준다. WPF는 상속 값이 바뀌면 트리를 한 번 훑으며, 논리 부모와 시각 부모가 다른 요소는
    /// 먼저 만난 길로만 처리한다(시각 트리로 먼저 만나면 처리하지 않고 건너뛴 뒤 논리 부모 쪽에서도 다시 보지 않는다).
    /// DockingManager를 먼저 훑으면 뷰를 자리(시각 부모) 쪽에서 먼저 만나 뷰 아래 요소들이 옛 값으로 남는다(2026-12-05 확인).
    /// </remarks>
    protected override System.Collections.IEnumerator LogicalChildren
    {
        get
        {
            var children = new List<object>();
            foreach (var view in _ownedViews)
                if (ReferenceEquals(LogicalTreeHelper.GetParent(view), this)) children.Add(view);
            var inherited = base.LogicalChildren;
            while (inherited?.MoveNext() == true) children.Add(inherited.Current);
            return children.GetEnumerator();
        }
    }

    private static DockPane[] ValidatePanes(IEnumerable<DockPane> panes)
    {
        var incoming = panes.ToArray();
        if (incoming.Any(p => string.IsNullOrWhiteSpace(p.Id) || p.Content is null) || incoming.Select(p => p.Id).Distinct(StringComparer.Ordinal).Count() != incoming.Length)
            throw new ArgumentException("Pane IDs must be unique and nonempty, with non-null content.", nameof(panes));
        if (incoming.Select(p => p.Content).Distinct(System.Collections.Generic.ReferenceEqualityComparer.Instance).Count() != incoming.Length)
            throw new ArgumentException("Each pane must have a distinct content instance.", nameof(panes));
        return incoming;
    }

    /// <summary>칸 정의를 바꾸고, 처음 보는 뷰는 이 호스트의 논리 자식으로 삼아 자리를 하나 만든다. 배치를 비운 뒤(<see cref="ReleaseContent"/>)에 부른다.</summary>
    private void UsePanes(DockPane[] incoming)
    {
        _panes = incoming;
        foreach (var pane in incoming)
        {
            if (pane.Content is not UIElement view) continue;
            // 자리가 배치 밖의 다른 요소에 논리적으로 붙어 있으면(예: 좁은 창에서 셸이 칸 내용을 문서 안으로 옮겨 둔 채) 그 자리는 두고 새 자리를 만든다.
            // 그 자리를 그대로 배치에 넣으면 AvalonDock이 논리 자식으로 삼을 때 예외가 난다.
            if (_slots.TryGetValue(view, out var slot) && slot.Parent is { } parent && !ReferenceEquals(parent, Manager))
            {
                slot.Detach();
                _slots.Remove(view);
            }
            if (!_slots.ContainsKey(view) && Own(view)) _slots[view] = new DockPaneSlot(view);
        }
    }

    private bool Own(UIElement view)
    {
        var parent = LogicalTreeHelper.GetParent(view);
        if (ReferenceEquals(parent, this)) return true;
        // 다른 요소에 붙어 있는 뷰는 빼앗지 않고 예전처럼 칸 내용으로 바로 넣는다.
        if (parent is not null || VisualTreeHelper.GetParent(view) is not null) return false;
        AddLogicalChild(view);
        _ownedViews.Add(view);
        return true;
    }

    private object ContentFor(DockPane pane) => pane.Content is UIElement view && _slots.TryGetValue(view, out var slot) ? slot : pane.Content;

    /// <summary>배치를 대입한 뒤에 지금 칸의 뷰를 자리에 붙인다. 숨긴 칸도 붙여 두며, 화면에 없는 자리라 비용이 거의 없다.</summary>
    private void AttachViews()
    {
        foreach (var pane in _panes)
            if (pane.Content is UIElement view && _slots.TryGetValue(view, out var slot)) slot.Attach();
    }

    private bool RestoreCore(string layout)
    {
        LayoutRestoreError = null;
        try
        {
            using var reader = XmlReader.Create(new StringReader(layout), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 2_000_000 });
            var xml = XDocument.Load(reader);
            if (xml.Root?.Name != "LayoutRoot") return false;
            var closed = xml.Root.Element("HostClosedDocuments")?.Elements("Pane").Select(e => (string?)e.Attribute("Id")).ToHashSet(StringComparer.Ordinal) ?? [];
            xml.Root.Element("HostClosedDocuments")?.Remove();
            var savedSides = xml.Root.Element("HostPaneSides")?.Elements("Pane").ToArray() ?? [];
            xml.Root.Element("HostPaneSides")?.Remove();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var element in xml.Descendants().Where(e => e.Name.LocalName is "LayoutDocument" or "LayoutAnchorable").ToArray())
            {
                var id = (string?)element.Attribute("ContentId");
                var spec = _panes.FirstOrDefault(p => p.Id == id);
                if (spec is null || !seen.Add(id!) || (spec.Kind == DockPaneKind.Document) != (element.Name.LocalName == "LayoutDocument")) element.Remove();
            }
            foreach (var attribute in xml.Descendants().Attributes().Where(a => a.Name.LocalName.Contains("Width") || a.Name.LocalName.Contains("Height") || a.Name.LocalName is "FloatingLeft" or "FloatingTop"))
            {
                var value = attribute.Value.TrimEnd('*');
                if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number)) return false;
                if ((attribute.Name.LocalName.Contains("Width") || attribute.Name.LocalName.Contains("Height")) && number < 0) return false;
            }
            ClampFloatingBounds(xml);
            ReleaseContent();
            _items.Clear();
            var serializer = new XmlLayoutSerializer(Manager);
            serializer.LayoutSerializationCallback += (_, e) =>
            {
                var pane = _panes.FirstOrDefault(p => p.Id == e.Model.ContentId);
                if (pane is null) { e.Cancel = true; return; }
                e.Content = ContentFor(pane);
                e.Model.Title = pane.Title;
                e.Model.CanClose = pane.Kind == DockPaneKind.Document && pane.CanClose;
            };
            using var sanitized = XmlReader.Create(new StringReader(xml.ToString(SaveOptions.DisableFormatting)), new XmlReaderSettings { IgnoreWhitespace = true, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            serializer.Deserialize(sanitized);
            _lastSides.Clear();
            foreach (var savedSide in savedSides)
                if ((string?)savedSide.Attribute("Id") is { } id && Enum.TryParse<DockSide>((string?)savedSide.Attribute("Side"), out var side) && Enum.IsDefined(side)) _lastSides[id] = side;
            foreach (var item in Manager.Layout.Descendents().OfType<LayoutContent>().ToArray())
            {
                _items[item.ContentId] = item;
                AttachEvents(item);
            }
            foreach (var pane in _panes.Where(p => !_items.ContainsKey(p.Id))) AddPane(pane);
            foreach (var id in closed)
                if (id is not null && _items.TryGetValue(id, out var item) && item is LayoutDocument) item.Parent?.RemoveChild(item);
            Manager.Layout.CollectGarbage();
            return true;
        }
        catch (Exception ex) when (ex is XmlException or InvalidOperationException or ArgumentException or FormatException or OverflowException)
        {
            LayoutRestoreError = ex.ToString();
            return false;
        }
    }

    private void BuildDefaultLayout()
    {
        _items.Clear();
        _lastSides.Clear();
        var center = new LayoutPanel(new LayoutDocumentPane()) { Orientation = Orientation.Vertical };
        Manager.Layout = new LayoutRoot { RootPanel = new LayoutPanel(center) { Orientation = Orientation.Horizontal } };
        foreach (var pane in _panes) AddPane(pane);
    }

    private void AddPane(DockPane pane)
    {
        LayoutContent item = pane.Kind == DockPaneKind.Document
            ? new LayoutDocument()
            : new LayoutAnchorable { CanHide = true, CanClose = false, CanAutoHide = true, CanDockAsTabbedDocument = true };
        item.ContentId = pane.Id;
        item.Title = pane.Title;
        // 내용은 배치에 넣기 전에 준다. AvalonDock은 배치에 들어오는 칸의 내용을 그때 DockingManager의 논리 자식으로 삼는다
        // (저장한 배치를 복원할 때와 같은 상태). 자리가 비어 있어 싸고, 그 뒤로는 자리를 화면에 붙여도 상속 값을 다시 계산하지 않는다.
        item.Content = ContentFor(pane);
        item.CanFloat = true;
        item.CanClose = pane.Kind == DockPaneKind.Document && pane.CanClose;
        if (item is LayoutDocument document) DocumentPane().Children.Add(document);
        else AddTool((LayoutAnchorable)item, pane);
        _items.Add(pane.Id, item);
        _lastSides.TryAdd(pane.Id, pane.Side);
        AttachEvents(item);
        if (!pane.IsVisible)
        {
            if (item is LayoutAnchorable tool) tool.Hide();
            else item.Parent?.RemoveChild(item);
        }
    }

    private LayoutDocumentPane DocumentPane()
    {
        var pane = Manager.Layout.Descendents().OfType<LayoutDocumentPane>().FirstOrDefault();
        if (pane is not null) return pane;
        pane = new LayoutDocumentPane();
        Manager.Layout.RootPanel.Children.Add(pane);
        return pane;
    }

    private void AddTool(LayoutAnchorable tool, DockPane spec)
    {
        var group = spec.Group ?? spec.Side.ToString();
        // A named column gets its own prefix so it never joins the outer side column (saved layouts of the default column keep "host:Side:").
        var prefix = spec.Column is { Length: > 0 } column ? "host:" + spec.Side + "@" + column + ":" : "host:" + spec.Side + ":";
        var name = prefix + group;
        var pane = Manager.Layout.Descendents().OfType<LayoutAnchorablePane>().FirstOrDefault(p => p.Name == name && !p.IsHostedInFloatingWindow);
        if (pane is null)
        {
            var size = double.IsFinite(spec.Size) && spec.Size > 0 ? spec.Size : 280;
            var height = double.IsFinite(spec.Weight) && spec.Weight > 0 ? new GridLength(spec.Weight, GridUnitType.Star) : new GridLength(size);
            pane = new LayoutAnchorablePane { Name = name, DockWidth = new GridLength(size), DockHeight = height, DockMinWidth = 80, DockMinHeight = 60 };
            if (spec.Side is DockSide.Left or DockSide.Right)
            {
                var sibling = Manager.Layout.Descendents().OfType<LayoutAnchorablePane>().FirstOrDefault(p => p.Name?.StartsWith(prefix, StringComparison.Ordinal) == true && !p.IsHostedInFloatingWindow);
                if (sibling?.Parent is LayoutAnchorablePaneGroup columnGroup) columnGroup.Children.Add(pane);
                else
                {
                    var root = Manager.Layout.RootPanel;
                    if (root.Orientation != Orientation.Horizontal)
                    {
                        root = new LayoutPanel(root) { Orientation = Orientation.Horizontal };
                        Manager.Layout.RootPanel = root;
                    }
                    var groupPanel = new LayoutAnchorablePaneGroup(pane) { Orientation = Orientation.Vertical, DockWidth = new GridLength(size) };
                    if (spec.Column is { Length: > 0 })
                    {
                        // Inner columns sit right beside the document branch: [outer left, inner left, document, inner right, outer right].
                        var document = DocumentPane();
                        ILayoutElement branch = document;
                        while (branch.Parent is not null && !ReferenceEquals(branch.Parent, root)) branch = branch.Parent;
                        var index = root.Children.IndexOf((ILayoutPanelElement)branch);
                        if (index < 0) index = spec.Side == DockSide.Left ? 0 : root.Children.Count;
                        root.Children.Insert(spec.Side == DockSide.Left ? index : Math.Min(root.Children.Count, index + 1), groupPanel);
                    }
                    else if (spec.Side == DockSide.Left) root.Children.Insert(0, groupPanel);
                    else root.Children.Add(groupPanel);
                }
            }
            else
            {
                var document = DocumentPane();
                var center = document.Parent as LayoutPanel;
                if (center is null || center.Orientation != Orientation.Vertical)
                {
                    var parent = document.Parent;
                    parent.RemoveChild(document);
                    center = new LayoutPanel(document) { Orientation = Orientation.Vertical };
                    if (parent is LayoutPanel panel) panel.Children.Add(center);
                    else Manager.Layout.RootPanel.Children.Add(center);
                }
                if (spec.Side == DockSide.Top) center.Children.Insert(0, pane);
                else center.Children.Add(pane);
            }
        }
        pane.Children.Add(tool);
    }

    private void AttachEvents(LayoutContent item)
    {
        item.Closing += OnClosing;
        item.PropertyChanged += OnItemPropertyChanged;
        if (item is LayoutAnchorable tool)
        {
            tool.IsVisibleChanged += OnVisibilityChanged;
            tool.Hiding += OnPaneHiding;
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (sender is not LayoutContent item) return;
        e.Cancel = true;
        SetPaneVisible(item.ContentId, false);
    }

    private void OnVisibilityChanged(object? sender, EventArgs e) => PublishVisibility();

    private void OnPaneHiding(object? sender, CancelEventArgs e)
    {
        if (sender is LayoutAnchorable item && GetPaneSide(item.ContentId) is { } side) _lastSides[item.ContentId] = side;
    }

    private void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!_changingLayout && sender is LayoutContent item && e.PropertyName is "Parent" or "IsFloating" && _focusedElements.TryGetValue(item.ContentId, out var focus))
            RestoreFocus(focus);
    }

    private void ReleaseContent()
    {
        // 배치를 바꾸기 전에 뷰를 자리에서 뗀다. 뷰를 붙인 채 자리가 배치에서 빠지면 뷰 전체를 다시 계산한다(DockPaneSlot 참고).
        foreach (var slot in _slots.Values) slot.Detach();
        foreach (var item in _items.Values.Concat(Manager.Layout.Descendents().OfType<LayoutContent>()).Distinct().ToArray())
        {
            item.Closing -= OnClosing;
            item.PropertyChanged -= OnItemPropertyChanged;
            if (item is LayoutAnchorable tool)
            {
                tool.IsVisibleChanged -= OnVisibilityChanged;
                tool.Hiding -= OnPaneHiding;
            }
            item.Content = null;
        }
    }

    private void PublishVisibility()
    {
        if (_changingLayout) return;
        foreach (var id in _items.Keys.ToArray())
        {
            var visible = IsPaneVisible(id);
            if (_visibility.TryGetValue(id, out var previous) && previous == visible) continue;
            _visibility[id] = visible;
            PaneVisibilityChanged?.Invoke(this, new DockPaneVisibilityChangedEventArgs(id, visible));
        }
        SchedulePlacementNotification();
    }

    private void OnLayoutChanged(object? sender, EventArgs e)
    {
        if (_observedLayout is not null) _observedLayout.Updated -= OnLayoutUpdated;
        _observedLayout = Manager.Layout;
        _observedLayout.Updated += OnLayoutUpdated;
        SchedulePlacementNotification();
    }

    private void OnLayoutUpdated(object? sender, EventArgs e) => SchedulePlacementNotification();

    private void SchedulePlacementNotification()
    {
        if (_changingLayout || _disposed || _placementNotificationPending) return;
        _placementNotificationPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _placementNotificationPending = false;
            if (_changingLayout || _disposed) return;
            foreach (var id in _items.Keys)
                if (GetPaneSide(id) is { } side) _lastSides[id] = side;
            var signature = string.Join(";", _items.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}:{GetPaneSide(p.Key)}:{p.Value.IsFloating}:{IsPaneVisible(p.Key)}"));
            if (signature == _placementSignature) return;
            _placementSignature = signature;
            LayoutPlacementChanged?.Invoke(this, EventArgs.Empty);
        }));
    }

    private void RestoreFocus(IInputElement? focus)
    {
        if (focus is UIElement element)
            Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
            {
                if (!_disposed && element.IsVisible)
                {
                    // 예약한 뒤 실행되기 전에 창이 닫히는 중일 수 있다(예: 분리된 미리보기 창을 닫을 때). 그때 Activate는
                    // InvalidOperationException을 던져 앱 전체가 종료되므로, 닫히는 창이면 포커스 복원을 건너뛴다.
                    var window = Window.GetWindow(element);
                    if (window is not null)
                    {
                        try { window.Activate(); }
                        catch (InvalidOperationException) { return; }
                    }
                    Keyboard.Focus(element);
                }
            }));
    }

    private void RememberFocus(LayoutContent item)
    {
        if (GetPaneSide(item.ContentId) is { } side) _lastSides[item.ContentId] = side;
        if (item.Content is UIElement { IsKeyboardFocusWithin: true } && Keyboard.FocusedElement is { } focus)
            _focusedElements[item.ContentId] = focus;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        // AvalonDock's DockingManager_Loaded (runs after this handler: Loaded is broadcast parent first) makes its overlay window
        // with this Window as Owner. WPF throws InvalidOperationException from that render-time callback when the owner has no HWND,
        // i.e. it was never shown (offscreen/hidden hosting). A shown window already has a handle, so this is a no-op there.
        if (owner is not null && new System.Windows.Interop.WindowInteropHelper(owner).Handle == IntPtr.Zero)
            new System.Windows.Interop.WindowInteropHelper(owner).EnsureHandle();
        if (ReferenceEquals(owner, _owner)) return;
        if (_owner is not null) _owner.Closing -= OnOwnerClosing;
        _owner = owner;
        if (_owner is not null) _owner.Closing += OnOwnerClosing;
    }

    private void OnOwnerClosing(object? sender, CancelEventArgs e) => DrainFloatingCreation();

    private void DrainFloatingCreation()
    {
        // AvalonDock defers restored floating Window.Show. Drain that framework operation before
        // replacing its model or closing its owner; otherwise it can try to show an already closed window.
        if (Manager.Layout.FloatingWindows.Count > 0 && !Dispatcher.HasShutdownStarted)
            Dispatcher.Invoke(() => { }, DispatcherPriority.Background);
    }

    private void ClampFloatingBounds(XDocument xml)
    {
        var dpi = VisualTreeHelper.GetDpi(Manager);
        var areas = System.Windows.Forms.Screen.AllScreens.Select(s => new Rect(s.WorkingArea.X / dpi.DpiScaleX, s.WorkingArea.Y / dpi.DpiScaleY, s.WorkingArea.Width / dpi.DpiScaleX, s.WorkingArea.Height / dpi.DpiScaleY)).ToArray();
        if (areas.Length == 0) areas = [SystemParameters.WorkArea];
        foreach (var element in xml.Descendants().Where(e => e.Attribute("FloatingLeft") is not null))
        {
            double Number(string name, double fallback) => double.TryParse((string?)element.Attribute(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : fallback;
            var left = Number("FloatingLeft", areas[0].Left);
            var top = Number("FloatingTop", areas[0].Top);
            var area = areas.FirstOrDefault(a => a.Contains(new Point(left + 20, top + 20)));
            if (area.IsEmpty || area.Width == 0) area = areas[0];
            var width = Math.Clamp(Number("FloatingWidth", 640), Math.Min(160, area.Width), area.Width);
            var height = Math.Clamp(Number("FloatingHeight", 480), Math.Min(100, area.Height), area.Height);
            element.SetAttributeValue("FloatingWidth", width.ToString(CultureInfo.InvariantCulture));
            element.SetAttributeValue("FloatingHeight", height.ToString(CultureInfo.InvariantCulture));
            element.SetAttributeValue("FloatingLeft", Math.Clamp(left, area.Left, area.Right - width).ToString(CultureInfo.InvariantCulture));
            element.SetAttributeValue("FloatingTop", Math.Clamp(top, area.Top, area.Bottom - height).ToString(CultureInfo.InvariantCulture));
        }
    }
}
