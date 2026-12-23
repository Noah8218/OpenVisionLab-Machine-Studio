using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using OpenVisionLab.MachineStudio.Theme;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Inspector;

/// <summary>
/// 시안 v24 E11 · E12 · E21 · E22 · E28: 1. 장비 배치 장치 속성 열의 목차 · 칸 검색 · [기본 | 전체] · 입력 키 규칙 · 바닥 단추.
/// 흐름: 속성은 [배치]와 [설정] 묶음을 한 스크롤에 둔다. 목차는 그 묶음 머리를 맨 위로 옮기고, 칸 검색은 스크롤 안의 칸 이름에서 찾아
/// 접힌 묶음(Expander)을 편 뒤 그 칸으로 스크롤하고 200 ms 강조한다. 문제 목록 · 고치기 단추는 MainViewModel.EquipmentFieldRevealRequested로
/// 칸 ID를 보내고 여기서 <see cref="RevealField"/>로 보인다. 칸 값과 초안 · 적용 흐름은 바꾸지 않는다.
/// </summary>
public partial class RightToolRegionView
{
    // 이름 칸 키 → 배치 칸의 자동화 ID. 설정 칸은 템플릿이 AutomationId = 칸 Id를 붙인다.
    private static readonly Dictionary<string, string> PlacementAutomationIds = new(StringComparer.Ordinal)
    {
        ["x"] = "EquipmentCoordinateX", ["y"] = "EquipmentCoordinateY", ["installationHeight"] = "EquipmentCoordinateZ",
    };

    private readonly List<Expander> _expandedByAll = [];
    private readonly Dictionary<TextBox, string> _textAtFocus = [];
    private MainViewModel? _revealSource;
    private bool _fieldNavigationHooked;

    /// <summary>검색 결과 한 줄. Text는 칸 이름(숨은 칸이면 뒤에 표시).</summary>
    private sealed record FieldHit(string Text, FrameworkElement Label);

    private void HookFieldNavigation()
    {
        if (_fieldNavigationHooked) return;
        _fieldNavigationHooked = true;
        DataContextChanged += (_, e) =>
        {
            if (_revealSource is not null) _revealSource.EquipmentFieldRevealRequested -= OnEquipmentFieldRevealRequested;
            if (_revealSource is not null) _revealSource.PropertyChanged -= OnMainForDriveTab;
            _revealSource = e.NewValue as MainViewModel;
            if (_revealSource is not null) _revealSource.EquipmentFieldRevealRequested += OnEquipmentFieldRevealRequested;
            if (_revealSource is not null) _revealSource.PropertyChanged += OnMainForDriveTab;
        };
        if (DataContext is MainViewModel main) { _revealSource = main; main.EquipmentFieldRevealRequested += OnEquipmentFieldRevealRequested; main.PropertyChanged += OnMainForDriveTab; }
        DesignInspectorScrollViewer.AddHandler(Expander.ExpandedEvent, new RoutedEventHandler((_, _) => QueueHiddenFieldsRefresh()));
        DesignInspectorScrollViewer.AddHandler(Expander.CollapsedEvent, new RoutedEventHandler((_, _) => QueueHiddenFieldsRefresh()));
        DesignInspectorScrollViewer.PreviewKeyDown += OnInspectorPreviewKeyDown;
        DesignInspectorScrollViewer.AddHandler(Keyboard.GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler((_, e) =>
        {
            if (e.NewFocus is TextBox box && !ReferenceEquals(box, EquipmentFieldSearchBox)) _textAtFocus[box] = box.Text;
        }), true);
        // E21: 포커스 없는 칸은 휠로 값이 바뀌지 않는다(콤보는 닫혀 있으면 휠을 스크롤로 넘긴다).
        DesignInspectorScrollViewer.AddHandler(PreviewMouseWheelEvent, new MouseWheelEventHandler((_, e) =>
        {
            if (e.OriginalSource is DependencyObject source && FindAncestor<ComboBox>(source) is { IsDropDownOpen: false, IsKeyboardFocusWithin: false })
            {
                e.Handled = true;
                DesignInspectorScrollViewer.ScrollToVerticalOffset(DesignInspectorScrollViewer.VerticalOffset - e.Delta / 3.0);
            }
        }), true);
        DesignInspectorScrollViewer.LayoutUpdated += (_, _) => { if (_hiddenRefreshPending) RefreshHiddenFields(); };
    }

    private bool _hiddenRefreshPending = true;

