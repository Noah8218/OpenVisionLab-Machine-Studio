using System.ComponentModel;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.TextFormatting;
using System.Windows.Threading;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Sequence;

public partial class SequenceEditorView : UserControl
{
    public static readonly DependencyProperty StepViewIndexProperty = DependencyProperty.Register(nameof(StepViewIndex), typeof(int), typeof(SequenceEditorView), new PropertyMetadata(0));

    public int StepViewIndex
    {
        get => (int)GetValue(StepViewIndexProperty);
        set => SetValue(StepViewIndexProperty, value);
    }

    public static readonly DependencyProperty ShowInlineEditorProperty = DependencyProperty.Register(nameof(ShowInlineEditor), typeof(bool), typeof(SequenceEditorView),
        new PropertyMetadata(true, (owner, args) =>
        {
            var view = (SequenceEditorView)owner;
            if (view.InlineEditorColumn is null) return;
            view.InlineEditorColumn.MinWidth = (bool)args.NewValue ? 280 : 0;
            view.InlineEditorColumn.Width = (bool)args.NewValue ? new GridLength(0.55, GridUnitType.Star) : new GridLength(0);
        }));

    public bool ShowInlineEditor { get => (bool)GetValue(ShowInlineEditorProperty); set => SetValue(ShowInlineEditorProperty, value); }

    public static readonly DependencyProperty ShowUnitSettingsProperty = DependencyProperty.Register(nameof(ShowUnitSettings), typeof(bool), typeof(SequenceEditorView), new PropertyMetadata(true));

    public bool ShowUnitSettings { get => (bool)GetValue(ShowUnitSettingsProperty); set => SetValue(ShowUnitSettingsProperty, value); }

    /// <summary>
    /// 시안 v24(12차): 2. 시퀀스 편집의 흐름도와 스텝 표는 서로 다른 도킹 칸이라 동시에 띄울 수 있다. 같은 뷰를 두 번 만들어
    /// 하나는 흐름도만(<see cref="SequenceEditorDockedPart.Flow"/>), 하나는 표만(<see cref="SequenceEditorDockedPart.Table"/>) 보인다.
    /// 표를 뷰 밖으로 떼어 내면 안쪽 스타일이 이 뷰를 조상으로 찾는 바인딩(IsR24Docked 등)이 끊기므로 떼어 내지 않는다.
    /// 흐름도 · 표 전환 탭과 3D 보기 단추는 도킹 탭과 3D 칸이 대신하므로 숨긴다.
    /// </summary>
    public static readonly DependencyProperty DockedPartProperty = DependencyProperty.Register(nameof(DockedPart), typeof(SequenceEditorDockedPart), typeof(SequenceEditorView),
        new PropertyMetadata(SequenceEditorDockedPart.All, (owner, _) => ((SequenceEditorView)owner).ApplyDockedPart()));

    public SequenceEditorDockedPart DockedPart { get => (SequenceEditorDockedPart)GetValue(DockedPartProperty); set => SetValue(DockedPartProperty, value); }

