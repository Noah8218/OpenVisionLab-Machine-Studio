using System.Windows.Media;
using OpenVisionLab.MachineStudio.Theme;

namespace OpenVisionLab.MachineStudio.View.Scene;

/// <summary>
/// 역할: 장면 뷰포트의 되풀이 모션(벨트 흐름 r42-belt-flow · 센서 파동 r42-sensor-wave)이 함께 읽는 애니메이션 시간 `Seconds`를 준다.
/// 흐름: 요청자가 Acquire하면 첫 요청자에서 CompositionTarget.Rendering을 구독하고, 프레임마다 Seconds를 늘린 뒤 약 30 fps로 Tick을 올린다. 마지막 요청자가 Release하면 구독을 푼다(요청자가 없으면 CPU를 쓰지 않는다).
/// 상태: IsPaused가 참인 동안 Seconds가 멈추고 Tick도 없다(시안 r42-fx-held의 animation-play-state: paused). 재개하면 멈춘 자리에서 이어진다. IsPaused는 실행 스냅샷의 RunMode가 Paused인지에 따라 뷰포트가 쓴다. UI 스레드 전용이다.
/// 동작 줄이기(OvlMotion.IsReduced)일 때는 구독하지 않아 Tick이 없다.
/// 연관 클래스: MachineSceneViewport(2D, 요청자), OvlMotion(동작 줄이기 판정).
/// </summary>
internal static class SceneMotionClock
{
    // 장면 전체를 다시 그리는 비용을 줄이려고 화면 주사율과 무관하게 Tick을 이 간격으로 묶는다.
    private const double TickIntervalSeconds = 1d / 30d;

    private static int _users;
    private static double _seconds;
    private static double _sinceTick;
    private static TimeSpan _lastRendering;
    private static bool _hasLastRendering;
    private static EventHandler? _tick;

    // 2D · 3D 뷰포트가 함께 쓰는 모션 값(시안 r42-*). 값을 한 곳에 둬서 두 뷰가 어긋나지 않게 한다.
    public const double BeltFlowSeconds = 0.6d;    // r42-belt-flow .6s linear infinite
    public const double SensorWaveSeconds = 0.8d;  // r42-sensor-wave .8s ease-out infinite
    public const double LandWaveSeconds = 0.42d;   // r42-land-wave .42s ease-out 1회
    public const double FlashSeconds = 0.22d;      // r42-flash .22s ease-out 1회
    public const byte FlashAlpha = 0xB3;           // 촬영 섬광 흰색 알파
    public const int MaxOneShotMotions = 16;       // 동시에 살아 있는 일회성 모션 상한

    // 시안 모션 #34 r66PartHighlightPulse: 검증 항목이 가리키는 장치에 빨간 그림자 광채를 1.4s ease-in-out으로 3번 맥동.
    public const double PulseSeconds = 1.4d;
    public const int PulseRepeat = 3;
    public const double PulseMaxAlpha = 0.85d;     // rgba(220,38,38,.85)
    public const double PulseGlowRadius = 8d;      // drop-shadow 최대 번짐 반지름(2D px)
    public static readonly Color PulseColor = Color.FromRgb(0xDC, 0x26, 0x26);

    public static double Seconds => _seconds;

    public static bool IsPaused { get; set; }

    /// <summary>ease-out을 1-(1-t)^3으로 근사한다(시안 cubic-bezier 대신).</summary>
    public static double EaseOut(double t) => 1d - Math.Pow(1d - t, 3);

    /// <summary>벨트 흐름 위상(0 이상 1 미만, 한 간격을 이동하는 비율).</summary>
    public static double BeltPhase() => _seconds / BeltFlowSeconds % 1d;

    /// <summary>센서 파동의 반지름 배율(.5→1.4)과 불투명도(.8→.15).</summary>
    public static (double Ratio, double Opacity) SensorWave()
    {
        var eased = EaseOut(_seconds / SensorWaveSeconds % 1d);
        return (0.5 + (0.9 * eased), 0.8 - (0.65 * eased));
    }

    /// <summary>착지 파동의 반지름 배율(.5→2.6)과 불투명도(.8→0). elapsed는 시작 뒤 경과 초다.</summary>
    public static (double Ratio, double Opacity) LandWave(double elapsed)
    {
        var eased = EaseOut(Math.Clamp(elapsed / LandWaveSeconds, 0d, 1d));
        return (0.5 + (2.1 * eased), 0.8 * (1d - eased));
    }

    /// <summary>촬영 섬광의 불투명도 배율(1→.1). elapsed는 시작 뒤 경과 초다.</summary>
    public static double FlashOpacity(double elapsed) => 1d - (0.9 * EaseOut(Math.Clamp(elapsed / FlashSeconds, 0d, 1d)));

    /// <summary>검증 항목 맥동 광채의 세기(0..1). 한 주기마다 0→1→0이고 각 절반은 smoothstep(ease-in-out)이다. 3번(4.2 s)이 끝나면 0.</summary>
    public static double PulseGlow(double elapsed)
    {
        if (elapsed < 0d || elapsed >= PulseSeconds * PulseRepeat) return 0d;
        var phase = elapsed / PulseSeconds % 1d;
        var half = phase < 0.5d ? phase * 2d : (1d - phase) * 2d;
        return half * half * (3d - (2d * half));
    }

    /// <summary>맥동이 아직 진행 중인지(끝났으면 거짓).</summary>
    public static bool IsPulseActive(double elapsed) => elapsed < PulseSeconds * PulseRepeat;

    /// <summary>일회성 모션이 살아 있는 시간(초).</summary>
    public static double OneShotSeconds(bool isFlash) => isFlash ? FlashSeconds : LandWaveSeconds;

    public static void Acquire(EventHandler tick)
    {
        _tick += tick;
        if (_users++ != 0 || OvlMotion.IsReduced) return;
        _hasLastRendering = false;
        CompositionTarget.Rendering += OnRendering;
    }

    public static void Release(EventHandler tick)
    {
        _tick -= tick;
        if (_users == 0 || --_users != 0) return;
        CompositionTarget.Rendering -= OnRendering;
    }

    private static void OnRendering(object? sender, EventArgs e)
    {
        if (e is not RenderingEventArgs args) return;
        // 같은 프레임에 이벤트가 여러 번 와도 RenderingTime이 같아 시간이 두 번 흐르지 않는다.
        var delta = _hasLastRendering ? (args.RenderingTime - _lastRendering).TotalSeconds : 0d;
        _lastRendering = args.RenderingTime;
        _hasLastRendering = true;
        if (IsPaused || delta <= 0d) return;
        _seconds += delta;
        _sinceTick += delta;
        if (_sinceTick < TickIntervalSeconds) return;
        _sinceTick = 0d;
        _tick?.Invoke(null, EventArgs.Empty);
    }
}
