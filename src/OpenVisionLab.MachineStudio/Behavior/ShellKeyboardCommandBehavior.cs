using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using Microsoft.Xaml.Behaviors;
using OpenVisionLab.MachineStudio.Theme;
using OpenVisionLab.MachineStudio.View.Sequence;

namespace OpenVisionLab.MachineStudio.Behavior;

public sealed class ShellKeyboardCommandBehavior : Behavior<Window>
{
    private ViewModel.SelectionNavigationHistory? _selectionHistory;

    public static readonly DependencyProperty ToggleSimulationPauseCommandProperty =
        DependencyProperty.Register(nameof(ToggleSimulationPauseCommand), typeof(ICommand), typeof(ShellKeyboardCommandBehavior));

    public ICommand? ToggleSimulationPauseCommand
    {
        get => (ICommand?)GetValue(ToggleSimulationPauseCommandProperty);
        set => SetValue(ToggleSimulationPauseCommandProperty, value);
    }

    public static readonly DependencyProperty DeleteCommandProperty =
        DependencyProperty.Register(
            nameof(DeleteCommand),
            typeof(ICommand),
            typeof(ShellKeyboardCommandBehavior),
            new PropertyMetadata(null));

    public static readonly DependencyProperty DuplicateCommandProperty =
        DependencyProperty.Register(
            nameof(DuplicateCommand),
            typeof(ICommand),
            typeof(ShellKeyboardCommandBehavior),
            new PropertyMetadata(null));

    public static readonly DependencyProperty SaveCommandProperty =
        DependencyProperty.Register(
            nameof(SaveCommand),
            typeof(ICommand),
            typeof(ShellKeyboardCommandBehavior),
            new PropertyMetadata(null));

    public static readonly DependencyProperty SaveAsCommandProperty =
        DependencyProperty.Register(
            nameof(SaveAsCommand),
            typeof(ICommand),
            typeof(ShellKeyboardCommandBehavior),
            new PropertyMetadata(null));

    public static readonly DependencyProperty IsModalOverlayOpenProperty = DependencyProperty.Register(
        nameof(IsModalOverlayOpen), typeof(bool), typeof(ShellKeyboardCommandBehavior), new PropertyMetadata(false));

    public static readonly DependencyProperty CloseOverlayCommandProperty = DependencyProperty.Register(
        nameof(CloseOverlayCommand), typeof(ICommand), typeof(ShellKeyboardCommandBehavior), new PropertyMetadata(null));

    public bool IsModalOverlayOpen
    {
        get => (bool)GetValue(IsModalOverlayOpenProperty);
        set => SetValue(IsModalOverlayOpenProperty, value);
    }

    public ICommand? CloseOverlayCommand
    {
        get => (ICommand?)GetValue(CloseOverlayCommandProperty);
        set => SetValue(CloseOverlayCommandProperty, value);
    }

    public ICommand? DeleteCommand
    {
        get => (ICommand?)GetValue(DeleteCommandProperty);
        set => SetValue(DeleteCommandProperty, value);
    }

    public ICommand? DuplicateCommand
    {
        get => (ICommand?)GetValue(DuplicateCommandProperty);
        set => SetValue(DuplicateCommandProperty, value);
    }

    public ICommand? SaveCommand
    {
        get => (ICommand?)GetValue(SaveCommandProperty);
        set => SetValue(SaveCommandProperty, value);
    }

    public ICommand? SaveAsCommand
    {
        get => (ICommand?)GetValue(SaveAsCommandProperty);
        set => SetValue(SaveAsCommandProperty, value);
    }

    protected override void OnAttached()
    {
        base.OnAttached();
        AssociatedObject.PreviewKeyDown += OnPreviewKeyDown;
        AssociatedObject.KeyDown += OnKeyDown;
        AssociatedObject.DataContextChanged += OnDataContextChanged;
        AssociatedObject.Closed += OnWindowClosed;
        SetSelectionHistory(AssociatedObject.DataContext);
    }

