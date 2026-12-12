using System.Threading;
using System.Windows;
using System.Windows.Threading;
using OpenVisionLab.MachineStudio.Model;

namespace OpenVisionLab.MachineStudio.View.Startup;

/// <summary>
/// 앱 시작 로딩 창을 별도 STA 스레드에서 띄우고 닫는다. App 생성자에서 시작하므로 App 자원(테마 · WPF-UI 사전)을 읽기 전에 창이 보이고,
/// UI 스레드가 MainViewModel · ShellWindow를 만드는 동안에도 막대가 계속 움직인다.
/// App(UI 스레드)이 Report · Close를 부르면 진행 상태(StartupProgress)를 바꾸고, 값은 로딩 창 스레드로 복사해 보낸다(BeginInvoke, 기다리지 않음).
/// 로딩 창 스레드는 백그라운드 스레드라 프로세스 종료를 막지 않는다. 그 스레드의 오류는 로딩 창만 닫고 앱 시작에는 알리지 않는다.
/// 시험 호스트(StudioUiTestHost · 숨은 셸)는 App을 거치지 않으므로 이 창이 뜨지 않는다.
/// </summary>
internal sealed class StartupSplash
{
    private readonly object _gate = new();
    private readonly StartupProgress _progress = new();
    private Dispatcher? _dispatcher;
    private StartupSplashWindow? _window;
    private bool _languageLoaded;

    private StartupSplash()
    {
    }

    /// <summary>화면 있는 시작이면 로딩 창 스레드를 시작한다. 명령줄 실행(--fault-* · --build-identity-report)과 실시간 촬영 기능 확인 질의는 창 없이 끝나므로 띄우지 않는다.</summary>
    internal static StartupSplash? TryStart(IReadOnlyList<string> args)
    {
        if (ApplicationCommandLine.IsRequested(args)) return null;
        if (args.Count > 0 && args[0] == LiveFolderLaunch.CapabilityArgument) return null;
        var splash = new StartupSplash();
        try
        {
            var thread = new Thread(splash.Run) { IsBackground = true, Name = "Machine Studio startup splash" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return splash;
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal void Report(StartupPhase phase) => Post(() => _progress.Advance(phase));

    /// <summary>첫 화면이 그려졌을 때 또는 시작이 실패했을 때. 여러 번 불러도 한 번만 닫는다.</summary>
    internal void Close() => Post(_progress.Close);

    private void Post(Func<bool> change)
    {
        StartupProgressSnapshot snapshot;
        Dispatcher? dispatcher;
        lock (_gate)
        {
            if (!change()) return;
            snapshot = _progress.Snapshot();
            dispatcher = _dispatcher;
        }
        // 창이 아직 없으면 Run이 창을 만든 뒤 마지막 상태를 읽어 간다.
        dispatcher?.BeginInvoke(DispatcherPriority.Normal, () => ApplyOnSplashThread(snapshot));
    }

    private StartupProgressSnapshot CurrentSnapshot()
    {
        lock (_gate) return _progress.Snapshot();
    }

    private void Run()
    {
        try
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.UnhandledException += (_, args) =>
            {
                args.Handled = true;
                ShutDownSplashThread();
            };
            var window = new StartupSplashWindow();
            StartupProgressSnapshot snapshot;
            lock (_gate)
            {
                _window = window;
                _dispatcher = dispatcher;
                snapshot = _progress.Snapshot();
            }

            if (snapshot.IsClosed) return;
            window.ContentRendered += (_, _) => StartupTimeline.Mark("splash-visible");
            window.Show();
            ApplyOnSplashThread(snapshot);
            // 문구 사전은 창을 먼저 보인 뒤 읽는다. MainViewModel도 같은 Load를 부르며, Load는 한 번만 읽고 잠금으로 보호된다.
            dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                OpenVisionLanguageService.Load();
                _languageLoaded = true;
                ApplyOnSplashThread(CurrentSnapshot());
            });
            Dispatcher.Run();
        }
        catch (Exception)
        {
            ShutDownSplashThread();
        }
    }

    private void ApplyOnSplashThread(StartupProgressSnapshot snapshot)
    {
        var window = _window;
        if (window is null) return;
        if (snapshot.IsClosed)
        {
            ShutDownSplashThread();
            return;
        }

        window.Apply(snapshot, _languageLoaded ? OpenVisionLanguageService.T(snapshot.TextKey) : string.Empty);
    }

    private void ShutDownSplashThread()
    {
        try { _window?.Close(); }
        catch (Exception) { }
        if (_window is not null) StartupTimeline.Mark("splash-closed");
        _window = null;
        Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
    }
}
