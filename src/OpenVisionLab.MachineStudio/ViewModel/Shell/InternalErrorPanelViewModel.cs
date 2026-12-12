using System.Globalization;
using System.Windows.Input;
using OpenVisionLab;

namespace OpenVisionLab.MachineStudio.ViewModel;

/// <summary>
/// 화면을 그리다 · 실행 중에 코드 오류가 났을 때 화면 위쪽에 고정되는 "내부 오류" 패널의 표시 상태와 문구를 만든다(R233).
/// 같은 오류가 매 프레임 되풀이되어도 패널을 다시 그리지 않고 토스트를 겹쳐 띄우지 않도록, 이미 보이는 같은 메시지는 Report가 false를 돌려준다.
/// 다음 그리기가 성공하면 호스트가 Clear를 불러 숨긴다. [되돌리기]는 restoreLastGood 콜백(마지막으로 그리기에 성공한 레시피 사본으로 교체, 실행 취소 목록에 "내부 오류 복구"로 기록)에 위임하고,
/// 콜백이 null이면 단추를 끈다. WPF 창에 의존하지 않아 단위 시험으로 확인할 수 있다.
/// 연관: InternalErrorPanelView, MainViewModel(InternalError 속성으로 노출).
/// </summary>
public sealed class InternalErrorPanelViewModel : ViewModelBase
{
    private readonly Func<bool>? _restoreLastGood;
    private readonly Func<bool>? _canRestore;
    private readonly Action<string> _copyText;
    private readonly Action<string>? _showToast;
    private (string Message, bool RunStopped)? _shownKey;
    private bool _isVisible;
    private string _messageText = string.Empty;
    private string _detailText = string.Empty;

    // restoreLastGood가 null이면 [되돌리기]는 꺼진다. canRestore(마지막 정상 사본이 있는지)가 false를 돌려주면 보고 시점에 꺼진다. showToast가 null이면 알림 없이 동작만 한다.
    public InternalErrorPanelViewModel(Func<bool>? restoreLastGood, Action<string> copyText, Action<string>? showToast = null, Func<bool>? canRestore = null)
    {
        _restoreLastGood = restoreLastGood;
        _canRestore = canRestore;
        _copyText = copyText ?? throw new ArgumentNullException(nameof(copyText));
        _showToast = showToast;
        RestoreCommand = new RelayCommand(_ => Restore(), _ => CanRestore);
        CopyCommand = new RelayCommand(_ => Copy());
    }

    public bool IsVisible { get => _isVisible; private set => SetProperty(ref _isVisible, value); }
    public string MessageText { get => _messageText; private set => SetProperty(ref _messageText, value); }
    // [오류 내용 복사]가 클립보드로 보내는 전체 내용(예외면 ToString).
    public string DetailText { get => _detailText; private set => SetProperty(ref _detailText, value); }
    public bool CanRestore => _restoreLastGood is not null && (_canRestore?.Invoke() ?? true);
    public ICommand RestoreCommand { get; }
    public ICommand CopyCommand { get; }

    /// <summary>패널을 새로 띄웠거나 문장이 바뀌었으면 true. 이미 보이는 같은 메시지면 아무것도 바꾸지 않고 false.</summary>
    public bool Report(string message, bool runStopped = false) => ReportCore(message, message, runStopped);

    public bool Report(Exception exception, bool runStopped = false)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return ReportCore(exception.Message, exception.ToString(), runStopped);
    }

    /// <summary>다음 그리기가 성공했을 때 호스트가 부른다. 숨기고 상태를 비운다.</summary>
    public void Clear()
    {
        _shownKey = null;
        IsVisible = false;
        MessageText = string.Empty;
        DetailText = string.Empty;
    }

    private bool ReportCore(string message, string detail, bool runStopped)
    {
        message ??= string.Empty;
        if (IsVisible && _shownKey == (message, runStopped)) return false;
        _shownKey = (message, runStopped);
        MessageText = string.Format(CultureInfo.CurrentCulture,
            OpenVisionLanguageService.T(runStopped ? "InternalError.RunStopped" : "InternalError.Message"), message);
        DetailText = detail ?? message;
        OnPropertyChanged(nameof(CanRestore));
        IsVisible = true;
        return true;
    }

    private void Restore()
    {
        if (_restoreLastGood is null) return;
        if (_restoreLastGood())
        {
            _showToast?.Invoke(OpenVisionLanguageService.T("InternalError.RestoreDone"));
            Clear();
        }
        else
        {
            _showToast?.Invoke(OpenVisionLanguageService.T("InternalError.RestoreFailed"));
        }
    }

    private void Copy()
    {
        try
        {
            _copyText(DetailText);
        }
        catch (Exception)
        {
            // 클립보드는 다른 프로그램이 잡고 있으면 실패할 수 있다. 오류 패널이 또 오류를 내지 않도록 삼키고 알린다.
            _showToast?.Invoke(OpenVisionLanguageService.T("InternalError.CopyFailed"));
            return;
        }
        _showToast?.Invoke(OpenVisionLanguageService.T("InternalError.Copied"));
    }
}
