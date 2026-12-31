namespace Filmodex.Backup;

/// <summary>
/// Pilnuje, czy kopia się posuwa. Zawieszony udział sieciowy zatrzymuje wątek na zawsze i nie da się tego przerwać, dlatego każda operacja na folderze kopii
/// działa na własnym wątku, a program czeka na nią tylko tak długo, jak długo coś się dzieje.
/// </summary>
public sealed class Progress(TimeSpan patience)
{
    private long _last = Environment.TickCount64;

    public TimeSpan Patience => patience;

    public void Step() => Interlocked.Exchange(ref _last, Environment.TickCount64);

    /// <summary>Rzuca <see cref="BackupException"/> z kodem stalled, gdy przez cały ten czas nic się nie ruszyło. Wątek zostaje wtedy z zawieszoną operacją.</summary>
    public async Task<T> RunAsync<T>(Func<T> work, CancellationToken cancellationToken)
    {
        Step();
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        // W tle, żeby zawieszona operacja nie zatrzymała wyłączania programu.
        new Thread(() =>
        {
            try
            {
                done.TrySetResult(work());
            }
            catch (Exception exception)
            {
                done.TrySetException(exception);
            }
        }) { IsBackground = true, Name = "folder kopii" }.Start();
        return await WatchAsync(done.Task, cancellationToken);
    }

    public Task RunAsync(Action work, CancellationToken cancellationToken) => RunAsync(() =>
    {
        work();
        return true;
    }, cancellationToken);

    /// <summary>Czeka na pracę, która sama zgłasza postęp przez <see cref="Step"/>.</summary>
    public async Task<T> WatchAsync<T>(Task<T> work, CancellationToken cancellationToken)
    {
        while (true)
        {
            // Praca mogła się skończyć dokładnie wtedy, gdy minął czas. Liczy się jej wynik.
            if (work.IsCompleted) return await work;
            var left = patience - TimeSpan.FromMilliseconds(Environment.TickCount64 - Interlocked.Read(ref _last));
            if (left <= TimeSpan.Zero)
            {
                _ = work.ContinueWith(task => task.Exception, TaskContinuationOptions.OnlyOnFaulted);
                throw new BackupException("stalled", $"Przez {patience.TotalMinutes:0.#} min nic się nie zapisało");
            }

            try
            {
                return await work.WaitAsync(left, cancellationToken);
            }
            catch (TimeoutException)
            {
                // Następny obrót sprawdzi, czy praca się skończyła, posunęła czy stoi.
            }
        }
    }
}
