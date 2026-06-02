using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace CyberWearLauncher.ViewModels;

public sealed class AsyncRelayCommand : ICommand
{
    private readonly Func<object?, CancellationToken, Task> _execute;
    private readonly Func<object?, bool>? _canExecute;
    private readonly Dispatcher _dispatcher;
    private int _isExecuting;

    public AsyncRelayCommand(
        Func<object?, CancellationToken, Task> execute,
        Func<object?, bool>? canExecute = null)
    {
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
        _canExecute = canExecute;
        _dispatcher = Application.Current?.Dispatcher
            ?? throw new InvalidOperationException("WPF Application.Dispatcher nicht verfügbar.");
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) =>
        Interlocked.CompareExchange(ref _isExecuting, 0, 0) == 0 &&
        (_canExecute?.Invoke(parameter) ?? true);

    public async void Execute(object? parameter)
    {
        if (Interlocked.CompareExchange(ref _isExecuting, 1, 0) != 0)
        {
            return;
        }

        RaiseCanExecuteChanged();

        try
        {
            using var cts = new CancellationTokenSource();
            await _execute(parameter, cts.Token).ConfigureAwait(true);
        }
        finally
        {
            Interlocked.Exchange(ref _isExecuting, 0);
            RaiseCanExecuteChanged();
        }
    }

    public void RaiseCanExecuteChanged()
    {
        if (_dispatcher.CheckAccess())
        {
            CanExecuteChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        _dispatcher.BeginInvoke(
            () => CanExecuteChanged?.Invoke(this, EventArgs.Empty),
            DispatcherPriority.DataBind);
    }
}
