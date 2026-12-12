using OpenVisionLab.Logging;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 설정의 [로그 폴더 열기]가 여는 CONFIG\LOG에 남기는 앱 로그. 오류 · 알람 · 경고 · 실행 시작과 정지만 남기고
/// 틱마다 나오는 일반 이벤트는 남기지 않는다. 앱 시작(App)에서만 Configure로 파일 로거를 연결하므로,
/// 시험처럼 MainViewModel만 만드는 경우는 아무 파일도 쓰지 않는다.
/// </summary>
internal static class StudioLog
{
    private static ILogger? _sink;

    internal static void Configure(ILogger? sink) => Volatile.Write(ref _sink, sink);

    /// <summary>kind는 START · EXIT · RUN · WARN · ALARM · ERROR · FATAL 중 하나다. 기록 실패는 호출한 쪽에 알리지 않는다.</summary>
    internal static void Write(string kind, string message)
    {
        var sink = Volatile.Read(ref _sink);
        if (sink is null) return;
        try
        {
            sink.Log(kind + " " + message);
        }
        catch (Exception)
        {
        }
    }
}