    protected override void OnDetaching()
    {
        AssociatedObject.PreviewKeyDown -= OnPreviewKeyDown;
        AssociatedObject.KeyDown -= OnKeyDown;
        AssociatedObject.DataContextChanged -= OnDataContextChanged;
        AssociatedObject.Closed -= OnWindowClosed;
        SetSelectionHistory(null);
        base.OnDetaching();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e) => SetSelectionHistory(e.NewValue);

    private void OnWindowClosed(object? sender, EventArgs e) => SetSelectionHistory(null);

    private void SetSelectionHistory(object? dataContext)
    {
        _selectionHistory?.Dispose();
        _selectionHistory = dataContext is ViewModel.MainViewModel main
            ? new ViewModel.SelectionNavigationHistory(main, AssociatedObject.Dispatcher) : null;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled)
        {
            return;
        }

        // Dismiss contextual help before Escape can clear a selection or prompt about a draft.
        if (e.Key == Key.Escape && ContextHelpBehavior.Dismiss(AssociatedObject))
        {
            e.Handled = true;
            return;
        }

        if (AssociatedObject.DataContext is ViewModel.MainViewModel appearanceOwner
            && TryHandleAppearanceShortcut(appearanceOwner, e, Keyboard.Modifiers)) return;

        if (AssociatedObject.DataContext is ViewModel.MainViewModel { RecipeGallery: { IsOpen: true } gallery })
        {
            if (e.Key == Key.Escape)
            {
                var close = gallery.CloseCommand;
                if (close.CanExecute(null)) close.Execute(null);
                e.Handled = true;
            }
            else if (ShouldSuppressGalleryShortcut(e.Key, Keyboard.Modifiers, IsTextEditingFocus())) e.Handled = true;
            return;
        }

        var direction = SelectionHistoryDirection(e.Key == Key.System ? e.SystemKey : e.Key, Keyboard.Modifiers);
        if (direction != 0 && _selectionHistory is { } history && AssociatedObject.DataContext is ViewModel.MainViewModel { IsStartupChoiceVisible: false } historyOwner)
        {
            e.Handled = true;
            if (!e.IsRepeat && Mouse.Captured is null)
            {
                if (OwnsSelectionHistoryInput(Keyboard.FocusedElement) || OwnsSelectionHistoryInput(e.OriginalSource))
                    historyOwner.ShowToast(OpenVisionLanguageService.T("SelectionHistory.Input"));
                else history.TryNavigate(direction);
            }
            return;
        }

        if (IsModalOverlayOpen)
        {
            if (e.Key == Key.Escape)
            {
                for (var current = Keyboard.FocusedElement as DependencyObject; current is not null; current = GetParent(current))
                    if (current is ComboBox { IsDropDownOpen: true }
                        || current is ComboBoxItem item && ItemsControl.ItemsControlFromItemContainer(item) is ComboBox { IsDropDownOpen: true }) return;
                if (CloseOverlayCommand?.CanExecute(null) == true) CloseOverlayCommand.Execute(null);
                e.Handled = true;
            }
            else if (ShouldSuppressModalShortcut(e.Key, Keyboard.Modifiers, IsTextEditingFocus())) e.Handled = true;
            return;
        }

        if (e.Key == Key.F8 && Keyboard.Modifiers == ModifierKeys.None &&
            AssociatedObject.DataContext is ViewModel.MainViewModel { RuntimeAlarmBand: { IsVisible: true, CanGoToCause: true } alarm })
        {
            if (IsTextEditingFocus() || IsTextEditingElement(e.OriginalSource) || IsEscapeOwnedByFocusedControl(Keyboard.FocusedElement)) return;
            if (alarm.GoToCauseCommand.CanExecute(null))
            {
                e.Handled = true;
                if (!e.IsRepeat && Mouse.Captured is null) alarm.GoToCauseCommand.Execute(null);
            }
            return;
        }

