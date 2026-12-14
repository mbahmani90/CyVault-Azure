namespace CyVault.Api.Stock.Data;

/// <summary>
/// Keeps Finnhub calls under its free tier's limit (60 a minute): at most <c>callsPerMinute</c>
/// calls start in any 60-second window, and a call that would go over waits for the oldest one to
/// leave the window. One instance is shared by every Finnhub call in the app.
/// </summary>
/// <param name="delay">Waits; the tests pass one that records the waits and moves a fake clock.</param>
public sealed class FinnhubThrottle(
    int callsPerMinute, TimeProvider clock, Func<TimeSpan, CancellationToken, Task>? delay = null)
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly Queue<DateTimeOffset> started = new();
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Func<TimeSpan, CancellationToken, Task> delay = delay ?? ((wait, ct) => Task.Delay(wait, clock, ct));
    private readonly int limit = callsPerMinute > 0
        ? callsPerMinute
        : throw new ArgumentOutOfRangeException(nameof(callsPerMinute), "Must be above zero.");

    public TimeProvider Clock => clock;

    /// <summary>Waits until one more call fits in the window, and counts it.</summary>
    public async Task WaitAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            while (true)
            {
                var now = clock.GetUtcNow();
                while (started.Count > 0 && now - started.Peek() >= Window) started.Dequeue();
                if (started.Count < limit)
                {
                    started.Enqueue(now);
                    return;
                }
                await delay(started.Peek() + Window - now, cancellationToken);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Waits without counting a call, as after a 429.</summary>
    public Task PauseAsync(TimeSpan wait, CancellationToken cancellationToken) => delay(wait, cancellationToken);
}
