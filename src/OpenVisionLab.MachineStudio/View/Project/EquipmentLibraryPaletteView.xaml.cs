using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Project;

/// <summary>
/// 역할: 장비 배치 화면 오른쪽 4번 열의 "장치 라이브러리" 팔레트(시안 #r55BuilderPalette)를 보인다.
/// 검색 조건과 안내는 EquipmentPaletteSearchViewModel에서 받아 목록과 단추에 표시한다.
/// 열림 · 접힘은 Navigation.IsEquipmentPaletteOpen이 가진다.
/// 연관 클래스:
/// - MainViewModel: 카드 목록(EquipmentPaletteCardGroups) · 추가 명령 · 장치 추가 창 열기.
/// - ShellWindow: 4번 열 폭(248 또는 24)과 인스펙터와의 교대를 정한다.
/// </summary>
public partial class EquipmentLibraryPaletteView : UserControl
{
    public EquipmentLibraryPaletteView()
    {
        InitializeComponent();
        UpdateCollapsedLabel();
        WireCard();
        // 묶음 목록이 새로 만들어지면 컬렉션 뷰 필터가 사라지므로 검색 글로 다시 건다.
        DataContextChanged += (_, args) =>
        {
            _scrollOffset = 0;
            _scrollProjectId = null;
            _scrollGroupCount = -1;
            // 뷰모델 구독은 DataContext가 바뀌거나 비워질 때(트리에서 빠질 때 포함) 함께 푼다. 풀지 않으면 앱 내내 사는 MainViewModel이
            // 버린 팔레트 뷰를 계속 붙잡는다(2026-12-05 통합 실행: 놓아 준 팔레트가 수거되지 않음).
            if (args.OldValue is MainViewModel oldViewModel)
            {
                oldViewModel.Navigation.EquipmentPaletteFocusRequested -= OnEquipmentPaletteFocusRequested;
                oldViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            }
            if (args.NewValue is MainViewModel viewModel)
            {
                viewModel.Navigation.EquipmentPaletteFocusRequested += OnEquipmentPaletteFocusRequested;
                viewModel.PropertyChanged += OnViewModelPropertyChanged;
            }
        };
        // 도킹 칸에 붙는 뷰라 Unloaded가 오지 않을 수 있어 정적 이벤트에는 약한 전달자를 건다(WeakStaticEventLease 참고).
        _languageLease = OpenVisionLab.MachineStudio.Behavior.WeakStaticEventLease.Create(this,
            static handler => OpenVisionLanguageService.LanguageChanged += handler, static handler => OpenVisionLanguageService.LanguageChanged -= handler,
            static (view, sender, args) => view.OnLanguageChanged(sender, args));
        _dragEndedLease = OpenVisionLab.MachineStudio.Behavior.WeakStaticEventLease.Create<EquipmentLibraryPaletteView, FrameworkElement, OpenVisionLab.MachineStudio.Behavior.LibraryDragBehavior.DragOutcome>(this,
            static handler => OpenVisionLab.MachineStudio.Behavior.LibraryDragBehavior.DragEnded += handler, static handler => OpenVisionLab.MachineStudio.Behavior.LibraryDragBehavior.DragEnded -= handler,
            static (view, source, outcome) => view.OnLibraryDragEnded(source, outcome));
        Loaded += (_, _) => { _languageLease.Attach(); _dragEndedLease.Attach(); };
        Unloaded += (_, _) => { _languageLease.Detach(); _dragEndedLease.Detach(); };
    }

