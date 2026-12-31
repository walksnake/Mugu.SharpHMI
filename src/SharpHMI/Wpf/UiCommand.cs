using System.Windows.Input;

namespace Mugu.SharpHMI.Wpf;

/// <summary>命令发起前复核动态条件，避免使用过期的页面状态。</summary>
public sealed class UiCommand(Action<object?> execute, Func<bool>? allowed = null) : ICommand
{
    /// <summary>触发瞬间重新读取联动条件。</summary>
    public bool CanExecute(object? parameter) => allowed?.Invoke() ?? true;
    /// <summary>即使由自动化直接调用也不能跳过授权。</summary>
    public void Execute(object? parameter)
    {
        if (CanExecute(parameter)) execute(parameter);
    }
    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }
}
