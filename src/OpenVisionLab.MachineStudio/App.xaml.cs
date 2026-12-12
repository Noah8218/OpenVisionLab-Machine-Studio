using System.IO;
using System.Windows;
using OpenVisionLab.Machine.Persistence.Projects;
using OpenVisionLab.MachineStudio.Model;
using OpenVisionLab.MachineStudio.View.Shell;
using OpenVisionLab.MachineStudio.View.Startup;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio;

public partial class App : Application
{
    // 로딩 창은 App 자원(App.xaml의 테마 · WPF-UI 사전)을 읽는 InitializeComponent보다 먼저 띄운다. 생성 코드(Main)가 생성자 다음에 InitializeComponent를 부른다.
    private readonly StartupSplash? _splash;

    public App()
    {
        StartupTimeline.Begin();
        _splash = StartupSplash.TryStart(Environment.GetCommandLineArgs().Skip(1).ToArray());
        _splash?.Report(StartupPhase.Theme);
    }

    private async void OnStartup(object sender, StartupEventArgs e)
    {
        StartupTimeline.Mark("resources");
        try
        {
            if (LiveFolderLaunch.ReportCapability(e.Args, Console.Out))
            {
                Shutdown(0);
                return;
            }

            var liveFolder = LiveFolderLaunch.Read(e.Args);
            if (liveFolder is not null)
            {
                var output = Console.OpenStandardOutput();
                if (ReferenceEquals(output, Stream.Null))
                    throw new InvalidOperationException("Start live capture output from MachineCaptureFolder.");
                var utf8 = new System.Text.UTF8Encoding(false);
                Console.SetOut(new StreamWriter(output, utf8) { AutoFlush = true });
                Console.SetError(new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true });
            }
            if (ApplicationCommandLine.IsRequested(e.Args))
            {
                Shutdown(await ApplicationCommandLine.RunAsync(e.Args));
                return;
            }

            await StartInteractiveApplicationAsync(liveFolder, _splash);
        }
        catch (Exception exception)
        {
            _splash?.Close();
            Console.Error.WriteLine($"Machine Studio startup failed: {exception}");
            Shutdown(2);
        }
        finally
        {
            // 명령줄 실행 · 기능 확인 질의는 로딩 창을 만들지 않지만, 경로가 바뀌어도 창이 남지 않게 한다.
            if (MainWindow is null) _splash?.Close();
        }
    }

    private static async Task StartInteractiveApplicationAsync(LiveFolderLaunch? liveFolder, StartupSplash? splash)
    {
        // 화면 있는 앱 실행에서만 CONFIG\LOG 날짜별 파일 로그를 켠다(설정 [로그 폴더 열기]가 여는 폴더).
        StudioLog.Configure(new OpenVisionLab.Logging.DailyFileLogger(StudioSettingsViewModel.LogDirectory()));
        StudioLog.Write("START", $"Machine Studio {BuildIdentity.Current}");
        Current.Exit += (_, args) => StudioLog.Write("EXIT", $"code {args.ApplicationExitCode}");
        // 아래 두 경로는 기존 동작(종료 여부 · 관찰 처리)을 바꾸지 않고 기록만 한다.
        AppDomain.CurrentDomain.UnhandledException += (_, args) => StudioLog.Write("FATAL", args.ExceptionObject?.ToString() ?? "unknown");
        TaskScheduler.UnobservedTaskException += (_, args) => StudioLog.Write("ERROR", "Unobserved task exception · " + args.Exception);
        StartupTimeline.Mark("log");
        // 확장 모듈은 화면 모델보다 먼저 올린다(확장 지점을 화면 모델이 만들 때 읽는다). Modules 폴더가 없거나 모듈이 실패해도 앱은 모듈 없이 뜬다.
        var modules = StudioModuleHost.LoadAndUse(AppContext.BaseDirectory);
        StartupTimeline.Mark("modules");
        // 저장한 색상 팔레트를 창 · 화면 모델을 만들기 전에 한 번 적용한다(기본 팔레트 · 모르는 Id면 아무 것도 하지 않는다). 테마 모드는 저장하지 않아 Light로 시작한다.
        // 기본 팔레트로 시작해도 테마를 한 번 적용한다. 그러지 않으면 제목 줄이 만들어질 때 WPF-UI가 Windows 강조색(#0067C0)을
        // Application.Resources 최상위 강조색 키에 써 넣어 테마 강조색을 가린다(OvlTheme이 그 쓰기를 막고 지운다, 2026-12-05).
        OpenVisionLab.MachineStudio.Theme.OvlTheme.Apply(OpenVisionLab.MachineStudio.Theme.OvlThemeMode.Light);
        StudioSettingsViewModel.ApplySavedPalette(StudioUiPreferenceStore.CreateDefault());
        StartupTimeline.Mark("theme");
        var integrationSettingsPath =ResolveIntegrationSettingsPath(Environment.GetEnvironmentVariable("OPENVISIONLAB_MACHINE_STUDIO_SMOKE_CONFIG_DIR"));
        var bundledSamplePath = Path.Combine(
            AppContext.BaseDirectory,
            "Samples",
            "R19InspectionFlow.ovmachine");
        var largeLayoutSamplePath = Path.Combine(
            AppContext.BaseDirectory,
            "Samples",
            "LargeLayoutExploration.ovmachine");

        if (liveFolder is not null) splash?.Report(StartupPhase.Recipe);
        var initialProject = liveFolder is null ? null : await new ProjectDocumentFileStore().LoadAsync(liveFolder.ProjectPath);
        splash?.Report(StartupPhase.Library);
        var viewModel = new MainViewModel(
            initialProject: initialProject,
            initialProjectPath: liveFolder?.ProjectPath,
            startupSamplePath: File.Exists(bundledSamplePath) ? bundledSamplePath : null,
            integrationSettingsPath: integrationSettingsPath,
            largeLayoutSamplePath: File.Exists(largeLayoutSamplePath) ? largeLayoutSamplePath : null);
        StartupTimeline.Mark("viewmodel");
        // UI 스레드의 처리되지 않은 예외는 앱을 끝내지 않고 내부 오류 패널로 보인다. 패널 보고가 실패하면 Handled를 건드리지 않아 기존 동작(종료)을 유지한다.
        viewModel.SequenceEditor.WriteStepClipboardText = WriteSequenceClipboard;
        Current.DispatcherUnhandledException += (_, args) =>
        {
            // 패널은 같은 오류를 한 번만 보이므로 파일 기록은 보고 전에 매번 남긴다.
            StudioLog.Write("ERROR", args.Exception.ToString());
            try
            {
                viewModel.InternalError.Report(args.Exception, runStopped: false);
                args.Handled = true;
            }
            catch (Exception)
            {
            }
        };

        splash?.Report(StartupPhase.Screen);
        // 첫 화면에 보이지 않는 무거운 화면(3단계 비전 화면)은 첫 화면이 그려진 뒤 유휴 시간에 만든다. 그 전에 열면 그때 만든다.
        StartupDeferredContent.Begin();
        var window = new ShellWindow
        {
            DataContext = viewModel,
            Width = 1280,
            Height = 760,
            WindowStartupLocation = WindowStartupLocation.CenterScreen
        };
        StartupTimeline.Mark("shell");
        var firstFrame = new TaskCompletionSource();
        window.ContentRendered += OnFirstFrame;
        // 첫 화면이 그려지기 전에 셸이 닫히면(시작 중 종료) 로딩 창도 닫는다.
        window.Closed += (_, _) => splash?.Close();
        splash?.Report(StartupPhase.Layout);
        window.Show();
        StartupTimeline.Mark("show");
        if (StudioModuleHost.ProblemToast(modules) is { } moduleProblem)
            viewModel.ShowToast(moduleProblem.Text, null, null, moduleProblem.Detail);
        splash?.Report(StartupPhase.Render);
        if (liveFolder is null) await viewModel.OpenLastRecipeIfRequestedAsync();
        StartupTimeline.Mark("recipe");
        // 시각표만 마무리한다. 첫 화면이 그려지지 않으면(최소화 등) 여기서 멈춰 있을 뿐 다른 시작 동작은 기다리지 않는다.
        await firstFrame.Task;
        await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        StartupTimeline.Mark("ready");
        StartupTimeline.Flush();
        StartupDeferredContent.Complete(window.Dispatcher);

        void OnFirstFrame(object? sender, EventArgs args)
        {
            window.ContentRendered -= OnFirstFrame;
            StartupTimeline.Mark("first-frame");
            // 셸이 이미 보이고 활성화된 뒤이므로 로딩 창을 닫아도 초점이 다른 앱으로 가지 않는다.
            splash?.Close();
            firstFrame.TrySetResult();
        }
    }

    internal static DataObject CreateSequenceClipboardData(string text) => new(DataFormats.UnicodeText, text);

    private static void WriteSequenceClipboard(string text)
    {
        try { Clipboard.SetDataObject(CreateSequenceClipboardData(text), copy: true); }
        catch (System.Runtime.InteropServices.ExternalException) { } // 앱 내부 복사본은 계속 붙여넣을 수 있다.
    }

    private static string? ResolveIntegrationSettingsPath(string? configDirectoryOverride)
    {
        if (configDirectoryOverride is null) return null;
        if (string.IsNullOrWhiteSpace(configDirectoryOverride) || !Path.IsPathFullyQualified(configDirectoryOverride))
        {
            throw new ArgumentException("The Machine Studio config directory override must be an absolute path.", nameof(configDirectoryOverride));
        }

        return Path.Combine(Path.GetFullPath(configDirectoryOverride), "integration-exchange.json");
    }
}
