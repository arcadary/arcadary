using System.Collections.Concurrent;

namespace Arcadary.Core;

// For cores whose snapshot restoration may advance or alter gameplay, hand off the running emulator.
// It stays on its original thread, with one synchronous command at a time.
internal sealed class LiveReplayWorker
{
    private readonly BlockingCollection<Action> _commands = new();

    internal Task<NesSavepoint> Prepare(Func<NesSavepoint> replay)
    {
        var ready = new TaskCompletionSource<NesSavepoint>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = Task.Factory.StartNew(() =>
        {
            try
            {
                ready.SetResult(replay());
                foreach (var command in _commands.GetConsumingEnumerable())
                    command();
            }
            catch (OperationCanceledException error) { ready.TrySetCanceled(error.CancellationToken); }
            catch (Exception error) { ready.TrySetException(error); }
            finally { _commands.Dispose(); }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        return ready.Task;
    }

    internal T Run<T>(Func<T> command)
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _commands.Add(() =>
        {
            try { result.SetResult(command()); }
            catch (Exception error) { result.SetException(error); }
        });
        return result.Task.GetAwaiter().GetResult();
    }

    internal void Close(Action dispose) => Run(() =>
    {
        try { dispose(); }
        finally { _commands.CompleteAdding(); }
        return true;
    });
}
