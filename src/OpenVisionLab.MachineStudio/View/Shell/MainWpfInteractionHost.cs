using Microsoft.Win32;
using OpenVisionLab.Machine.Simulation.Camera;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using OpenVisionLab.Machine.Core.Projects;
using OpenVisionLab.Machine.Extensibility;
using OpenVisionLab.Machine.Sequence.Authoring;
using OpenVisionLab.MachineStudio.Extensibility;
using OpenVisionLab.MachineStudio.View.Dialogs;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.View.Shell;

internal sealed class MainWpfInteractionHost
{
    private readonly Dispatcher? _dispatcher;
    private readonly Dictionary<string, IReadOnlyList<FrameworkElement>> _inspectors = new(StringComparer.Ordinal);

    internal static void CopyToClipboard(string text) => Clipboard.SetText(text);

    internal static void SetDocumentBackdrop(bool open) => DialogBackdropState.DevSpecOpen = open;

    internal double CurrentScale => Owner is { ActualWidth: > 0 }
        ? ShellScale.GetScale(Owner.ActualWidth, Owner.ActualHeight) : 1;

    internal object? InspectorTarget(IReadOnlyList<FrameworkElement> sections) => sections.FirstOrDefault()?.DataContext;

    // Each placement belongs to this shell. Create its contributions once, in the registered display order.
    internal IReadOnlyList<FrameworkElement> InspectorSections(string placement, IStudioHost? host)
    {
        if (_inspectors.TryGetValue(placement, out var cached)) return cached;
        if (host is null) return Array.Empty<FrameworkElement>();

        var sections = MachineModules.Current.GetAll<IStudioInspectorSectionContribution>()
            .Where(item => item.PlacementId == placement)
            .OrderBy(item => item.Order)
            .Select(item => item.CreateView(host))
            .ToArray();
        _inspectors.Add(placement, sections);
        return sections;
    }

    internal MainWpfInteractionHost(Dispatcher? dispatcher = null)
    {
        IndustrialSampleLibrary.ConfigurePreference(StudioUiPreferenceStore.ConfigDirectory());
        _dispatcher = dispatcher
            ?? Application.Current?.Dispatcher
            ?? (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA
                ? Dispatcher.FromThread(Thread.CurrentThread)
                : null);
    }

    // ShellWindow waits for save decisions and runtime shutdown before closing.
    internal void RequestApplicationClose() => Application.Current.MainWindow?.Close();

    internal Window? Owner { get; set; }

