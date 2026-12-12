using System.Windows.Input;

namespace OpenVisionLab.MachineStudio.Modules.Diagnostics;

/// <summary>모듈 화면의 명령. 실행 가능 여부는 WPF의 CommandManager 재조회를 따른다.</summary>
public sealed class RelayCommand(Action<object?> execute, Predicate<object?>? canExecute = null) : ICommand
{
    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    public bool CanExecute(object? parameter) => canExecute?.Invoke(parameter) ?? true;

    public void Execute(object? parameter) => execute(parameter);
}
