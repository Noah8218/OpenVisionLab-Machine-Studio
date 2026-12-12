using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace OpenVisionLab.MachineStudio.Modules.Commissioning;

/// <summary>모듈 화면 모델의 바탕. 셸의 ViewModelBase는 앱 어셈블리 안에 있어 모듈이 쓰지 않는다.</summary>
public abstract class ViewModelBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string propertyName = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    /// <summary>속성 이름을 빈 글로 알려 이 화면 모델에 걸린 바인딩을 모두 다시 읽게 한다(언어를 바꿀 때).</summary>
    internal void RaiseAllPropertiesChanged() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));

    protected void OnPropertyChanged([CallerMemberName] string propertyName = "") =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