    internal void AttachShell(ShellWindow shell, MainViewModel model)
    {
        Owner = shell;
        double Scale() => ShellScale.GetScale(shell.ActualWidth, shell.ActualHeight);
        model.MaterialFlowSettings.RunSettingsPrompt = settings =>
        {
            var dialog = new RunSettingsDialogView(settings, Scale()) { Owner = shell, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            return dialog.ShowDialog() == true;
        };
        model.SettingsPresenter = categoryId => new Settings.SettingsWindow(model, shell, categoryId).ShowDialog();
        model.MaterialFlowSettings.OpenFaultTestAction = () => model.Navigation.IsFaultPanelOpen = true;
        model.RenameRecipePrompt = current =>
        {
            var dialog = new RenameRecipeDialog(current, Scale()) { Owner = shell, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            return dialog.ShowDialog() == true ? dialog.Result : null;
        };
        model.ProjectStatePrompt = rows =>
        {
            var dialog = new ProjectStateDialog(rows, Scale()) { Owner = shell, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            return dialog.ShowDialog() == true ? dialog.Choice : ProjectStateChoice.Close;
        };
        model.MaterialFlowSettings.InvalidateCommands();
    }

    internal void DetachShell(ShellWindow shell, MainViewModel model)
    {
        if (!ReferenceEquals(Owner, shell)) return;
        Owner = null;
        model.MaterialFlowSettings.RunSettingsPrompt = null;
        model.MaterialFlowSettings.OpenFaultTestAction = null;
        model.SettingsPresenter = null;
        model.RenameRecipePrompt = null;
        model.ProjectStatePrompt = null;
        model.MaterialFlowSettings.InvalidateCommands();
    }

    internal void ShowSequenceGenerationInfo(MainViewModel main) =>
        SequenceGenerationInfo.Show(Owner ?? Application.Current?.MainWindow, main);

    internal string? ReconnectIndustrialSamples(bool mismatch) => Owner is { IsVisible: true } owner
        ? ChooseSampleFolder(owner, mismatch ? "Camera.Industry.ReconnectMismatch" : "Camera.Industry.Reconnect") : null;

    private static string? ChooseSampleFolder(Window owner, string titleKey)
    {
        var dialog = new OpenFolderDialog { Title = OpenVisionLanguageService.T(titleKey), Multiselect = false };
        return dialog.ShowDialog(owner) == true ? dialog.FolderName : null;
    }

    internal (string Key, string Fingerprint)? SelectIndustrialSample(IndustrialSamplePickerViewModel model)
    {
        var owner = Keyboard.FocusedElement is UIElement focused ? Window.GetWindow(focused) : null;
        var picker = new IndustrialSamplePickerWindow(model) { Owner = owner ?? Owner };
        model.ChooseFolder = () => ChooseSampleFolder(picker, "Camera.Industry.FolderTitle");
        picker.Loaded += OnLoaded;
        model.ApplyRequested += AcceptSelection;
        OpenVisionLanguageService.LanguageChanged += OnLanguageChanged;
        try
        {
            return picker.ShowDialog() == true ? model.AppliedSelection : null;
        }
        finally
        {
            picker.Loaded -= OnLoaded;
            OpenVisionLanguageService.LanguageChanged -= OnLanguageChanged;
            model.ApplyRequested -= AcceptSelection;
        }

        async void OnLoaded(object sender, RoutedEventArgs e)
        {
            picker.Loaded -= OnLoaded;
            await model.InitializeAsync();
            if (picker.IsVisible) picker.FocusInitialChoice();
        }

        void AcceptSelection()
        {
            picker.DialogResult = model.AppliedSelection is not null;
        }

        void OnLanguageChanged(object? sender, EventArgs e)
        {
            if (!picker.Dispatcher.CheckAccess())
            {
                _ = picker.Dispatcher.InvokeAsync(() => OnLanguageChanged(sender, e));
                return;
            }
            if (picker.IsVisible) model.RefreshLanguage();
        }
    }

    internal bool? ShowCameraJudgeRule(CameraJudgeRuleViewModel model) =>
        CameraJudgeRuleDialogView.Show(Owner ?? Application.Current?.MainWindow, model);

    internal (bool IsStandard2D, string? BundledFileName)? SelectExampleTemplate()
    {
        var dialog = ExampleTemplateOpenDialog.ShowDialog(Owner);
        return dialog is null ? null : (dialog.IsStandard2DSelected, dialog.SelectedBundledFileName);
    }

    internal Action? ShowWorkbench(MainViewModel main, string id)
    {
        if (Owner is not { IsVisible: true } owner) return null;
        var dialog = new WorkbenchDialog(owner, OpenVisionLanguageService.T("Workbench." + id));
        Action? next = null;
        void ReturnToEditor(Action followUp)
        {
            if (!dialog.IsVisible || next is not null) return;
            next = followUp;
            dialog.Close();
        }

        (FrameworkElement view, object model) tool = id switch
        {
            "Positions" => (new PositionPlanView(), new PositionPlanViewModel(main)),
            "Blocks" => (new ProcessBlockView(), new ProcessBlockViewModel(main)),
            "Study" => (new InspectionStudyView(), new InspectionStudyViewModel(main)),
            "Guide" => (new RecipeGuideView(), new RecipeGuideViewModel(main, ReturnToEditor)),
            "Commission" => (new CommissioningDeskView(), new CommissioningDeskViewModel(main)),
            "Validation" => (new ValidationPlanView(), new ValidationPlanViewModel(main)
            {
                SelectReportPath = () => Save("HTML|*.html", "verification.html")
            }),
            "Library" => (new RecipeLibraryView(), new RecipeLibraryViewModel(main)
            {
                ChooseRecipe = () => Open("Machine Studio|*.ovmachine"),
                ChooseBackup = () => Open("Machine Studio|*.ovmachinepack"),
                SaveBackup = () => Save("Machine Studio|*.ovmachinepack", "backup.ovmachinepack"),
                ChooseRestoreFolder = () =>
                {
                    var picker = new OpenFolderDialog { Multiselect = false };
                    return picker.ShowDialog(dialog) == true ? picker.FolderName : null;
                }
            }),
            _ => throw new ArgumentOutOfRangeException(nameof(id))
        };
        try
        {
            dialog.Closing += (_, args) =>
            {
                if (tool.model is CommissioningDeskViewModel { Sending: true } or PositionPlanViewModel { Sending: true }
                    or RecipeLibraryViewModel { Busy: true }) args.Cancel = true;
            };
            dialog.Body.Content = tool.view;
            dialog.DataContext = tool.model;
            dialog.ShowDialog();
        }
        finally
        {
            dialog.DataContext = null;
            dialog.Body.Content = null;
            (tool.model as IDisposable)?.Dispose();
        }
        return next;

        string? Open(string filter)
        {
            var picker = new OpenFileDialog { Filter = filter, CheckFileExists = true, RestoreDirectory = true };
            return picker.ShowDialog(dialog) == true ? picker.FileName : null;
        }

        string? Save(string filter, string fileName)
        {
            var picker = new SaveFileDialog
            {
                Filter = filter, FileName = fileName, DefaultExt = System.IO.Path.GetExtension(fileName),
                AddExtension = true, RestoreDirectory = true, OverwritePrompt = true
            };
            return picker.ShowDialog(dialog) == true ? picker.FileName : null;
        }
    }

    internal void OpenRuntimeDebugger(MainViewModel main)
    {
        if (Owner is not { } owner) return;
        if (owner.OwnedWindows.OfType<Window>().FirstOrDefault(window =>
            window.Content is System.Windows.Controls.ScrollViewer { Content: Inspector.RuntimeDebuggerView }) is { } existing)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }

        var window = new Window
        {
            Owner = owner,
            DataContext = main,
            Title = OpenVisionLanguageService.T("Debugger.Tool"),
            WindowStyle = WindowStyle.ToolWindow,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Width = 410, Height = Math.Min(565, owner.ActualHeight), MinWidth = 315, MinHeight = 245,
            Content = new System.Windows.Controls.ScrollViewer
            {
                VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
                Padding = new Thickness(14, 12, 22, 12),
                Content = new Inspector.RuntimeDebuggerView()
            }
        };
        window.SetResourceReference(Window.BackgroundProperty, "Ovl.panel");
        window.SetResourceReference(Window.ForegroundProperty, "Ovl.text");
        window.SetResourceReference(Window.FontFamilyProperty, "Ovl.Font.Base");
        window.Show();
    }

    internal bool SelectRecipeRevision(RevisionHistoryDialogViewModel model) =>
        RevisionHistoryDialog.SelectRevision(Owner, model);

    internal bool? SelectFirstUseRecipe(IStudioInspectionTrials trials)
    {
        var introduction = trials.CreateIntroduction();
        introduction.Window.Owner = Owner;
        return introduction.Window.ShowDialog() == true ? introduction.IsBuiltInChosen() : null;
    }

    internal void OpenIntegrationWizard(IStudioInspectionLink? link)
    {
        if (Owner is { } owner) link?.OpenWizard(owner);
    }

    internal void OpenUnitTool(IAuthoringTools? authoring, UnitTool tool) => authoring?.OpenUnitTool(tool, Owner);

    internal void OpenStepDraft(IAuthoringShellModule? authoring, StepDraftKind kind, SequenceEditorViewModel editor) =>
        authoring?.OpenStepDraft(kind, Owner, editor, null, SequenceInsertBranchPath.None);

    internal static void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception) { /* 탐색기를 못 열어도 설정 창은 그대로 둔다. */ }
    }

