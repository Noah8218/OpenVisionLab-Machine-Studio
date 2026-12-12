namespace OpenVisionLab.MachineStudio.Model;

/// <summary>앱 시작 단계. 숫자 순서대로만 나아간다(StartupProgress.Advance가 뒤로 가는 요청을 무시한다).</summary>
internal enum StartupPhase
{
    Starting,
    Theme,
    Recipe,
    Library,
    Screen,
    Layout,
    Render,
    Done
}

/// <summary>
/// 로딩 창이 보이는 진행 상태. App이 단계를 알리면(Advance) 진행 막대 시작 값 · 다음 단계까지 갈 값 · 예상 시간 · 문구 키가 정해진다.
/// 로딩 창은 단계 시작 값에서 다음 값 쪽으로 예상 시간 동안 천천히 채워, 오래 걸리는 단계에서도 막대가 멈춰 보이지 않게 한다.
/// 값과 예상 시간은 2026-12-05 숨은 데스크톱에서 측정한 게시본의 단계별 시작 시간 중앙값을 기준으로 한다.
/// UI 스레드(App)에서만 바꾸고, Changed는 바꾼 스레드에서 알린다. 로딩 창은 다른 스레드에 있으므로 Snapshot으로 값을 복사해 간다.
/// </summary>
internal sealed class StartupProgress
{
    private static readonly IReadOnlyDictionary<StartupPhase, (double Start, double End, int ExpectedMs, string TextKey)> Steps =
        new Dictionary<StartupPhase, (double, double, int, string)>
        {
            [StartupPhase.Starting] = (0.00, 0.04, 300, "Startup.Starting"),
            [StartupPhase.Theme] = (0.04, 0.08, 300, "Startup.Theme"),
            [StartupPhase.Recipe] = (0.08, 0.10, 500, "Startup.Recipe"),
            [StartupPhase.Library] = (0.10, 0.18, 900, "Startup.Library"),
            [StartupPhase.Screen] = (0.18, 0.62, 3500, "Startup.Screen"),
            [StartupPhase.Layout] = (0.62, 0.88, 1800, "Startup.Screen"),
            [StartupPhase.Render] = (0.88, 0.98, 800, "Startup.Screen"),
            [StartupPhase.Done] = (1.00, 1.00, 0, "Startup.Screen"),
        };

    public StartupPhase Phase { get; private set; } = StartupPhase.Starting;

    public bool IsClosed { get; private set; }

    /// <summary>지금 단계가 시작될 때의 진행 값(0~1).</summary>
    public double Fraction => Steps[Phase].Start;

    /// <summary>지금 단계가 끝날 때까지 막대가 천천히 다가갈 값(0~1). 다음 단계를 알리기 전에는 이 값을 넘지 않는다.</summary>
    public double TargetFraction => Steps[Phase].End;

    /// <summary>지금 단계의 예상 시간. 막대가 TargetFraction까지 가는 데 쓰는 시간이다.</summary>
    public TimeSpan ExpectedDuration => TimeSpan.FromMilliseconds(Steps[Phase].ExpectedMs);

    /// <summary>LocalizationCatalog.tsv의 문구 키.</summary>
    public string TextKey => Steps[Phase].TextKey;

    public event EventHandler? Changed;

    /// <summary>다음 단계로 간다. 이미 지난 단계이거나 창을 닫은 뒤면 아무 것도 하지 않고 false를 돌려준다.</summary>
    public bool Advance(StartupPhase phase)
    {
        if (IsClosed || phase <= Phase || phase == StartupPhase.Done) return false;
        Phase = phase;
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>첫 화면이 그려졌거나 시작이 실패했을 때 한 번. 진행 값을 1로 두고 닫힘을 알린다.</summary>
    public bool Close()
    {
        if (IsClosed) return false;
        IsClosed = true;
        Phase = StartupPhase.Done;
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public StartupProgressSnapshot Snapshot() => new(Phase, Fraction, TargetFraction, ExpectedDuration, TextKey, IsClosed);
}

internal readonly record struct StartupProgressSnapshot(
    StartupPhase Phase, double Fraction, double TargetFraction, TimeSpan ExpectedDuration, string TextKey, bool IsClosed);
