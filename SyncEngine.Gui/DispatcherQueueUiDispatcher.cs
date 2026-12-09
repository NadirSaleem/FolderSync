using Microsoft.UI.Dispatching;

namespace FolderSync.Gui;

/// <summary>
/// The WinUI half of <see cref="IUiDispatcher"/>: the real dispatcher queue, captured on the
/// UI thread. This exists so the view models don't have to reference WinUI — see
/// <c>SyncEngine.ViewModels</c>.
/// </summary>
public sealed class DispatcherQueueUiDispatcher : IUiDispatcher
{
    private readonly DispatcherQueue _queue;

    /// <summary>
    /// Construct on the UI thread. <c>DispatcherQueue.GetForCurrentThread()</c> returns null
    /// anywhere else, and a null queue would turn every background status update into a
    /// NullReferenceException deep in a scan, so it is refused here where the cause is obvious.
    /// </summary>
    public DispatcherQueueUiDispatcher()
    {
        _queue = DispatcherQueue.GetForCurrentThread()
            ?? throw new InvalidOperationException(
                "No DispatcherQueue on this thread. Construct this on the UI thread.");
    }

    public bool HasThreadAccess => _queue.HasThreadAccess;

    public void Post(Action action) => _queue.TryEnqueue(() => action());
}
