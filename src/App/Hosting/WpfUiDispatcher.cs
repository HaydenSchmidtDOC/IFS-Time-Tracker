using System.Windows.Threading;
using TimeTracker.Core;

namespace TimeTracker.App.Hosting;

public sealed class WpfUiDispatcher(Dispatcher dispatcher) : IUiDispatcher
{
    public bool CheckAccess() => dispatcher.CheckAccess();
    public void Post(Action action) => dispatcher.BeginInvoke(action);
    public Task<T> InvokeAsync<T>(Func<T> func) => dispatcher.InvokeAsync(func).Task;
}

/// <summary>1 s UI-thread tick. Normal priority, not DispatcherTimer's default Background: Background
/// sits below Render and Input, so continuous rendering (an animation, a slide) delayed the pill's
/// update by seconds at a time.</summary>
public sealed class DispatcherTickSource : ITickSource, IDisposable
{
    private readonly DispatcherTimer _timer;

    public DispatcherTickSource()
    {
        _timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Tick?.Invoke();
        _timer.Start();
    }

    public event Action? Tick;
    public void Dispose() => _timer.Stop();
}
