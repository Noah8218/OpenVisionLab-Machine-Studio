using System.Diagnostics;
using System.Globalization;
using OpenVisionLab.MachineStudio.ViewModel;

namespace OpenVisionLab.MachineStudio.Model;

/// <summary>
/// 앱 시작 구간 시각표. 프로세스 시작부터 각 구간이 끝난 시각(ms)을 모아 두었다가 Flush에서 구간마다 한 줄씩 앱 로그(StudioLog)에 쓴다.
/// 로그 파일은 App이 시작 도중에 연결하므로 그 전의 표시도 버리지 않고 모아 둔다. 화면 있는 앱 시작(App)만 표시하고,
/// 시험처럼 MainViewModel만 만드는 경우는 Begin이 없어 아무 것도 쓰지 않는다. Begin · Flush는 UI 스레드에서, Mark는 로딩 창 스레드에서도 부른다.
/// </summary>
internal static class StartupTimeline
{
    private static readonly List<(string Phase, double AtMs)> Marks = [];
    private static Stopwatch? _clock;
    private static double _processAgeAtStartMs;
    private static bool _flushed;

    internal static bool IsActive => _clock is not null;

    /// <summary>App 생성자에서 한 번. 프로세스가 시작된 뒤 여기까지 걸린 시간(런타임 · 어셈블리 적재)을 첫 구간으로 둔다.</summary>
    internal static void Begin()
    {
        if (_clock is not null) return;
        try { _processAgeAtStartMs = (DateTime.Now - Process.GetCurrentProcess().StartTime).TotalMilliseconds; }
        catch (Exception) { _processAgeAtStartMs = 0; }
        _clock = Stopwatch.StartNew();
        Marks.Add(("runtime", _processAgeAtStartMs));
    }

    /// <summary>구간 하나가 끝났음을 표시한다. Begin 전에는 아무 것도 하지 않는다. 로딩 창 스레드도 부르므로 잠근다.</summary>
    internal static void Mark(string phase)
    {
        var clock = _clock;
        if (clock is null) return;
        var at = _processAgeAtStartMs + clock.Elapsed.TotalMilliseconds;
        lock (Marks)
        {
            if (!_flushed)
            {
                Marks.Add((phase, at));
                return;
            }
        }

        // Flush 뒤에 끝난 구간(로딩 창 닫힘 등)은 바로 한 줄 쓴다.
        StudioLog.Write("STARTUP", string.Create(CultureInfo.InvariantCulture, $"{phase} {at:0} ms (after ready)"));
    }

    /// <summary>모은 표시를 시각 순서로 "STARTUP 구간 시각 ms (+앞 표시와의 차이 ms)" 한 줄씩 쓰고 비운다.</summary>
    internal static void Flush()
    {
        if (_clock is null) return;
        List<(string Phase, double AtMs)> marks;
        lock (Marks)
        {
            marks = Marks.OrderBy(mark => mark.AtMs).ToList();
            Marks.Clear();
            _flushed = true;
        }

        var previous = 0d;
        foreach (var (phase, at) in marks)
        {
            StudioLog.Write("STARTUP", string.Create(CultureInfo.InvariantCulture, $"{phase} {at:0} ms (+{at - previous:0} ms)"));
            previous = at;
        }
    }
}
