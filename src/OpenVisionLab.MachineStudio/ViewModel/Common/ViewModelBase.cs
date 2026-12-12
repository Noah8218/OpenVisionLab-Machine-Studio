using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace OpenVisionLab.MachineStudio.ViewModel;

public abstract class ViewModelBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string propertyName = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    /// <summary>
    /// 속성 이름을 빈 글로 알려 이 뷰모델에 걸린 바인딩을 모두 다시 읽게 한다. 언어를 바꿀 때, 속성 읽기에서 현재 언어 글을 그때그때 만드는 글을 한꺼번에 갱신하는 데 쓴다.
    /// 목록 항목 객체가 만들어 둔 글은 이 알림으로 바뀌지 않으므로 그 항목은 목록 쪽에서 다시 만든다.
    /// </summary>
    internal void RaiseAllPropertiesChanged() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));

    protected void OnPropertyChanged([CallerMemberName] string propertyName = "")
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
