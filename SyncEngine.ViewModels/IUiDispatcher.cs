namespace FolderSync.Gui;

/// <summary>
/// The one thing a view model genuinely needs from the UI framework: a way to get back onto
/// the thread that owns the bindings.
/// </summary>
/// <remarks>
/// Scans and copies run on a background thread but report progress by setting properties, and
/// a property set off the UI thread is a crash or a silently dropped update depending on when
/// it lands. WinUI's own answer is <c>DispatcherQueue</c>, which can only be obtained from the
/// UI thread of a running WinUI app — so depending on it directly made the view models
/// impossible to construct in a test. This interface is the seam: the GUI implements it over
/// <c>DispatcherQueue</c>, and a test implements it by running the callback immediately.
/// </remarks>
public interface IUiDispatcher
{
    /// <summary>
    /// True when the caller is already on the UI thread, so work can be done inline rather
    /// than posted.
    /// </summary>
    bool HasThreadAccess { get; }

    /// <summary>
    /// Queues <paramref name="action"/> to run on the UI thread. Returns without waiting for
    /// it, so callers must not depend on it having finished.
    /// </summary>
    void Post(Action action);
}

/// <summary>
/// An <see cref="IUiDispatcher"/> for code with no UI thread to get back to: it reports that
/// the caller already has access and runs everything inline. Used by tests, so a view model
/// can be driven without a WinUI app behind it.
/// </summary>
public sealed class ImmediateUiDispatcher : IUiDispatcher
{
    public bool HasThreadAccess => true;

    public void Post(Action action) => action();
}
