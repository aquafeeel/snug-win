using System;
using System.Threading;
using System.Threading.Tasks;

namespace SnugWin.Core.Support;

public sealed class SerialLane
{
    private Task _tail = Task.CompletedTask;
    private int _queuedCoalesced;

    public Task Run(Func<Task> operation)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var previous = Interlocked.Exchange(ref _tail, gate.Task);
        _ = ExecuteAsync(previous, operation, gate);
        return gate.Task;
    }

    public Task RunCoalesced(Func<Task> operation)
    {
        if (Interlocked.CompareExchange(ref _queuedCoalesced, 1, 0) != 0)
            return Volatile.Read(ref _tail);

        return Run(async () =>
        {
            Interlocked.Exchange(ref _queuedCoalesced, 0);
            await operation().ConfigureAwait(false);
        });
    }

    public async Task DrainAsync()
    {
        while (true)
        {
            var current = Volatile.Read(ref _tail);
            await current.ConfigureAwait(false);
            if (ReferenceEquals(Volatile.Read(ref _tail), current)) return;
        }
    }

    private static async Task ExecuteAsync(Task previous, Func<Task> operation, TaskCompletionSource gate)
    {
        try
        {
            try
            {
                await previous.ConfigureAwait(false);
            }
            catch
            {
                // previous errors shouldn't break subsequent operations
            }
            await operation().ConfigureAwait(false);
            gate.TrySetResult();
        }
        catch (OperationCanceledException oce)
        {
            if (oce.CancellationToken.IsCancellationRequested)
                gate.TrySetCanceled(oce.CancellationToken);
            else
                gate.TrySetCanceled();
        }
        catch (Exception ex)
        {
            gate.TrySetException(ex);
        }
    }
}