    private readonly OpenVisionLab.MachineStudio.Behavior.WeakStaticEventLease _languageLease;
    private readonly OpenVisionLab.MachineStudio.Behavior.WeakStaticEventLease _dragEndedLease;

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.EquipmentPaletteCardGroups) || sender is not MainViewModel viewModel) return;
        CloseCard();
        ApplySearchFilter();
        KeepScrollOffset(viewModel);
    }

    // 정적 이벤트라 왼쪽 라이브러리 등 다른 곳의 끌기도 오므로 이 팔레트 안의 단추만 반영한다.
    private void OnLibraryDragEnded(FrameworkElement source, OpenVisionLab.MachineStudio.Behavior.LibraryDragBehavior.DragOutcome outcome)
    {
        if (!IsAncestorOf(source)) return;
        CloseCard();
        _cardSuppressFrom = Mouse.GetPosition(this); // 끌기가 끝난 자리에서 4 px 넘게 움직이기 전까지 카드를 띄우지 않는다.
        if (DataContext is MainViewModel viewModel) viewModel.LibraryDragEndedCommand.Execute(outcome);
    }

    // spec5:740~741 종류 단추 카드. 표준 ToolTipService는 닫힘 지연 · Esc · 4 px 재표시 방지가 없어 ToolTip 하나를 코드로 직접 열고 닫는다.
    // 명세에 값이 있는 것만 쓴다: 열림 0.28 s(떠 있으면 0.06 s) · 단추에서 벗어나면 0.15 s · 라이브러리 밖이면 0.08 s · 누르기/Esc/끌기/포커스 이동은 바로 · 4 px.
    private const int CardShowMs = 280, CardShowWhenOpenMs = 60, CardHideFromButtonMs = 150, CardHideFromLibraryMs = 80;
    private const double CardSuppressPx = 4;
    private readonly ToolTip _card = new() { Placement = PlacementMode.Left, HorizontalOffset = -8, StaysOpen = true, IsHitTestVisible = false };
    private readonly DispatcherTimer _cardShowTimer = new();
    private readonly DispatcherTimer _cardHideTimer = new();
    private Button? _cardButton;
    private Button? _cardPendingButton;
    private Point? _cardSuppressFrom;

    private static bool IsKindButton(object? element) => element is Button { Tag: "PaletteKind" };

    private static Button? FindKindButton(DependencyObject? element)
    {
        while (element is not null && !IsKindButton(element))
            element = element is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        return element as Button;
    }

    private void WireCard()
    {
        _card.MaxWidth = 400; // The shared tooltip style caps at 260; preview content is 280 or 360 wide.
        _card.ContentTemplate = (DataTemplate)FindResource("PaletteCardPreviewTemplate");
        _cardShowTimer.Tick += (_, _) =>
        {
            _cardShowTimer.Stop();
            var pending = _cardPendingButton;
            _cardPendingButton = null;
            if (pending is not null) ShowCard(pending);
        };
        _cardHideTimer.Tick += (_, _) => CloseCard();
        PaletteGroups.PreviewMouseMove += OnCardMouseMove;
        PaletteGroups.PreviewMouseLeftButtonDown += (_, e) => { CloseCard(); _cardSuppressFrom = e.GetPosition(this); };
        PaletteGroups.GotKeyboardFocus += (_, e) =>
        {
            // 키보드로 포커스가 올 때만 바로 띄운다. 마우스 클릭의 포커스는 누르기에서 이미 닫았다.
            if (IsKindButton(e.NewFocus) && InputManager.Current.MostRecentInputDevice is KeyboardDevice) ShowCard((Button)e.NewFocus);
        };
        PaletteGroups.LostKeyboardFocus += (_, e) => { if (!IsKindButton(e.NewFocus)) CloseCard(); };
        MouseLeave += (_, _) => { _cardShowTimer.Stop(); _cardPendingButton = null; if (_cardButton is not null) StartCardTimer(_cardHideTimer, CardHideFromLibraryMs); };
        PreviewKeyDown += (_, e) =>
        {
            if (_cardButton is not null && (e.Key == Key.Escape || (e.Key is Key.Enter or Key.Space && IsKindButton(e.OriginalSource)))) CloseCard();
        };
        IsVisibleChanged += (_, _) => { if (!IsVisible) CloseCard(); };
        Unloaded += (_, _) => CloseCard();
    }

    private static void StartCardTimer(DispatcherTimer timer, int milliseconds)
    {
        timer.Stop();
        timer.Interval = TimeSpan.FromMilliseconds(milliseconds);
        timer.Start();
    }

    private void OnCardMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) return; // 누른 채 움직이면 끌기
        if (_cardSuppressFrom is { } from)
        {
            if ((e.GetPosition(this) - from).Length <= CardSuppressPx) return;
            _cardSuppressFrom = null;
        }
        var button = FindKindButton(e.OriginalSource as DependencyObject);
        if (button is null)
        {
            _cardShowTimer.Stop();
            _cardPendingButton = null;
            if (_cardButton is not null && !_cardHideTimer.IsEnabled) StartCardTimer(_cardHideTimer, CardHideFromButtonMs);
            return;
        }
        if (button == _cardButton)
        {
            _cardHideTimer.Stop();
            _cardShowTimer.Stop();
            _cardPendingButton = null;
            return;
        }
        if (_cardPendingButton == button) return;
        // 다른 단추로 옮기면 떠 있던 카드의 닫힘 타이머는 새 카드가 뜰 때까지 그대로 두어 0.15 s 안에 새 카드가 뜨면 바로 바뀐다.
        _cardPendingButton = button;
        StartCardTimer(_cardShowTimer, _cardButton is null ? CardShowMs : CardShowWhenOpenMs);
    }

    // 스크롤하면 단추가 보이는 동안 따라가고, 안 보이면 닫는다(spec5:741).
    private bool IsCardButtonVisible(Button button)
    {
        if (!button.IsLoaded || !button.IsVisible || !PaletteScroll.IsAncestorOf(button)) return false;
        var bounds = button.TransformToAncestor(PaletteScroll).TransformBounds(new Rect(button.RenderSize));
        return bounds.IntersectsWith(new Rect(0, 0, PaletteScroll.ViewportWidth, PaletteScroll.ViewportHeight));
    }

    private void FollowCardOnScroll()
    {
        if (_cardButton is null) return;
        if (!IsCardButtonVisible(_cardButton)) { CloseCard(); return; }
        PlaceCard();
    }

    // spec5:742 카드 자리: 라이브러리(이 뷰) 왼쪽 8 px 옆에서 위는 단추 위와 맞추고, 카드가 장면 높이 밖으로 나가지 않게 세로를 보정한다.
    // 좌표는 모두 WPF 단위(창 루트 기준)라 화면 배율(1920 폭 1.15)이 LayoutTransform이든 DPI든 이미 반영돼 있어 따로 나누지 않는다.
    // 장면 높이는 ShellWindow의 SceneDocumentView 영역이고, 창이나 그 요소를 찾지 못하면 창 높이, 창이 없으면 보정하지 않는다.
    private double _cardHeight;

    private (double Top, double Height)? SceneRangeInPalette()
    {
        if (Window.GetWindow(this) is not { } window || !IsDescendantOf(window)) return null;
        var scene = window.FindName("SceneDocumentView") as FrameworkElement;
        var area = scene is { IsVisible: true, ActualHeight: > 0 } && scene.IsDescendantOf(window)
            ? scene.TransformToAncestor(window).TransformBounds(new Rect(scene.RenderSize))
            : new Rect(window.RenderSize);
        var paletteTop = TransformToAncestor(window).Transform(new Point()).Y;
        return (area.Top - paletteTop, area.Height);
    }

    private double MeasureCard()
    {
        _card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return _card.DesiredSize.Height;
    }

    private void PlaceCard()
    {
        if (_cardButton is null) return;
        var top = _cardButton.TranslatePoint(new Point(), this).Y;
        if (SceneRangeInPalette() is { } scene) top = Math.Max(scene.Top, Math.Min(top, scene.Top + scene.Height - _cardHeight));
        _card.VerticalOffset = top;
    }

    private void ShowCard(Button button)
    {
        _cardHideTimer.Stop();
        if (button.DataContext is not DeviceCardItem card || !IsCardButtonVisible(button)) return;
        _card.IsOpen = false;
        _card.PlacementTarget = this;
        _card.Content = card;
        var compactBelt = card.IsBeltConveyorPreview && Window.GetWindow(this)?.ActualWidth <= 1400;
        var pictureHeight = card.IsBeltConveyorPreview && !compactBelt ? 126 : DeviceCardLayoutRule.PictureHeight;
        var cardWidth = card.IsBeltConveyorPreview ? compactBelt ? 254 : 292 : DeviceCardLayoutRule.NarrowWidth;
        var placement = (DataContext as MainViewModel)?.PalettePlacementText(card) ?? card.PreviewPressLine;
        _card.Tag = new DeviceCardLayoutRule.CardLayout(pictureHeight, cardWidth) { PlacementText = placement };
        if (card.IsAvailable && SceneRangeInPalette() is { } scene)
            _card.Tag = DeviceCardLayoutRule.Resolve(MeasureCard(), scene.Height, pictureHeight, cardWidth) with { PlacementText = placement };
        _cardHeight = MeasureCard();
        _cardButton = button;
        PlaceCard();
        _card.IsOpen = true;
    }

    private void CloseCard()
    {
        _cardShowTimer.Stop();
        _cardHideTimer.Stop();
        _cardPendingButton = null;
        _cardButton = null;
        _card.IsOpen = false;
    }

    private void OnSearchTextChanged(object sender, TextChangedEventArgs e) => ApplySearchFilter();

    // 정적 이벤트라 다른 UI 스레드의 화면에서도 오므로 이 뷰의 스레드에서만 다시 계산한다.
    private void OnLanguageChanged(object? sender, EventArgs e) { if (Dispatcher.CheckAccess()) { UpdateCollapsedLabel(); ApplySearchFilter(); } }

    // 접힌 띠 문구는 spec5:691 "장치 추가"다. 번역 사전에 없는 문구라 키와 영어 기본값을 코드에서 준다.
    private void UpdateCollapsedLabel()
    {
        PaletteCollapsedLabel.Text = OpenVisionLanguageService.T("Equipment.PaletteCollapsedLabel", "장치 추가", "Add device");
        // spec5:693 바닥글.
        PaletteFooterNote.Text = OpenVisionLanguageService.T("Equipment.PaletteFooter",
            "누르면 장면에 추가 · 장면으로 끌면 그 자리에 · 목록은 그대로 남음",
            "Click to add to the scene · drag onto the scene to place it there · the list stays as is");
    }

    // spec5:695 — 상단 [+ 장치 추가] · 장치 탭 [+ 추가] · 메뉴 · 접힌 띠가 모두 ExpandEquipmentPaletteCommand로 와서 검색칸에 포커스한다(이미 펼쳐져 있어도).
    private void OnEquipmentPaletteFocusRequested(object? sender, EventArgs e)
    {
        // 펼침 표시(Visibility)가 반영된 뒤에 포커스를 줘야 하므로 Loaded 우선순위로 미룬다.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() => { if (PaletteSearchBox.IsVisible) PaletteSearchBox.Focus(); }));
    }

    // spec5:697 — 세로 스크롤 위치는 메모리에만 기억한다. 접힘 · 다른 뷰 이동으로 가려지면 스크롤 막대가 0으로 당겨지므로 사용자가 직접 민 값만 담는다.
    private double _scrollOffset;
    private string? _scrollProjectId;
    private int _scrollGroupCount = -1;

    private void OnPaletteScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        FollowCardOnScroll();
        if (e.VerticalChange != 0 && e.ExtentHeightChange == 0 && e.ViewportHeightChange == 0 && PaletteScroll.IsVisible)
            _scrollOffset = PaletteScroll.VerticalOffset;
    }

    private void OnPaletteScrollVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) { if (e.NewValue is true) RestoreScrollOffset(); }

    // 레시피가 바뀌거나 라인 형태를 골라 묶음 수가 달라지면 맨 위로, 장치만 넣어 목록이 다시 만들어지면 위치를 유지한다.
    // shortcut: 라인 형태 선택은 묶음 개수 변화로 짐작한다(형태 키는 MainViewModel 내부 값), 언어만 바뀐 경우는 개수가 같아 위치가 남는다.
    private void KeepScrollOffset(MainViewModel viewModel)
    {
        var projectId = viewModel.RecipeIdentityText; // 레시피 이름 · Id 글: CurrentProject는 보호 멤버라 공개 글로 바뀜을 본다
        var groupCount = viewModel.EquipmentPaletteCardGroups.Count;
        if (projectId != _scrollProjectId || groupCount != _scrollGroupCount) _scrollOffset = 0;
        _scrollProjectId = projectId;
        _scrollGroupCount = groupCount;
        RestoreScrollOffset();
    }

    private void RestoreScrollOffset() =>
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() => PaletteScroll.ScrollToVerticalOffset(_scrollOffset)));

    private void ApplySearchFilter()
    {
        if (DataContext is not MainViewModel viewModel) return;
        var groups = viewModel.EquipmentPaletteCardGroups;
        var search = new EquipmentPaletteSearchViewModel(groups, PaletteSearchBox.Text,
            PaletteCustomKindButton.Content as string, PaletteTrayLabel.Text, PaletteTrayButton.ToolTip as string);
        foreach (var group in groups) CollectionViewSource.GetDefaultView(group.Cards).Filter = search.CardFilter;
        CollectionViewSource.GetDefaultView(groups).Filter = search.GroupFilter;
        PaletteCustomKindButton.Visibility = search.ShowCustom ? Visibility.Visible : Visibility.Collapsed;
        PaletteTrayButton.Visibility = search.ShowTray ? Visibility.Visible : Visibility.Collapsed;
        PaletteSearchNote.Text = search.Note;
        PaletteSearchNote.Visibility = search.ShowNote ? Visibility.Visible : Visibility.Collapsed;
    }
}
