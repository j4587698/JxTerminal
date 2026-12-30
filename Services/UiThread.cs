using System;
using System.Threading.Tasks;
using AwAUI.Threading;
using AwAUI.UI;

namespace JxTerminal.Services;

/// <summary>
/// Marshals work onto the AwAUI UI thread. Sessions, ping probes and sync run on background threads,
/// while reactive state and the terminal backend must only be touched on the UI thread.
/// </summary>
public static class UiThread
{
    /// <summary>The UI dispatcher (set once by <see cref="JxApp"/> during initialization).</summary>
    public static IDispatcher? Dispatcher => Reactive.DefaultDispatcher;

    /// <summary>True on the UI thread, and also when no dispatcher exists yet (startup, unit tests).</summary>
    public static bool CheckAccess() => Dispatcher?.CheckAccess() ?? true;

    /// <summary>Queues <paramref name="action"/> on the UI thread (runs inline when there is no dispatcher).</summary>
    public static void Post(Action action)
    {
        if (Dispatcher is { } d) d.Post(action);
        else action();
    }

    /// <summary>Runs <paramref name="action"/> immediately on the UI thread, otherwise queues it.</summary>
    public static void Run(Action action)
    {
        if (CheckAccess()) action();
        else Post(action);
    }

    public static Task InvokeAsync(Action action)
    {
        if (CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            try { action(); tcs.TrySetResult(); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });
        return tcs.Task;
    }

    public static Task<T> InvokeAsync<T>(Func<T> func)
    {
        if (CheckAccess()) return Task.FromResult(func());

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(() =>
        {
            try { tcs.TrySetResult(func()); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });
        return tcs.Task;
    }

    public static Task InvokeAsync(Func<Task> func)
    {
        if (CheckAccess()) return func();

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(async () =>
        {
            try { await func(); tcs.TrySetResult(); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });
        return tcs.Task;
    }

    public static Task<T> InvokeAsync<T>(Func<Task<T>> func)
    {
        if (CheckAccess()) return func();

        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        Post(async () =>
        {
            try { tcs.TrySetResult(await func()); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });
        return tcs.Task;
    }
}