    internal async Task CommitFocusedEditorAsync()
    {
        var previousFocus = Keyboard.FocusedElement;
        if (previousFocus is DependencyObject focusedObject)
            FocusManager.SetFocusedElement(FocusManager.GetFocusScope(focusedObject), null);
        Keyboard.ClearFocus();
        if (GetDispatcher() is { } dispatcher
            && !dispatcher.HasShutdownStarted
            && !dispatcher.HasShutdownFinished)
        {
            await dispatcher.InvokeAsync(
                () => { },
                DispatcherPriority.DataBind);
        }
        if (previousFocus is UIElement { IsVisible: true, IsEnabled: true } element)
            element.Focus();
    }

    internal async Task DispatchAsync(Action action)
    {
        var dispatcher = GetDispatcher();
        if (dispatcher is null)
        {
            action();
            return;
        }

        if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
        {
            return;
        }

        await dispatcher.InvokeAsync(action);
    }

    // 실행 스냅샷 적용 사이에 부른다. 이 Background 빈 작업이 돌았다면 그보다 먼저 줄 선 Background 이상 작업
    // (Input 우선순위 문맥에서 이어지는 await, CommandManager 명령 재질의 등)은 모두 처리된 것이다.
    // 취소(실행 루프 종료)나 디스패처 종료로 작업이 버려지면 기다림만 끝내고, 종료 판단은 호출한 실행 루프가 한다.
    internal async Task YieldToInputAsync(CancellationToken cancellationToken)
    {
        var dispatcher = GetDispatcher();
        if (dispatcher is null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
        {
            return;
        }

        try
        {
            await dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background, cancellationToken);
            // 적용 한 번마다 바인딩 · 약한 이벤트 정리(ContextIdle)가 다시 예약된다. 적용 · 명령 재질의 · 정리를 합친 시간이
            // 스냅샷 간격보다 길면 큐가 비는 때가 없어 ApplicationIdle 작업(배치 뒤 초점 맞춤 · 유휴 대기)이 실행 내내 돌지 못한다.
            // 다음 적용 전에 디스패처가 한가해질 때까지 짧게 기다린다. 한도(IdleWait)를 넘기면 그대로 다음 스냅샷으로 간다.
            var idle = dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle, cancellationToken);
            if (await Task.WhenAny(idle.Task, Task.Delay(IdleWait, cancellationToken)).ConfigureAwait(false) != idle.Task)
            {
                idle.Abort();
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static readonly TimeSpan IdleWait = TimeSpan.FromMilliseconds(250);

    internal async Task DispatchBatchProgressAsync(Action action)
    {
        var dispatcher = GetDispatcher();
        if (dispatcher is null)
        {
            action();
            return;
        }

        if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
        {
            return;
        }

        if (dispatcher.CheckAccess())
        {
            action();
            return;
        }

        await dispatcher.InvokeAsync(action);
    }

    internal Task DispatchOnUiThreadAsync(Func<Task> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var dispatcher = GetDispatcher();
        if (dispatcher is null)
        {
            return operation();
        }

        if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
        {
            return Task.CompletedTask;
        }

        return dispatcher.CheckAccess()
            ? operation()
            : dispatcher.InvokeAsync(operation).Task.Unwrap();
    }

    private Dispatcher? GetDispatcher() => _dispatcher ?? Application.Current?.Dispatcher;
}
