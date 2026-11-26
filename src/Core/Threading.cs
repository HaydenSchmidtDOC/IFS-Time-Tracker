namespace TimeTracker.Core;

/// <summary>The one bridge from background threads to the UI thread (ADR 0005). Services that
/// receive events off the UI thread re-raise them through this; view models never see another
/// thread. Tests use an inline implementation.</summary>
public interface IUiDispatcher
{
    bool CheckAccess();

    /// <summary>Queue <paramref name="action"/> on the UI thread and return immediately.</summary>
    void Post(Action action);

    /// <summary>Run <paramref name="func"/> on the UI thread and await its result.</summary>
    Task<T> InvokeAsync<T>(Func<T> func);
}

/// <summary>The app-wide once-a-second tick that repaints running timers; replaces per-window timers.</summary>
public interface ITickSource
{
    event Action? Tick;
}
