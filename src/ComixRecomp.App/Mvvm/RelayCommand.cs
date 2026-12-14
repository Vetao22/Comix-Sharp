using System.Windows.Input;

namespace ComixRecomp.App.Mvvm;

public sealed class RelayCommand : ICommand
{
    private readonly Action<object?> _exec;
    private readonly Func<object?, bool>? _canExec;

    public RelayCommand(Action exec, Func<bool>? canExec = null)
        : this(_ => exec(), canExec is null ? null : _ => canExec()) { }

    public RelayCommand(Action<object?> exec, Func<object?, bool>? canExec = null)
    {
        _exec = exec;
        _canExec = canExec;
    }

    public event EventHandler? CanExecuteChanged;
    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    public bool CanExecute(object? parameter) => _canExec?.Invoke(parameter) ?? true;
    public void Execute(object? parameter) => _exec(parameter);
}

public sealed class AsyncRelayCommand : ICommand
{
    private readonly Func<object?, Task> _exec;
    private readonly Func<object?, bool>? _canExec;
    private bool _running;

    public AsyncRelayCommand(Func<Task> exec, Func<bool>? canExec = null)
        : this(_ => exec(), canExec is null ? null : _ => canExec()) { }

    public AsyncRelayCommand(Func<object?, Task> exec, Func<object?, bool>? canExec = null)
    {
        _exec = exec;
        _canExec = canExec;
    }

    public event EventHandler? CanExecuteChanged;
    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    public bool CanExecute(object? parameter) => !_running && (_canExec?.Invoke(parameter) ?? true);

    public async void Execute(object? parameter)
    {
        if (!CanExecute(parameter)) return;
        _running = true;
        RaiseCanExecuteChanged();
        try { await _exec(parameter); }
        finally { _running = false; RaiseCanExecuteChanged(); }
    }
}
