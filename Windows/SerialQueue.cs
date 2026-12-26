using System;
using System.Threading;
using System.Threading.Tasks;

/// Runs work one piece at a time, in order, off the main thread. Work that awaits something comes
/// back to the queue afterwards, so what it touches needs no locks.
sealed class SerialQueue {
    private readonly TaskScheduler scheduler = new ConcurrentExclusiveSchedulerPair().ExclusiveScheduler;

    public void Post(Action work) =>
        Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.None, scheduler);

    /// Runs work after a delay, unless the returned source is cancelled first.
    public CancellationTokenSource After(double seconds, Action work) {
        var cancellation = new CancellationTokenSource();
        Task.Delay(TimeSpan.FromSeconds(seconds), cancellation.Token).ContinueWith(_ => {
            // The delay may have ended just before it was cancelled.
            if (!cancellation.IsCancellationRequested) work();
        }, CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, scheduler);
        return cancellation;
    }
}
