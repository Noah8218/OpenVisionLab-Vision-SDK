#nullable enable
using System;
using System.Threading.Tasks;
using System.Windows.Input;

namespace OpenVisionLab.FrameReplay.Commands;

internal sealed class AsyncCommand(Func<Task> execute, Func<bool> canExecute, Action<Exception> failure) : ICommand
{
    private bool executing;
    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => !executing && canExecute();
    public async void Execute(object? parameter) => await ExecuteAsync();
    internal async Task ExecuteAsync()
    {
        if (!CanExecute(null)) return;
        executing = true; Notify();
        try { await execute(); }
        catch (Exception error) { failure(error); }
        finally { executing = false; Notify(); }
    }
    internal void Notify() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