    // 예전 [설정] 탭을 여는 다른 진입점(위치 티칭 등)이 IsEquipmentDriveTabOpen을 켜면, 단일 스크롤에서는 설정 묶음 머리로 옮긴다.
    private void OnMainForDriveTab(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsEquipmentDriveTabOpen) && sender is MainViewModel { IsEquipmentDriveTabOpen: true })
            Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => ScrollSectionToTop(R24EquipmentSettingsPanel));
    }

    private void QueueHiddenFieldsRefresh() => _hiddenRefreshPending = true;

    // ── E11 목차 ────────────────────────────────────────────────────────────────

    private void OnTocPlacementClick(object sender, RoutedEventArgs e) => ScrollToSectionAfterModeExit(R24EquipmentPlacementFields);

    private void OnTocSettingsClick(object sender, RoutedEventArgs e) => ScrollToSectionAfterModeExit(R24EquipmentSettingsPanel);

    private void OnTocIoClick(object sender, RoutedEventArgs e) => ScrollToSectionAfterModeExit(EquipmentIoChannelSection);

    private void ScrollToSectionAfterModeExit(FrameworkElement section)
    {
        // 단추에 묶인 예전 탭 명령([배치] = OpenEquipmentPropertiesCommand, [설정] = OpenEquipmentDriveTabCommand)이 Click 뒤에 실행되어
        // 수동 조작 모드를 닫고 스크롤 문맥이 바뀌므로, 그 다음(ContextIdle)에 묶음 머리로 옮긴다.
        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => ScrollSectionToTop(section));
    }

    /// <summary>묶음 머리가 스크롤 맨 위에 오게 한다. 묶음이 보이지 않으면(이 장치에 없는 묶음) 아무것도 하지 않는다.</summary>
    private void ScrollSectionToTop(FrameworkElement section)
    {
        if (!section.IsVisible || DesignInspectorScrollViewer.Content is not UIElement content) return;
        DesignInspectorScrollViewer.UpdateLayout();
        var top = section.TransformToAncestor(content).Transform(new Point(0, 0)).Y;
        DesignInspectorScrollViewer.ScrollToVerticalOffset(Math.Max(0, top - 4));
    }

    // ── E12 칸 검색 · [기본 | 전체] ────────────────────────────────────────────

    private void OnFieldSearchChanged(object sender, TextChangedEventArgs e)
    {
        var query = EquipmentFieldSearchBox.Text.Trim();
        EquipmentFieldSearchHint.Visibility = EquipmentFieldSearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (query.Length == 0) { EquipmentFieldSearchPopup.IsOpen = false; return; }
        var hits = CollectFieldLabels()
            .Where(hit => hit.Text.Contains(query, StringComparison.CurrentCultureIgnoreCase))
            .Take(12)
            .Select(hit => hit with { Text = IsHiddenByExpander(hit.Label) ? string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("V26A.SearchHidden"), hit.Text) : hit.Text })
            .ToList();
        EquipmentFieldSearchResults.ItemsSource = hits.Count > 0 ? hits : [new FieldHit(OpenVisionLanguageService.T("V26A.SearchNone"), EquipmentFieldSearchBox)];
        EquipmentFieldSearchPopup.IsOpen = true;
    }

    private void OnFieldSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Down && EquipmentFieldSearchPopup.IsOpen && EquipmentFieldSearchResults.Items.Count > 0)
        {
            EquipmentFieldSearchResults.SelectedIndex = 0;
            (EquipmentFieldSearchResults.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem)?.Focus();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && EquipmentFieldSearchResults.Items.Count > 0 && EquipmentFieldSearchResults.Items[0] is FieldHit first)
        {
            RevealHit(first);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && EquipmentFieldSearchBox.Text.Length > 0)
        {
            // E22: Esc는 가장 안쪽 하나만 — 검색 글이 있으면 그것만 지운다.
            EquipmentFieldSearchBox.Clear();
            e.Handled = true;
        }
    }

    private void OnFieldSearchResultClick(object sender, MouseButtonEventArgs e)
    {
        if (EquipmentFieldSearchResults.SelectedItem is FieldHit hit) RevealHit(hit);
    }

    private void OnFieldSearchResultKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && EquipmentFieldSearchResults.SelectedItem is FieldHit hit) { RevealHit(hit); e.Handled = true; }
        else if (e.Key == Key.Escape) { EquipmentFieldSearchPopup.IsOpen = false; EquipmentFieldSearchBox.Focus(); e.Handled = true; }
    }

    private void RevealHit(FieldHit hit)
    {
        EquipmentFieldSearchPopup.IsOpen = false;
        if (ReferenceEquals(hit.Label, EquipmentFieldSearchBox)) return;
        RevealElement(hit.Label, focusInput: true);
    }

    private void OnFieldScopeChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || DesignInspectorScrollViewer.Content is not DependencyObject content) return;
        if (EquipmentFieldsAll.IsChecked == true)
        {
            foreach (var expander in Descendants(content).OfType<Expander>().Where(expander => !expander.IsExpanded))
            {
                expander.IsExpanded = true;
                _expandedByAll.Add(expander);
            }
        }
        else
        {
            foreach (var expander in _expandedByAll) expander.IsExpanded = false;
            _expandedByAll.Clear();
        }
        QueueHiddenFieldsRefresh();
    }

    private void OnHiddenFieldsClick(object sender, MouseButtonEventArgs e) => EquipmentFieldsAll.IsChecked = true;

    /// <summary>[기본]일 때 접힌 묶음 안에 있는 칸 이름을 "숨은 칸 n개: 가 · 나 · 다…"로 보인다. 누르면 [전체].</summary>
    private void RefreshHiddenFields()
    {
        _hiddenRefreshPending = false;
        if (!IsLoaded || !DesignInspectorScrollViewer.IsVisible) { EquipmentHiddenFieldsText.Visibility = Visibility.Collapsed; return; }
        var hidden = CollectFieldLabels().Where(hit => IsHiddenByExpander(hit.Label)).Select(hit => hit.Text).Distinct(StringComparer.CurrentCulture).ToList();
        EquipmentTocIo.Visibility = EquipmentIoChannelSection.IsVisible ? Visibility.Visible : Visibility.Collapsed;
        if (hidden.Count == 0 || EquipmentFieldsAll.IsChecked == true) { EquipmentHiddenFieldsText.Visibility = Visibility.Collapsed; return; }
        var names = string.Join(" · ", hidden.Take(3)) + (hidden.Count > 3 ? " …" : string.Empty);
        var text = string.Format(CultureInfo.CurrentCulture, OpenVisionLanguageService.T("V26A.HiddenFields"), hidden.Count, names);
        if (EquipmentHiddenFieldsText.Text != text) EquipmentHiddenFieldsText.Text = text;
        EquipmentHiddenFieldsText.ToolTip = string.Join(" · ", hidden);
        EquipmentHiddenFieldsText.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// 스크롤 안 칸 이름 글자(local:InspectorFieldLabel.IsName="True"를 단 TextBlock)와 켜고 끄는 칸.
    /// 장치에 해당하지 않아 감춘 칸(접힌 묶음 밖의 Collapsed 조상)은 빼고, 접힌 묶음 안의 칸은 숨은 칸으로 넣는다.
    /// </summary>
    private List<FieldHit> CollectFieldLabels()
    {
        var hits = new List<FieldHit>();
        if (DesignInspectorScrollViewer.Content is not DependencyObject content) return hits;
        foreach (var element in Descendants(content))
        {
            string? text = element switch
            {
                TextBlock block when InspectorFieldLabel.GetIsName(block) && FindAncestor<TextBoxBase>(block) is null && FindAncestor<ComboBox>(block) is null => LabelText(block),
                CheckBox box when box.Content is string caption => caption,
                _ => null,
            };
            if (string.IsNullOrWhiteSpace(text) || text.Length > 40 || element is not FrameworkElement label) continue;
            if (!IsAvailable(label)) continue;
            hits.Add(new FieldHit(text.Trim(), label));
        }
        return hits;
    }

    // 이름 글의 괄호 설명은 한 줄로 묶으려고 줄 바꿈 없는 공백(U+00A0) · 줄 바꿈 없는 하이픈(U+2011)을 쓴다(EquipmentInspectorField.LabelUnitText).
    // 칸 검색은 보통 공백 · 하이픈으로 입력하므로 비교용 글에서는 원래 글자로 되돌린다.
    private static string LabelText(TextBlock block) => (block.Inlines.Count > 1
        ? string.Concat(block.Inlines.OfType<System.Windows.Documents.Run>().Select(run => run.Text)).Trim()
        : block.Text).Replace(' ', ' ').Replace('‑', '-');

    /// <summary>보이거나, 접힌 묶음 때문에만 가려진 칸이면 true. 그 밖의 Collapsed 조상(이 장치에 없는 칸)이 있으면 false.</summary>
    private bool IsAvailable(FrameworkElement element)
    {
        for (DependencyObject? node = element; node is not null && !ReferenceEquals(node, DesignInspectorScrollViewer); node = VisualTreeHelper.GetParent(node))
        {
            if (node is not UIElement ui || ui.Visibility == Visibility.Visible) continue;
            if (node is FrameworkElement { TemplatedParent: Expander }) continue; // 접힌 묶음의 내용 자리(ExpandSite)
            return false;
        }
        return true;
    }

    private bool IsHiddenByExpander(FrameworkElement element)
    {
        for (DependencyObject? node = element; node is not null && !ReferenceEquals(node, DesignInspectorScrollViewer); node = VisualTreeHelper.GetParent(node))
            if (node is Expander { IsExpanded: false }) return true;
        return false;
    }

    // ── 칸 보이기(검색 · 문제 목록 · 고치기 단추) ──────────────────────────────

    private void OnEquipmentFieldRevealRequested(object? sender, EquipmentFieldRevealEventArgs e) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => RevealField(e.FieldId));

    /// <summary>
    /// 칸 ID(설정 칸 Id 또는 배치 키)로 그 칸을 보이게 한다: 수동 조작 모드면 속성으로 돌아오고, 접힌 묶음을 펴고, 스크롤하고, 200 ms 강조하고, 입력에 초점을 둔다.
    /// 칸이 없으면(이 장치에 없는 칸) false.
    /// </summary>
    public bool RevealField(string fieldId)
    {
        if (string.IsNullOrEmpty(fieldId) || DesignInspectorScrollViewer.Content is not DependencyObject content) return false;
        if (DataContext is MainViewModel { IsEquipmentSinglePartCheckOpen: true } main && main.OpenEquipmentPropertiesCommand.CanExecute(null))
        {
            main.OpenEquipmentPropertiesCommand.Execute(null);
            UpdateLayout();
        }
        var automationId = PlacementAutomationIds.GetValueOrDefault(fieldId, fieldId);
        var input = Descendants(content).OfType<FrameworkElement>()
            .FirstOrDefault(element => element is TextBox or ComboBox or CheckBox && AutomationProperties.GetAutomationId(element) == automationId && IsAvailable(element));
        if (input is null) return false;
        RevealElement(input, focusInput: true);
        return true;
    }

    private void RevealElement(FrameworkElement element, bool focusInput)
    {
        for (DependencyObject? node = element; node is not null && !ReferenceEquals(node, DesignInspectorScrollViewer); node = VisualTreeHelper.GetParent(node))
            if (node is Expander { IsExpanded: false } expander) expander.IsExpanded = true;
        DesignInspectorScrollViewer.UpdateLayout();
        // 이름 글이면 같은 칸(부모 묶음)을, 입력이면 그 입력이 든 칸을 강조 대상으로 한다.
        var container = (element is TextBlock or CheckBox ? VisualTreeHelper.GetParent(element) : FindFieldContainer(element)) as FrameworkElement ?? element;
        if (DesignInspectorScrollViewer.Content is UIElement content && container.IsVisible)
        {
            var bounds = container.TransformToAncestor(content).TransformBounds(new Rect(container.RenderSize));
            var viewTop = DesignInspectorScrollViewer.VerticalOffset;
            var viewBottom = viewTop + DesignInspectorScrollViewer.ViewportHeight;
            if (bounds.Top < viewTop || bounds.Bottom > viewBottom) DesignInspectorScrollViewer.ScrollToVerticalOffset(Math.Max(0, bounds.Top - 24));
        }
        Flash(container);
        if (!focusInput) return;
        var input = element is TextBox or ComboBox ? element : Descendants(container).OfType<Control>().FirstOrDefault(control => control is TextBox or ComboBox && control.IsVisible);
        input?.Focus();
    }

    private static DependencyObject? FindFieldContainer(DependencyObject element)
    {
        // 설정 칸 템플릿의 맨 바깥 StackPanel(이름 · 입력 · 오류 · 도움말), 배치 칸은 입력을 감싼 첫 Panel.
        DependencyObject? last = null;
        for (var node = VisualTreeHelper.GetParent(element); node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is ContentPresenter { TemplatedParent: ContentControl }) return last ?? node;
            if (node is StackPanel or Grid) { last = node; if (node is StackPanel) return node; }
        }
        return last;
    }

    // Keep the field's local brush, binding and theme resource intact, even on repeated navigation.
    private static void Flash(FrameworkElement target)
    {
        var highlight = new BooleanAnimationUsingKeyFrames
        {
            Duration = TimeSpan.FromMilliseconds(900),
            FillBehavior = FillBehavior.Stop
        };
        highlight.KeyFrames.Add(new DiscreteBooleanKeyFrame(true, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        target.BeginAnimation(OvlPulse.IsTargetProperty, highlight);
    }

    // ── E21 · E22 입력 키 규칙 ──────────────────────────────────────────────────

    private void OnInspectorPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is not TextBox box || box.AcceptsReturn || FindAncestor<ComboBox>(box) is not null) return;
        // The teaching table owns Enter navigation, Esc and the active row's review shortcut.
        if (FindAncestor<ItemsControl>(box)?.DataContext is OpenVisionLab.MachineStudio.Extensibility.IStudioAxisTeachingEditor) return;
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Control &&
            box.DataContext is LayoutComponentEditorViewModel editor && ReferenceEquals(editor, EquipmentPlacementApplyButton.DataContext))
        {
            e.Handled = true;
            if (e.IsRepeat || box.IsReadOnly || !EquipmentPlacementApplyButton.IsVisible || !EquipmentPlacementApplyButton.IsEnabled) return;
            box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            if (editor.HasPendingInspectorDraft && editor.ApplyEquipmentPlacementDraftCommand.CanExecute(null))
            {
                editor.ApplyEquipmentPlacementDraftCommand.Execute(null);
                if (box.IsKeyboardFocusWithin && !editor.HasPendingInspectorDraft) _textAtFocus[box] = box.Text;
                FocusFirstInvalidField();
            }
            return;
        }
        if (e.Key == Key.Enter)
        {
            // E21: Enter는 그 칸의 초안을 확정할 뿐 다음 칸으로 넘어가거나 적용하지 않는다.
            box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            _textAtFocus[box] = box.Text;
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && _textAtFocus.TryGetValue(box, out var original) && box.Text != original)
        {
            // E22: Esc는 가장 안쪽 하나만 — 입력 중인 칸을 들어올 때 값으로 되돌린다(열린 선택 목록은 콤보가 먼저 닫는다).
            box.SetCurrentValue(TextBox.TextProperty, original);
            box.CaretIndex = box.Text.Length;
            box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
            e.Handled = true;
        }
    }

    /// <summary>E21: [변경 적용]이 칸 오류로 막히면 첫 잘못된 칸으로 초점을 옮긴다(명령은 Click 뒤에 실행되므로 한 박자 뒤에 본다).</summary>
    private void OnApplyInspectorClick(object sender, RoutedEventArgs e) => FocusFirstInvalidField();

    private void FocusFirstInvalidField() => Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
    {
        if (DataContext is not MainViewModel { Layout.SelectedComponentEditor: { } editor } || !(editor.HasPlacementValidationErrors || editor.HasSettingsValidationErrors)) return;
        if (DesignInspectorScrollViewer.Content is not DependencyObject content) return;
        var invalid = Descendants(content).OfType<TextBox>().FirstOrDefault(box => (box.Tag is true or string { Length: > 0 }) && IsAvailable(box));
        if (invalid is not null) RevealElement(invalid, focusInput: true);
    });

    // ── 도우미 ──────────────────────────────────────────────────────────────────

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            yield return node;
            var count = VisualTreeHelper.GetChildrenCount(node);
            for (var index = count - 1; index >= 0; index--) stack.Push(VisualTreeHelper.GetChild(node, index));
        }
    }

    private static T? FindAncestor<T>(DependencyObject node) where T : DependencyObject
    {
        for (var current = VisualTreeHelper.GetParent(node); current is not null; current = VisualTreeHelper.GetParent(current))
            if (current is T match) return match;
        return null;
    }
}

