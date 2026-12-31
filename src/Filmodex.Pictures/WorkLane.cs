using System.Collections.Concurrent;

namespace Filmodex.Pictures;

/// <summary>
/// Kilka wątków na operacje, które mogą się zawiesić na zawsze. Kto czeka za długo, dostaje <see cref="TimeoutException"/>, a wątek zostaje z zawieszoną operacją.
/// Po takim przypadku przez chwilę odmawiamy od razu, żeby każda strona nie czekała od nowa.
/// </summary>
public sealed class WorkLane : IDisposable
{
    private static readonly TimeSpan Rest = TimeSpan.FromSeconds(10);
    private readonly BlockingCollection<Action> _queue = [];
    private readonly TimeSpan _patience;
    private readonly string _name;
    private readonly int _most;
    private int _started;
    private int _free;
    private long _closedUntil;

    public WorkLane(string name, int threads, TimeSpan patience) => (_name, _most, _patience) = (name, threads, patience);

    public async Task<T> RunAsync<T>(Func<T> work, CancellationToken cancellationToken)
    {
        if (Environment.TickCount64 < Interlocked.Read(ref _closedUntil)) throw new TimeoutException();
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var abandoned = false;
        _queue.Add(() =>
        {
            if (Volatile.Read(ref abandoned)) return;
            try
            {
                done.TrySetResult(work());
            }
            catch (Exception exception)
            {
                done.TrySetException(exception);
            }
        }, cancellationToken);
        StartThread();
        try
        {
            return await done.Task.WaitAsync(_patience, cancellationToken);
        }
        catch (TimeoutException)
        {
            Interlocked.Exchange(ref _closedUntil, Environment.TickCount64 + (long)Rest.TotalMilliseconds);
            throw;
        }
        finally
        {
            Volatile.Write(ref abandoned, true);
            // Nikt już nie odbierze błędu porzuconej operacji.
            _ = done.Task.ContinueWith(task => task.Exception, TaskContinuationOptions.OnlyOnFaulted);
        }
    }

    private void StartThread()
    {
        if (Volatile.Read(ref _free) > 0 || Volatile.Read(ref _started) >= _most) return;
        if (Interlocked.Increment(ref _started) > _most)
        {
            Interlocked.Decrement(ref _started);
            return;
        }

        // W tle, żeby zawieszona operacja nie zatrzymała wyłączania programu.
        new Thread(() =>
        {
            Interlocked.Increment(ref _free);
            foreach (var job in _queue.GetConsumingEnumerable())
            {
                Interlocked.Decrement(ref _free);
                job();
                Interlocked.Increment(ref _free);
            }
        }) { IsBackground = true, Name = _name }.Start();
    }

    public void Dispose() => _queue.CompleteAdding();
}
