using System.Globalization;
using System.Text;

namespace OpenVisionLab.Logging;

/// <summary>
/// 지정한 폴더의 날짜별 파일(yyyy-MM-dd.log)에 한 줄씩 덧붙인다. 날짜는 기록하는 순간의 현지 시각으로 정하므로
/// 자정을 넘기면 다음 줄부터 새 파일에 쓴다. 여러 스레드(UI 스레드 · 실행 루프 · 종료 처리)에서 불러도 lock으로 한 줄씩 쓴다.
/// 쓰기 실패(권한 · 디스크 가득 · 잠김)는 삼킨다. 로그 때문에 앱 동작이나 오류 처리가 멈추면 안 되기 때문이다.
/// 파일은 FileShare.ReadWrite로 열어 메모장 등으로 연 채로도 계속 쓸 수 있다. 오래된 파일은 지우지 않는다.
/// </summary>
public sealed class DailyFileLogger : ILogger
{
    private readonly string _directory;
    private readonly Func<DateTime> _now;
    private readonly object _gate = new();

    public DailyFileLogger(string directory, Func<DateTime>? now = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _directory = directory;
        _now = now ?? (() => DateTime.Now);
    }

    public string PathFor(DateTime time) =>
        Path.Combine(_directory, time.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + ".log");

    public void Log(string message)
    {
        var time = _now();
        // 예외 스택처럼 여러 줄인 내용은 이어지는 줄을 들여 써서 한 기록으로 읽히게 한다.
        var body = (message ?? string.Empty).ReplaceLineEndings(Environment.NewLine + "    ");
        var bytes = Encoding.UTF8.GetBytes(time.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) + " " + body + Environment.NewLine);
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(_directory);
                using var stream = new FileStream(PathFor(time), FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                stream.Write(bytes, 0, bytes.Length);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