    private void ApplyDockedPart()
    {
        if (StepViewTabs is null) return;
        var part = DockedPart;
        if (part == SequenceEditorDockedPart.All) return;
        // 고정 보기: 뷰모델의 흐름도/표 전환(ProcessViewIndex)과 묶지 않는다. 두 칸이 같은 뷰모델을 쓰기 때문이다.
        SetValue(StepViewIndexProperty, part == SequenceEditorDockedPart.Table ? 1 : 0);
        ProcessViewToolbar.Visibility = Visibility.Collapsed;
        // 빈 묶음 틀도 접는다. 남아 있으면 오른쪽 여백 3 px만큼 첫 줄이 밀려 줄을 바꿨을 때 둘째 줄과 왼쪽 끝이 어긋났다(시각 QA P-04).
        ProcessViewToggleGroup.Visibility = Visibility.Collapsed;
        ProcessSceneToggle.Visibility = Visibility.Collapsed;
        // 사용자 지시(2026-12-04 "마우스 휠로 ZOOM IN OUT이 되면 필요 없다", "[유닛 개요]는 남겨"): 흐름도 도구 막대의 [−] 배율 [+] [100%]를 뺀다.
        // 확대 · 축소는 휠(커서 중심), 한눈에 보기는 맞춤 보기 단추가 맡는다. [유닛 개요](요약 보기 전환)는 그대로 둔다. 다른 화면의 같은 편집기(All)도 그대로다.
        foreach (var zoomControl in new FrameworkElement[] { FlowZoomOutButton, FlowZoomText, FlowZoomInButton, FlowZoomResetButton })
            zoomControl.Visibility = Visibility.Collapsed;
        if (part == SequenceEditorDockedPart.Table)
        {
            DockedStepListHeader.Visibility = Visibility.Collapsed;
            ProcessFlowFooter.Visibility = Visibility.Collapsed;
            ProcessFlowToolbar.Visibility = Visibility.Collapsed;
            if (!_tableEditHooked)
            {
                // 시안 v24(12차): 스텝 표 행 더블클릭 = 연필과 같이 편집 칸을 연다(행 아래, 공간이 없으면 위).
                _tableEditHooked = true;
                StepListDataGrid.MouseDoubleClick += OnTableRowDoubleClick;
                AllUnitsTableViewport.PreviewMouseDoubleClick += OnAllUnitsRowDoubleClick;
            }
        }
        foreach (var header in FindVisualChildren<TabPanel>(StepViewTabs)) header.Visibility = Visibility.Collapsed;
    }

    private bool _tableEditHooked;