/// <summary>
/// 역할: 속성 열의 칸 이름 글(TextBlock)에 다는 표지. 칸 검색(RightToolRegionView.CollectFieldLabels)이 이 표지가 있는 글을 칸 이름으로 찾는다.
/// 예전에는 이름 글의 붓 객체(EquipmentInspector.Muted)로 찾았다. TC-4b(2026-12-05)에서 이름 글이 시안대로 본문 색(Ovl.text)이 되면서 색과 검색 대상을 떼었다.
/// 설명 · 안내 글에는 달지 않는다(검색 결과에 섞이지 않게).
/// 모듈 화면도 같은 표지를 달 수 있도록 표지 자체는 확장 계약(StudioFieldLabel)에 있고, 이 형식은 셸 XAML의 기존 이름을 유지한다.
/// </summary>
public static class InspectorFieldLabel
{
    // AddOwner: 셸 스타일의 Setter(Property="local:InspectorFieldLabel.IsName")가 이 형식 이름으로 속성을 찾으므로 같은 속성을 이 형식에도 등록한다.
    public static readonly DependencyProperty IsNameProperty = OpenVisionLab.MachineStudio.Extensibility.StudioFieldLabel.IsNameProperty.AddOwner(typeof(InspectorFieldLabel));

    public static bool GetIsName(DependencyObject element) => (bool)element.GetValue(IsNameProperty);
    public static void SetIsName(DependencyObject element, bool value) => element.SetValue(IsNameProperty, value);
}
