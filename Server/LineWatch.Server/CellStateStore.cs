using System.Diagnostics;

namespace LineWatch.Server;

// Compare and commit under one lock; a delayed writer cannot replace a newer receipt.
public sealed class CellStateStore(Guid serverInstanceId)
{
    public const double StaleAfterSeconds = 5;
    private readonly object gate = new();
    private readonly Dictionary<string, ReceivedCellState> latest = new(StringComparer.Ordinal);

    public ReceivedCellState? Get(string cellId)
    { lock (gate) return latest.GetValueOrDefault(cellId); }

    public StateFreshness? Freshness(string cellId)
    {
        lock (gate)
        {
            if (!latest.TryGetValue(cellId, out var state)) return null;
            double age = Math.Max(0, Stopwatch.GetElapsedTime(state.ReceivedTimestamp).TotalSeconds);
            return new StateFreshness(state.ServerInstanceId, state.Revision, state.ReceivedAtUtc, age, age >= StaleAfterSeconds, StaleAfterSeconds);
        }
    }

    public bool TryReceive(string cellId, CellSnapshot snapshot, out ReceivedCellState? state)
    {
        lock (gate)
        {
            latest.TryGetValue(cellId, out state);
            long revision = state?.Revision ?? 0;
            if (snapshot.ExpectedServerInstanceId != serverInstanceId || snapshot.ExpectedRevision != revision) return false;
            state = new ReceivedCellState(cellId, DateTimeOffset.UtcNow, snapshot, serverInstanceId, revision + 1, Stopwatch.GetTimestamp());
            latest[cellId] = state;
            return true;
        }
    }
}
public sealed record StateFreshness(Guid ServerInstanceId, long Revision, DateTimeOffset ReceivedAtUtc, double AgeSeconds,
    bool IsStale, double StaleAfterSeconds);