    private void OnTableRowDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (DataContext is not SequenceEditorViewModel editor || editor.SelectedStep is not { } step
            || Window.GetWindow(this) is not Shell.ShellWindow shell) return;
        for (var source = e.OriginalSource as DependencyObject; source is not null; source = VisualTreeHelper.GetParent(source))
        {
            if (source is System.Windows.Controls.Primitives.TextBoxBase or System.Windows.Controls.Primitives.ButtonBase) return;
            if (source is DataGridRow row)
            {
                shell.OpenSequenceStepEditor(step.Id, shell.ToOverlay(row, new Rect(row.RenderSize)),
                    shell.ToOverlay(StepListDataGrid, new Rect(StepListDataGrid.RenderSize)), sideFirst: false, row);
                e.Handled = true;
                return;
            }
        }
    }

    // 고정(R24) 표는 유닛별 행 목록(ItemsControl)이다. 행의 DataContext가 그 스텝이다.
    private void OnAllUnitsRowDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && OpenTableRowEditor(source, (IInputElement?)null)) e.Handled = true;
    }

    // 시안 v24(12차): 고른 행 왼쪽 연필.
    private void OnTableRowPencilClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button pencil && OpenTableRowEditor(pencil, pencil)) e.Handled = true;
    }

    private bool OpenTableRowEditor(DependencyObject origin, IInputElement? returnFocus)
    {
        if (DataContext is not SequenceEditorViewModel editor || Window.GetWindow(this) is not Shell.ShellWindow shell) return false;
        FrameworkElement? row = null;
        for (var source = origin; source is not null && !ReferenceEquals(source, AllUnitsTableViewport); source = VisualTreeHelper.GetParent(source))
        {
            if (source is System.Windows.Controls.Primitives.TextBoxBase) return false;
            if (source is Border { DataContext: SequenceStepEditorItem } border) row = border;
        }
        if (row?.DataContext is not SequenceStepEditorItem step) return false;
        editor.SelectTableStepCommand.Execute(step);
        shell.OpenSequenceStepEditor(step.Id, shell.ToOverlay(row, new Rect(row.RenderSize)),
            shell.ToOverlay(AllUnitsTableViewport, new Rect(AllUnitsTableViewport.RenderSize)), sideFirst: false, returnFocus ?? row);
        return true;
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        for (int index = 0, count = VisualTreeHelper.GetChildrenCount(root); index < count; index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var nested in FindVisualChildren<T>(child)) yield return nested;
        }
    }

    private void OnFitAllClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ViewModel.SequenceEditorViewModel editor || FlowOverview.FindName("FlowViewport") is not ScrollViewer viewport || viewport.Content is not FrameworkElement content) return;
        // content.ActualWidth/Height는 LayoutTransform 전(100%) 크기다. 스크롤바가 없을 때의 뷰포트 기준으로 계산한다.
        double width = content.ActualWidth, height = content.ActualHeight;
        double availableWidth = viewport.ActualWidth - viewport.Padding.Left - viewport.Padding.Right;
        // 아래 여백은 가로 막대가 보이는 동안만 막대 높이만큼 늘어난다(시각 QA P-07). 맞춘 뒤에는 막대가 없으므로 위 여백과 같은 값으로 계산한다.
        double availableHeight = viewport.ActualHeight - viewport.Padding.Top - Math.Min(viewport.Padding.Bottom, viewport.Padding.Top);
        if (width <= 0 || height <= 0 || availableWidth <= 0 || availableHeight <= 0) return;
        editor.FitFlowCommand.Execute(Math.Min(availableWidth / width, availableHeight / height));
        FlowOverview.ResetFlowPan();
    }

    private void OnFlowZoomResetClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ViewModel.SequenceEditorViewModel editor) return;
        if (editor.ChangeFlowZoomCommand.CanExecute("reset")) editor.ChangeFlowZoomCommand.Execute("reset");
        FlowOverview.ResetFlowPan();
    }

    private void OnUnitSettingsClick(object sender, RoutedEventArgs e) => UnitSettingsPopup.IsOpen = true;

    // 시각 QA E-11: 유닛 칩 줄은 가로 막대를 숨겼으므로 휠로 옆으로 넘긴다(시뮬레이션 공정 라인 칩 줄 OnSimulationStagesMouseWheel과 같은 동작).
    private void OnProcessSelectorMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        if (FindVisualChildren<ScrollViewer>(ProcessSelectorComboBox).FirstOrDefault() is not { ScrollableWidth: > 0 } scroll) return;
        scroll.ScrollToHorizontalOffset(scroll.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    // 칩이 더 있는 쪽 끝 24 px(폭의 25% 이하)를 흐려 이어진다는 것을 보인다. 끝까지 넘겼거나 넘치지 않으면 그쪽은 흐리지 않는다.
    // SceneDocumentView.OnEquipmentUnitsScrollChanged와 같은 값이다. 마스크는 그리기에만 쓰며 누르기 영역은 바꾸지 않는다.
    private void OnProcessSelectorScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource is not ScrollViewer scroll) return;
        bool before = scroll.HorizontalOffset > 0.5;
        bool after = scroll.ScrollableWidth - scroll.HorizontalOffset > 0.5;
        if (!before && !after || scroll.ActualWidth <= 0)
        {
            if (scroll.OpacityMask is not null) scroll.OpacityMask = null;
            return;
        }
        double fade = Math.Min(0.25, 24 / scroll.ActualWidth);
        var mask = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        mask.GradientStops.Add(new GradientStop(before ? Colors.Transparent : Colors.Black, 0));
        mask.GradientStops.Add(new GradientStop(Colors.Black, fade));
        mask.GradientStops.Add(new GradientStop(Colors.Black, 1 - fade));
        mask.GradientStops.Add(new GradientStop(after ? Colors.Transparent : Colors.Black, 1));
        mask.Freeze();
        scroll.OpacityMask = mask;
    }

    // 시안 r225AutoInfo: 자동 생성 상태 칩은 바로 다시 만들지 않고 "자동 생성 상태" 창에 칩 문구와 설명을 보인다.
    // 고칠 단추는 그 명령을 지금 실행할 수 있을 때만 둔다(실행 중 잠금 · 장치 없음이면 설명과 [닫기]만). Enter는 [닫기]다.
    private void OnGenerationStateChipClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is not SequenceEditorViewModel || Window.GetWindow(this) is not { DataContext: MainViewModel main } owner) return;
        bool fromMenu = ProcessFlowTools.IsOverflowOpen;
        ProcessFlowTools.IsOverflowOpen = false;
        Dialogs.SequenceGenerationInfo.Show(owner, main);
        if (fromMenu && FlowMoreButton.IsVisible && owner.IsActive) FlowMoreButton.Focus();
    }

    private void OnFlowMoreInitialized(object sender, EventArgs e)
    {
        var popup = (Popup)sender;
        popup.Placement = PlacementMode.Custom;
        popup.CustomPopupPlacementCallback = (size, target, _) =>
            [new CustomPopupPlacement(Common.WindowBoundPopupPlacement.Place((FrameworkElement)popup.PlacementTarget, size, target), PopupPrimaryAxis.Horizontal)];
        Theme.OvlAnchoredPopup.Attach(popup);
    }

    private ToggleButton FlowMoreButton => (ToggleButton)ProcessFlowTools.Template.FindName("FlowMoreButton", ProcessFlowTools);

    private void OnFlowToolsSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // ToolBarPanel은 항상 표시할 항목의 너비를 무제한으로 잰다. 남은 폭 안에서만 줄바꿈한다.
        FlowMainTools.MaxWidth = Math.Max(0, e.NewSize.Width - FlowMoreButton.DesiredSize.Width);
    }

    private void OnFlowToolVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not false || sender is not ButtonBase { IsKeyboardFocused: true } tool) return;
        Dispatcher.InvokeAsync(() =>
        {
            // 도구가 다른 패널로 옮겨지는 동안 WPF가 초점을 원래 단추, 도구 모음, 또는 창에 잠시 둔다.
            if (!IsVisible || Window.GetWindow(this) is not { IsActive: true } owner) return;
            var focused = Keyboard.FocusedElement;
            if (focused is not null && focused != tool && focused != ProcessFlowTools && focused != owner) return;
            if (tool.IsVisible) tool.Focus();
            else if (FlowMoreButton.IsVisible) FlowMoreButton.Focus();
            else if (DockedStepOnceButton.IsVisible && DockedStepOnceButton.IsEnabled) DockedStepOnceButton.Focus();
            else if (GenerationStateChip.IsVisible) GenerationStateChip.Focus();
        }, DispatcherPriority.Input);
    }

    private void OnBulkTimeVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not FrameworkElement panel || !IsVisible) return;
        if (e.NewValue is true)
        {
            ProcessFlowTools.IsOverflowOpen = false;
            return;
        }
        if (!panel.IsKeyboardFocusWithin) return;
        Dispatcher.InvokeAsync(() =>
        {
            if (!IsVisible || panel.IsVisible || Window.GetWindow(this) is not { IsActive: true }) return;
            if (BulkTimeOpen.IsVisible && BulkTimeOpen.IsEnabled) BulkTimeOpen.Focus();
            else if (FlowMoreButton.IsVisible) FlowMoreButton.Focus();
        }, DispatcherPriority.Input);
    }

    private void OnFlowMoreOpened(object sender, EventArgs e)
    {
        var popup = (Popup)sender;
        Dispatcher.InvokeAsync(() =>
        {
            if (popup.IsOpen)
                FindVisualChildren<Button>(popup.Child).FirstOrDefault(button => button.IsEnabled && button.IsVisible)?.Focus();
        }, DispatcherPriority.Input);
    }

    // 드롭다운 목록의 유닛 항목을 눌렀을 때만(닫힌 상자의 표시값은 제외) 선택 변경이 끝난 뒤 3D 장면을 그 유닛 장치로 옮긴다.
    private void OnProcessItemMouseUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ViewModel.SequenceUnitNavigationItem item } element
            || ItemsControl.ContainerFromElement(ProcessSelectorComboBox, element) is not ListBoxItem
            || Window.GetWindow(this)?.DataContext is not ViewModel.MainViewModel main) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => main.FocusSequenceUnitDevicesCommand.Execute(item)));
    }

    private (DataGridLength Width, double MinWidth)[]? _legacyColumnLayout;
    private readonly (double Minimum, double Preferred)[] _contentColumnWidths = new (double, double)[5];
    private (double Minimum, double Preferred) _orderColumnWidths;
    private ScrollViewer? _stepListScrollViewer;
    private bool _columnRefreshQueued;
    private bool _columnTextChanged = true;
    private double _columnViewportWidth;

    public static readonly DependencyProperty IsR24DockedProperty = DependencyProperty.Register(nameof(IsR24Docked), typeof(bool), typeof(SequenceEditorView),
        new PropertyMetadata(false, (owner, args) =>
        {
            var view = (SequenceEditorView)owner;
            if (view.StepListDataGrid is null) return;
            view._legacyColumnLayout ??= view.StepListDataGrid.Columns.Select(column => (column.Width, column.MinWidth)).ToArray();
            for (int index = 0; index < view.StepListDataGrid.Columns.Count; index++)
            {
                var column = view.StepListDataGrid.Columns[index];
                column.MinWidth = (bool)args.NewValue ? 0 : view._legacyColumnLayout[index].MinWidth;
                if (!(bool)args.NewValue) column.Width = view._legacyColumnLayout[index].Width;
                else if (index == 0) column.Width = new DataGridLength(30);
                else if (index == 6) column.Width = new DataGridLength(170);
            }
            view._columnViewportWidth = 0;
            foreach (var text in VisualChildren(view.StepListDataGrid).OfType<TextBlock>()) text.GetBindingExpression(TextBlock.TextProperty)?.UpdateTarget();
            view.QueueColumnRefresh(measureText: true);
        }));
    public bool IsR24Docked { get => (bool)GetValue(IsR24DockedProperty); set => SetValue(IsR24DockedProperty, value); }

    private void OnStepListLoaded(object sender, RoutedEventArgs args)
    {
        _stepListScrollViewer = StepListDataGrid.Template.FindName("DG_ScrollViewer", StepListDataGrid) as ScrollViewer ?? VisualChildren(StepListDataGrid).OfType<ScrollViewer>().FirstOrDefault();
        QueueColumnRefresh(measureText: true);
    }

    private void OnStepListUnloaded(object sender, RoutedEventArgs args)
    {
        _stepListScrollViewer = null;
        _columnViewportWidth = 0;
        _columnTextChanged = true;
    }

    private void OnStepListTargetUpdated(object sender, RoutedEventArgs args)
    {
        if (sender == StepListDataGrid && args is DataTransferEventArgs { Property: var targetProperty } && targetProperty == Selector.SelectedItemProperty)
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (IsLoaded && StepListDataGrid.SelectedItem is { } selected) StepListDataGrid.ScrollIntoView(selected);
            }, DispatcherPriority.Loaded);
            return;
        }
        if (IsR24Docked && sender == StepListDataGrid && args is DataTransferEventArgs { TargetObject: TextBlock text, Property: var property } && property == TextBlock.TextProperty)
        {
            string display = AddBrowserHyphenBreaks(text.Text);
            if (display != text.Text)
            {
                text.SetCurrentValue(TextBlock.TextProperty, display);
            }
        }
        QueueColumnRefresh(measureText: true);
    }

    private void OnProcessTableSelectionUpdated(object sender, DataTransferEventArgs args)
    {
        if (args.Property == TagProperty && sender is Button { Tag: true } row) RevealProcessTableRow(row);
    }

    // spec5:1024 R5A3 우클릭 [복제]: 우클릭한 DataGrid 행의 스텝을 기준으로 한다. 메뉴가 닫힌 뒤 Click이 오므로 열릴 때 저장한다.
    private void OnStepMenuOpened(object sender, RoutedEventArgs args)
    {
        if (sender is not ContextMenu menu || menu.Items[0] is not MenuItem item) return;
        // 메뉴가 열린 뒤엔 마우스 아래가 메뉴 창일 수 있어 표에서 직접 찾는다.
        DependencyObject? node = menu.PlacementTarget is UIElement grid ? grid.InputHitTest(System.Windows.Input.Mouse.GetPosition(grid)) as DependencyObject : null;
        while (node is not null and not DataGridRow) node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
        item.CommandParameter = (node as DataGridRow)?.Item;
    }

    private void OnProcessTableRowLoaded(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: true } row) RevealProcessTableRow(row);
    }

    private void RevealProcessTableRow(FrameworkElement row)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (!row.IsLoaded || row.Tag is not true || !AllUnitsTableViewport.IsVisible) return;
            AllUnitsTableViewport.UpdateLayout();
            Rect bounds = row.TransformToAncestor(AllUnitsTableViewport).TransformBounds(new Rect(row.RenderSize));
            double offset = AllUnitsTableViewport.VerticalOffset;
            if (bounds.Top < 0 || bounds.Height > AllUnitsTableViewport.ViewportHeight) offset += bounds.Top;
            else if (bounds.Bottom > AllUnitsTableViewport.ViewportHeight) offset += bounds.Bottom - AllUnitsTableViewport.ViewportHeight;
            AllUnitsTableViewport.ScrollToVerticalOffset(Math.Clamp(offset, 0, AllUnitsTableViewport.ScrollableHeight));
        }, DispatcherPriority.ContextIdle);
    }

    private static string AddBrowserHyphenBreaks(string text) => Regex.Replace(text, @"(?<=[\p{L}\p{N}])-(?=[\p{L}\p{N}])", "-\u200B");

    private void OnStepListLayoutUpdated(object? sender, EventArgs args)
    {
        if (IsR24Docked && Math.Abs((_stepListScrollViewer?.ViewportWidth ?? StepListDataGrid.ActualWidth) - _columnViewportWidth) > 0.1) QueueColumnRefresh(measureText: false);
    }

    private void QueueColumnRefresh(bool measureText)
    {
        _columnTextChanged |= measureText;
        if (!IsR24Docked || !IsLoaded || _columnRefreshQueued) return;
        _columnRefreshQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            _columnRefreshQueued = false;
            if (!IsR24Docked || !IsLoaded) return;
            UpdateContentColumnWidths();
        }));
    }

    private void UpdateContentColumnWidths()
    {
        _columnViewportWidth = _stepListScrollViewer?.ViewportWidth ?? StepListDataGrid.ActualWidth;
        if (_columnViewportWidth <= 0) return;
        if (_columnTextChanged)
        {
            _columnTextChanged = false;
            string[] paths = ["DisplayName", "StepListActionText", "StepListTargetText", "StepListParameterText", "StepListNextText"];
            var headers = VisualChildren(StepListDataGrid).OfType<DataGridColumnHeader>().Where(header => header.Column is not null).ToDictionary(header => header.Column.DisplayIndex);
            using var formatter = TextFormatter.Create();
            double pixelsPerDip = VisualTreeHelper.GetDpi(StepListDataGrid).PixelsPerDip;
            for (int index = 0; index < paths.Length; index++)
            {
                var header = headers.GetValueOrDefault(index + 1);
                string caption = header is null ? StepListDataGrid.Columns[index + 1].Header?.ToString() ?? "" : string.Concat(VisualChildren(header).OfType<TextBlock>().Where(text => text.IsVisible).Select(text => text.Text));
                var headingProperties = new ColumnRunProperties(new Typeface(StepListDataGrid.FontFamily, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), 12);
                var bodyProperties = new ColumnRunProperties(new Typeface(StepListDataGrid.FontFamily, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), index == 4 ? 11.5 : 12);
                var widths = MeasureColumnText(caption, headingProperties);
                if (index == 0 && headers.TryGetValue(0, out var orderHeader))
                {
                    string orderCaption = string.Concat(VisualChildren(orderHeader).OfType<TextBlock>().Where(text => text.IsVisible).Select(text => text.Text));
                    var orderWidths = MeasureColumnText(orderCaption, headingProperties);
                    _orderColumnWidths = (orderWidths.Minimum + 16, orderWidths.Preferred + 16);
                }
                foreach (var item in StepListDataGrid.Items)
                {
                    string value = TypeDescriptor.GetProperties(item)[paths[index]]?.GetValue(item)?.ToString() ?? "";
                    var measured = MeasureColumnText(value, bodyProperties);
                    widths = (Math.Max(widths.Minimum, measured.Minimum), Math.Max(widths.Preferred, measured.Preferred));
                }
                _contentColumnWidths[index] = (widths.Minimum + 16, widths.Preferred + 16);

                (double Minimum, double Preferred) MeasureColumnText(string value, ColumnRunProperties properties)
                {
                    double minimum = 0, preferred = 0;
                    foreach (string line in value.Replace("\r", "").Split('\n'))
                    {
                        var measured = formatter.FormatMinMaxParagraphWidth(new ColumnTextSource(line, properties) { PixelsPerDip = pixelsPerDip }, 0, new ColumnParagraphProperties(properties, StepListDataGrid.FlowDirection));
                        // Browser normal wrapping permits a break after the hyphen in IDs such as AX-01. Keep display/binding text intact.
                        string minimumText = AddBrowserHyphenBreaks(line);
                        var minimumWidth = minimumText != line ? formatter.FormatMinMaxParagraphWidth(new ColumnTextSource(minimumText, properties) { PixelsPerDip = pixelsPerDip }, 0, new ColumnParagraphProperties(properties, StepListDataGrid.FlowDirection)).MinWidth : measured.MinWidth;
                        minimum = Math.Max(minimum, minimumWidth);
                        preferred = Math.Max(preferred, measured.MaxWidth);
                    }
                    return (minimum, preferred);
                }
            }
        }
        bool empty = !StepListDataGrid.HasItems;
        double available = Math.Max(0, _columnViewportWidth - (empty ? 170 : 200));
        double minimumTotal = _contentColumnWidths.Sum(width => width.Minimum) + (empty ? _orderColumnWidths.Minimum : 0);
        double preferredTotal = _contentColumnWidths.Sum(width => width.Preferred) + (empty ? _orderColumnWidths.Preferred : 0);
        StepListDataGrid.Columns[0].MinWidth = empty ? _orderColumnWidths.Minimum : 0;
        StepListDataGrid.Columns[0].Width = new DataGridLength(empty ? ContentWidth(_orderColumnWidths) : 30);
        for (int index = 0; index < _contentColumnWidths.Length; index++)
        {
            var content = _contentColumnWidths[index];
            StepListDataGrid.Columns[index + 1].MinWidth = content.Minimum;
            StepListDataGrid.Columns[index + 1].Width = new DataGridLength(ContentWidth(content));
        }

        double ContentWidth((double Minimum, double Preferred) content) => available >= preferredTotal ? content.Preferred * available / preferredTotal
            : content.Minimum + (content.Preferred - content.Minimum) * Math.Max(0, available - minimumTotal) / Math.Max(1, preferredTotal - minimumTotal);
    }

    private static IEnumerable<DependencyObject> VisualChildren(DependencyObject root)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (var descendant in VisualChildren(child)) yield return descendant;
        }
    }

    // TextFormatter requires these native property adapters to measure Unicode wrapping without a custom word-break policy.
    private sealed class ColumnRunProperties(Typeface typeface, double fontSize) : TextRunProperties
    {
        public override Typeface Typeface => typeface;
        public override double FontRenderingEmSize => fontSize;
        public override double FontHintingEmSize => fontSize;
        public override TextDecorationCollection TextDecorations => null!;
        public override Brush ForegroundBrush => Brushes.Black;
        public override Brush BackgroundBrush => null!;
        public override CultureInfo CultureInfo => CultureInfo.CurrentCulture;
        public override TextEffectCollection TextEffects => null!;
    }

    private sealed class ColumnParagraphProperties(ColumnRunProperties properties, FlowDirection flowDirection) : TextParagraphProperties
    {
        public override FlowDirection FlowDirection => flowDirection;
        public override TextAlignment TextAlignment => TextAlignment.Left;
        public override double LineHeight => 0;
        public override bool FirstLineInParagraph => true;
        public override TextRunProperties DefaultTextRunProperties => properties;
        public override TextWrapping TextWrapping => TextWrapping.Wrap;
        public override TextMarkerProperties TextMarkerProperties => null!;
        public override double Indent => 0;
    }

    private sealed class ColumnTextSource(string text, ColumnRunProperties properties) : TextSource
    {
        public override TextRun GetTextRun(int index) => index < text.Length ? new TextCharacters(text, index, text.Length - index, properties) : new TextEndOfParagraph(1);
        public override TextSpan<CultureSpecificCharacterBufferRange> GetPrecedingText(int limit) => new(limit, new(properties.CultureInfo, new CharacterBufferRange(text, 0, limit)));
        public override int GetTextEffectCharacterIndexFromTextSourceCharacterIndex(int index) => index;
    }

    private void OnProcessTableNumberFocus(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs args)
    {
        if (sender is TextBox { DataContext: SequenceStepEditorItem step } field)
            field.Tag = step.DefinitionSnapshot;
    }

    private void OnProcessTableNumberBlur(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs args)
    {
        if (sender is TextBox field) CommitProcessTableNumber(field);
    }

    private void OnProcessTableNumberKey(object sender, System.Windows.Input.KeyEventArgs args)
    {
        if (args.Key != System.Windows.Input.Key.Enter || sender is not TextBox field) return;
        CommitProcessTableNumber(field);
        args.Handled = true;
    }

    private void CommitProcessTableNumber(TextBox field)
    {
        if (DataContext is not SequenceEditorViewModel editor || field.DataContext is not SequenceStepEditorItem row
            || field.Tag is not string original || field.Text == row.TableNumber) return;
        var edit = new SequenceTableNumberEdit(row, original, field.Text);
        editor.CommitTableNumberCommand.Execute(edit);
        field.ToolTip = edit.Error;
        field.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
        field.Tag = edit.Snapshot;
    }

    private void OnProcessTableRouteClick(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: SequenceStepEditorItem step } button
            || DataContext is not SequenceEditorViewModel editor) return;
        var routes = SequenceFlowActions.TableRoutes(editor, step);
        if (routes.Length == 0) return;
        if (routes.Length == 1)
        {
            editor.OpenTableRouteCommand.Execute(routes[0]);
            return;
        }

        Common.WindowBoundPopupPlacement.Attach(ProcessRoutesPopup, button);
        ProcessRoutes.ItemsSource = routes;
        ProcessRoutesPopup.IsOpen = true;
    }

    private void OnRouteChosen(object sender, RoutedEventArgs e) => ProcessRoutesPopup.IsOpen = false;

    public SequenceEditorView()
    {
        InitializeComponent();
        Common.WindowBoundPopupPlacement.Attach(UnitSettingsPopup, UnitSettingsButton);
        Theme.OvlAnchoredPopup.Attach(ProcessRoutesPopup);
        ProcessRoutesPopup.Opened += (_, _) => Dispatcher.InvokeAsync(() =>
        {
            if (ProcessRoutesPopup.IsOpen)
                FindVisualChildren<Button>(ProcessRoutes).FirstOrDefault(option => option.IsEnabled)?.Focus();
        }, DispatcherPriority.Input);
        ProcessRoutesPopup.Closed += (_, _) => ProcessRoutes.ItemsSource = null;
        // 탭 머리(TabPanel)는 템플릿이 적용된 뒤에 생기므로 처음 보일 때 한 번 더 맞춘다.
        Loaded += (_, _) => ApplyDockedPart();
        StepViewTabs.Loaded += (_, _) => ApplyDockedPart();
    }
}

/// <summary>도킹 칸에서 <see cref="SequenceEditorView"/>가 맡는 부분. All은 예전처럼 흐름도 · 표 전환을 함께 보인다.</summary>
public enum SequenceEditorDockedPart { All, Flow, Table }
