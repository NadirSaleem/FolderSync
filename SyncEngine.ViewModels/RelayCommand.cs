using System.Windows.Input;

namespace FolderSync.Gui;

/// <summary>
/// Small ICommand implementation so buttons can bind to view-model methods
/// without pulling in a full MVVM framework for a project this size.
/// </summary>
public sealed class RelayCommand : ICommand
{
    private readonly Func<Task> _executeAsync;
    private readonly Func<bool>? _canExecute;
    private bool _isExecuting;

    public RelayCommand(Func<Task> executeAsync, Func<bool>? canExecute = null)
    {
        _executeAsync = executeAsync;
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) =>
        !_isExecuting && (_canExecute?.Invoke() ?? true);

    /// <summary>
    /// ICommand forces <c>void</c>, which means nothing can wait for the work or observe it
    /// failing. The real body is <see cref="ExecuteAsync"/>.
    /// </summary>
    public async void Execute(object? parameter) => await ExecuteAsync();

    /// <summary>
    /// What <see cref="Execute"/> delegates to. Tests await this so they can assert on the
    /// finished state instead of racing it.
    /// </summary>
    public async Task ExecuteAsync()
    {
        _isExecuting = true;
        RaiseCanExecuteChanged();
        try
        {
            await _executeAsync();
        }
        finally
        {
            _isExecuting = false;
            RaiseCanExecuteChanged();
        }
    }

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