        if (e.Key == Key.F6 && Keyboard.Modifiers == ModifierKeys.None)
        {
            var window = AssociatedObject;
            var focused = Keyboard.FocusedElement;
            if (e.IsRepeat || IsTextEditingFocus() || IsTextEditingElement(e.OriginalSource)) return;

            bool FocusIsCurrent() => ReferenceEquals(window, AssociatedObject)
                && !IsModalOverlayOpen && ReferenceEquals(focused, Keyboard.FocusedElement)
                && (focused is not DependencyObject element || ReferenceEquals(Window.GetWindow(element), window));
            Func<bool> inputIsCurrent = FocusIsCurrent;
            if (ToggleSimulationPauseCommand?.CanExecute(inputIsCurrent) == true)
            {
                e.Handled = true;
                ToggleSimulationPauseCommand.Execute(inputIsCurrent);
            }
            return;
        }

        var saveCommand = ResolveSaveCommand(e.Key, Keyboard.Modifiers, SaveCommand, SaveAsCommand);
        if (saveCommand?.CanExecute(null) == true)
        {
            CommitFocusedNumberBoxEdit();
            saveCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (IsTextEditingFocus())
        {
            // Ctrl+G · Ctrl+Shift+G는 ShellWindow KeyBinding(배치 그룹)이라 입력 칸에서는 먼저 막는다.
            if (e.Key == Key.G && (Keyboard.Modifiers & ModifierKeys.Control) != 0) e.Handled = true;
            // R5ZK8: 입력 칸의 Ctrl+A · C · V · Z · Y는 그 칸이 처리한다. 칸이 할 수 없는 상태(선택 없음 · 붙여넣을 글자 없음)에서
            // 창 단위 KeyBinding(레이아웃 복사 · 붙여넣기 · 실행 취소)으로 새지 않게, 칸에서 직접 실행하고 여기서 끝낸다.
            if (ResolveTextEditCommand(e.Key, Keyboard.Modifiers) is { } textCommand && Keyboard.FocusedElement is IInputElement focused)
            {
                if (textCommand.CanExecute(null, focused)) textCommand.Execute(null, focused);
                e.Handled = true;
            }
            return;
        }

        if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift)
            && AssociatedObject.DataContext is ViewModel.MainViewModel owner
            && TryExecuteUserShortcut(owner, e.Key, e.IsRepeat, Keyboard.FocusedElement, e.OriginalSource))
        {
            e.Handled = true;
            return;
        }

        if (AssociatedObject.DataContext is ViewModel.MainViewModel { Navigation.IsProcessWorkspace: true } main)
        {
            var editor = main.SequenceEditor;
            var modifiers = Keyboard.Modifiers;
            if (editor.SelectedStep is { } selected && !IsEscapeOwnedByFocusedControl(Keyboard.FocusedElement))
            {
                if (e.Key == Key.F2 && modifiers == ModifierKeys.None)
                {
                    if (!e.IsRepeat) OpenVisionLab.Machine.Extensibility.MachineModules.Current.Get<ISequenceEditingShellModule>()?.ShowStepProperties(AssociatedObject, editor, selected, focusName: true);
                    e.Handled = true;
                    return;
                }
                if ((e.Key == Key.Apps && modifiers == ModifierKeys.None || e.Key == Key.F10 && modifiers == ModifierKeys.Shift)
                    && OpenVisionLab.Machine.Extensibility.MachineModules.Current.Get<ISequenceEditingShellModule>()?.OpenStepMenu(AssociatedObject, selected) == true)
                {
                    e.Handled = true;
                    return;
                }
            }
            if (e.Key == Key.A && modifiers == ModifierKeys.Control)
            {
                if (!e.IsRepeat && !IsEscapeOwnedByFocusedControl(Keyboard.FocusedElement)) editor.SelectAllSteps();
                e.Handled = true;
                return;
            }
            var sequenceCommand = (e.Key, Keyboard.Modifiers) switch
            {
                (Key.C, ModifierKeys.Control) => editor.CopyStepCommand,
                (Key.V, ModifierKeys.Control) => main.PasteStepMenuCommand,
                (Key.Delete, ModifierKeys.None) => editor.DeleteSelectionCommand,
                _ => null
            };
            if (sequenceCommand is not null)
            {
                if (!e.IsRepeat && sequenceCommand.CanExecute(null)) sequenceCommand.Execute(null);
                e.Handled = true;
                return;
            }
        }

        // "?" = Shift+/ : 입력란 · 대화상자 밖에서 용어집 탭으로 연다. 도움말 모듈이 없으면 키를 가로채지 않는다.
        if (e.Key == Key.OemQuestion && Keyboard.Modifiers == ModifierKeys.Shift
            && AssociatedObject.DataContext is ViewModel.MainViewModel { OpenGlossaryTabCommand: { } glossary })
        {
            if (glossary.CanExecute(null)) glossary.Execute(null);
            e.Handled = true;
            return;
        }

        // 편집 뷰 1단계(장비 배치): F = 선택 장치에 맞춤(선택 없으면 전체 맞춤), V · M = 옛 단축키라 아무 동작 없이 삼킨다. 입력란 · 모달은 위에서 이미 걸러졌다.
        // 목록 · 콤보 상자 포커스에서는 F · V · M이 첫 글자 이동(typeahead)이라 삼키지도 맞추지도 않는다. 편집 불가 ComboBox는 IsTextEditingFocus가 못 걸러 여기서 따로 본다.
        var equipmentWorkspace = OpenVisionLab.MachineStudio.View.Shell.ShellWindow.GetIsEquipmentWorkspace(AssociatedObject);
        var typeahead = IsTypeaheadFocus(Keyboard.FocusedElement);
        if (!typeahead && ShouldSwallowLegacyKey(e.Key, Keyboard.Modifiers, equipmentWorkspace, textEditing: false))
        {
            e.Handled = true;
            return;
        }
        // 장면은 ShellWindow.xaml 창 이름 범위(템플릿 밖)에 선언돼 FindName으로 찾는다. 못 찾으면 e.Handled를 하지 않는다.
        if (!typeahead && ShouldFitScene(e.Key, Keyboard.Modifiers, equipmentWorkspace, textEditing: false)
            && AssociatedObject.FindName("SceneDocumentView") is OpenVisionLab.MachineStudio.View.Scene.SceneDocumentView sceneDocument
            && sceneDocument.FitSelectionOrAll())
        {
            e.Handled = true;
            return;
        }

        // 미니맵 안에서는 Home과 Esc가 각각 전체 라인과 닫기다.
        if (equipmentWorkspace && e.Key is Key.Home or Key.Escape
            && AssociatedObject.FindName("SceneDocumentView") is View.Scene.SceneDocumentView { LineMapPanel.IsKeyboardFocusWithin: true }) return;

        // spec5:652 Esc = 신호 목록 닫기 → 고르기 취소 → 끌기 · 회전 취소 → 선택 해제. 뷰포트에 포커스가 없어도 동작하도록 창에서 받는다.
        if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None
            && AssociatedObject.DataContext is OpenVisionLab.MachineStudio.ViewModel.MainViewModel
                { Navigation: { IsSimulationOverviewWorkspace: true, IsSceneFullscreen: true, IsModalOverlayOpen: false } navigation }
            && !IsEscapeOwnedByFocusedControl(Keyboard.FocusedElement))
        {
            navigation.IsSceneFullscreen = false;
            e.Handled = true;
            return;
        }
        // 입력란(위에서 걸러짐) · 셀렉트 · 메뉴 위에서는 그 컨트롤의 Esc에 양보하고, 장면 전체화면은 SceneDocumentView가 먼저 닫도록 둔다.
        if (ShouldHandleSceneEscape(e.Key, Keyboard.Modifiers, equipmentWorkspace, textEditing: false, IsEscapeOwnedByFocusedControl(Keyboard.FocusedElement))
            && AssociatedObject.FindName("SceneDocumentView") is OpenVisionLab.MachineStudio.View.Scene.SceneDocumentView escDocument
            && escDocument.DataContext is not OpenVisionLab.MachineStudio.ViewModel.MainViewModel { Navigation.IsSceneFullscreen: true }
            && (escDocument.FindName("Scene3DPreviewViewport") is OpenVisionLab.MachineStudio.View.Scene.MachineScene3DViewport { IsVisible: true } escPreview
                ? escPreview.TryHandleEscape()
                : escDocument.FindName("SceneViewport") is OpenVisionLab.MachineStudio.View.Scene.MachineSceneViewport escViewport && escViewport.TryHandleEscape()))
        {
            e.Handled = true;
            return;
        }

        // spec5:650 Home = 기본 보기. 뷰포트에 포커스가 없어도 동작하도록 창에서 받아 켜진 뷰포트(3D 미리보기가 보이면 3D, 아니면 2D)의 카메라를 초기화한다.
        if (!typeahead && ShouldResetSceneView(e.Key, Keyboard.Modifiers, equipmentWorkspace, textEditing: false)
            && AssociatedObject.FindName("SceneDocumentView") is OpenVisionLab.MachineStudio.View.Scene.SceneDocumentView homeDocument
            && homeDocument.IsVisible)
        {
            homeDocument.ResetEquipmentView();
            e.Handled = true;
            return;
        }

        var command = (e.Key, Keyboard.Modifiers) switch
        {
            (Key.Delete, ModifierKeys.None) => DeleteCommand,
            (Key.D, ModifierKeys.Control) => DuplicateCommand,
            _ => null
        };

        if (command?.CanExecute(null) != true)
        {
            return;
        }

        // spec5:675 Ctrl+D를 누르고 있어 반복되는 입력은 복제하지 않는다(실행은 처음 한 번). 반복 입력도 삼켜 다른 처리기로 새지 않게 한다.
        if (IsRepeatedDuplicate(e.Key, Keyboard.Modifiers, e.IsRepeat))
        {
            e.Handled = true;
            return;
        }

        command.Execute(null);
        e.Handled = true;
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        // Give graph pan, inline forms, and native menus the first opportunity to consume Escape.
        if (e.Key != Key.Escape || Keyboard.Modifiers != ModifierKeys.None || IsModalOverlayOpen
            || IsTextEditingFocus() || IsEscapeOwnedByFocusedControl(Keyboard.FocusedElement)
            || AssociatedObject.DataContext is not ViewModel.MainViewModel { Navigation.IsProcessWorkspace: true } main) return;

        var cancelRoute = main.SequenceEditor.CancelRouteDestinationSelectionCommand;
        if (cancelRoute.CanExecute(null))
        {
            cancelRoute.Execute(null);
            e.Handled = true;
            return;
        }

        e.Handled = main.SequenceEditor.ClearMultiSelection();
    }

    private static bool TryHandleAppearanceShortcut(ViewModel.MainViewModel main, KeyEventArgs e, ModifierKeys modifiers)
    {
        if (modifiers != (ModifierKeys.Control | ModifierKeys.Shift) || e.Key is not (Key.D or Key.L)) return false;

        var command = e.Key == Key.D ? main.SetThemeModeCommand : main.Navigation.ToggleLanguageCommand;
        var parameter = e.Key == Key.D ? (OvlTheme.Applied == OvlThemeMode.Dark ? "Light" : "Dark") : null;
        if (!e.IsRepeat && command.CanExecute(parameter)) command.Execute(parameter);
        e.Handled = true;
        return true;
    }

    internal static bool TryExecuteUserShortcut(ViewModel.MainViewModel main, Key key, bool repeat, object? focus, object? source)
    {
        if (repeat || Mouse.Captured is not null || main.IsStartupChoiceVisible || main.IsEditLockedByRun
            || main.Navigation.IsCommandPaletteOpen || main.Navigation.IsModalOverlayOpen || main.RecipeGallery?.IsOpen == true
            || OwnsSelectionHistoryInput(focus) || OwnsSelectionHistoryInput(source)
            || main.UserShortcuts.Resolve(key) is not { } command || !command.CanExecute(null)) return false;
        command.Execute(null);
        return true;
    }

    internal static int SelectionHistoryDirection(Key key, ModifierKeys modifiers) => modifiers != ModifierKeys.Alt ? 0
        : key == Key.Left ? -1 : key == Key.Right ? 1 : 0;

    internal static bool OwnsSelectionHistoryInput(object? focused) =>
        IsTextEditingElement(focused) || IsEscapeOwnedByFocusedControl(focused);

    internal static RoutedCommand? ResolveTextEditCommand(Key key, ModifierKeys modifiers) => (key, modifiers) switch
    {
        (Key.A, ModifierKeys.Control) => ApplicationCommands.SelectAll,
        (Key.C, ModifierKeys.Control) => ApplicationCommands.Copy,
        (Key.V, ModifierKeys.Control) => ApplicationCommands.Paste,
        (Key.Z, ModifierKeys.Control) => ApplicationCommands.Undo,
        (Key.Y, ModifierKeys.Control) or (Key.Z, ModifierKeys.Control | ModifierKeys.Shift) => ApplicationCommands.Redo,
        _ => null
    };

    // 수정키 없는 단독 V · M만 삼킨다(Ctrl+V 붙여넣기 등은 그대로 둔다).
    internal static bool ShouldSwallowLegacyKey(Key key, ModifierKeys modifiers, bool equipmentWorkspace, bool textEditing) =>
        equipmentWorkspace && !textEditing && modifiers == ModifierKeys.None && key is Key.V or Key.M;

    internal static bool ShouldFitScene(Key key, ModifierKeys modifiers, bool equipmentWorkspace, bool textEditing) =>
        equipmentWorkspace && !textEditing && modifiers == ModifierKeys.None && key == Key.F;

    internal static bool ShouldResetSceneView(Key key, ModifierKeys modifiers, bool equipmentWorkspace, bool textEditing) =>
        equipmentWorkspace && !textEditing && modifiers == ModifierKeys.None && key == Key.Home;

    // 수정키 없는 Esc만 대상이다. 편집 뷰 1단계(장비 배치)에서 입력란 밖이고, 포커스 컨트롤이 Esc를 쓰는 중(열린 콤보 · 메뉴)이 아닐 때.
    internal static bool ShouldHandleSceneEscape(Key key, ModifierKeys modifiers, bool equipmentWorkspace, bool textEditing, bool ownedByFocusedControl) =>
        equipmentWorkspace && !textEditing && !ownedByFocusedControl && modifiers == ModifierKeys.None && key == Key.Escape;

    internal static bool IsRepeatedDuplicate(Key key, ModifierKeys modifiers, bool isRepeat) =>
        isRepeat && key == Key.D && modifiers == ModifierKeys.Control;

    // 셀렉트(ComboBox)와 메뉴는 Esc로 자기 목록을 닫는다. 포커스가 그 안이면 장면 Esc는 양보한다(spec5:652 "입력란 · 셀렉트 위").
    internal static bool IsEscapeOwnedByFocusedControl(object? focused)
    {
        for (var current = focused as DependencyObject; current is not null; current = GetParent(current))
            if (current is ComboBox or ComboBoxItem or MenuItem or ContextMenu) return true;
        return false;
    }

    internal static bool ShouldSuppressModalShortcut(Key key, ModifierKeys modifiers, bool textEditing) =>
        key is Key.F5 or Key.F6 or Key.F8 or Key.F10
        || key == Key.Delete && !textEditing
        || modifiers.HasFlag(ModifierKeys.Control) && (key is Key.N or Key.O or Key.S or Key.D or Key.R or Key.G
            || !textEditing && key is Key.Z or Key.Y or Key.C or Key.V);

    internal static bool ShouldSuppressGalleryShortcut(Key key, ModifierKeys modifiers, bool textEditing) =>
        ShouldSuppressModalShortcut(key, modifiers, textEditing)
        || modifiers == ModifierKeys.None && key is (Key.Insert or Key.F2 or Key.F6 or Key.F10)
        || modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && key is (Key.F or Key.Z)
        || modifiers == ModifierKeys.Control && (key is (Key.D1 or Key.D2 or Key.D3 or Key.D4 or Key.B or Key.J)
            || key == Key.A && !textEditing);

    internal static ICommand? ResolveSaveCommand(
        Key key,
        ModifierKeys modifiers,
        ICommand? saveCommand,
        ICommand? saveAsCommand) => (key, modifiers) switch
    {
        (Key.S, ModifierKeys.Control) => saveCommand,
        (Key.S, ModifierKeys.Control | ModifierKeys.Shift) => saveAsCommand,
        _ => null
    };

    private void CommitFocusedNumberBoxEdit()
    {
        if (Keyboard.FocusedElement is not DependencyObject focusedObject ||
            FindNumberBoxAncestor(focusedObject) is not { } numberBox)
        {
            return;
        }

        var originalFocus = Keyboard.FocusedElement;
        var next = new TraversalRequest(FocusNavigationDirection.Next);
        while (ReferenceEquals(FindNumberBoxAncestor(Keyboard.FocusedElement as DependencyObject), numberBox))
        {
            var previousFocus = Keyboard.FocusedElement;
            if (!AssociatedObject.MoveFocus(next) || ReferenceEquals(previousFocus, Keyboard.FocusedElement))
            {
                Keyboard.ClearFocus();
                break;
            }
        }

        if (originalFocus is not null)
        {
            Keyboard.Focus(originalFocus);
        }
    }

    private static global::Wpf.Ui.Controls.NumberBox? FindNumberBoxAncestor(DependencyObject? element)
    {
        for (DependencyObject? current = element; current is not null; current = GetParent(current))
        {
            if (current is global::Wpf.Ui.Controls.NumberBox numberBox)
            {
                return numberBox;
            }
        }

        return null;
    }

    private static DependencyObject? GetParent(DependencyObject element) => element switch
    {
        Visual or Visual3D => VisualTreeHelper.GetParent(element),
        FrameworkContentElement contentElement => contentElement.Parent,
        _ => LogicalTreeHelper.GetParent(element)
    };

    // 포커스가 ItemsControl(ListBox · ComboBox 등) 또는 그 항목 컨테이너 안이면 true. ComboBox 드롭다운 항목은 팝업 트리라 부모를 따라가도 ComboBox에 닿지 않아 컨테이너 소유자로 따로 본다.
    // TabControl은 제외한다: 장면(SceneDocumentView)이 탭 안에 있어 포함하면 장면 포커스에서 F가 영영 안 먹는다.
    internal static bool IsTypeaheadFocus(object? focused)
    {
        for (var current = focused as DependencyObject; current is not null; current = GetParent(current))
            if (current is ItemsControl and not TabControl || ItemsControl.ItemsControlFromItemContainer(current) is not (null or TabControl)) return true;
        return false;
    }

    private static bool IsTextEditingFocus() => IsTextEditingElement(Keyboard.FocusedElement);

    private static bool IsTextEditingElement(object? element) =>
        element is TextBoxBase or PasswordBox or ComboBox { IsEditable: true };
}
