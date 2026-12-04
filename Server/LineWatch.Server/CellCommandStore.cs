using System.Diagnostics;
using System.Text.Json.Serialization;

namespace LineWatch.Server;

public sealed record CommandRequest(Guid? CommandId, string? Action, Guid? ServerInstanceId = null, Guid? SessionId = null)
{
    public string? Validate() => CommandId is null || CommandId == Guid.Empty ? "비어 있지 않은 GUID 명령 ID가 필요합니다."
        : Action is not ("Start" or "Pause" or "Resume" or "Stop") ? "명령은 Start/Pause/Resume/Stop만 허용합니다."
        : ServerInstanceId is null || ServerInstanceId == Guid.Empty || SessionId is null || SessionId == Guid.Empty
        ? "최신 상태 응답의 서버·연결 세션 ID가 필요합니다." : null;
}
public sealed record CommandResultRequest(bool? Succeeded, string? Reason, Guid? ServerInstanceId = null)
{
    public string? Validate() => Succeeded is null ? "실행 결과 succeeded가 필요합니다."
        : Succeeded == false && string.IsNullOrWhiteSpace(Reason) ? "실행 거부 사유가 필요합니다."
        : ServerInstanceId is null || ServerInstanceId == Guid.Empty ? "결과를 보고할 서버 실행 ID가 필요합니다." : null;
}
public sealed record CellCommand(string CellId, Guid CommandId, string Action, long Sequence, DateTimeOffset RequestedAtUtc,
    string Status, Guid ServerInstanceId, Guid SessionId, DateTimeOffset ExpiresAtUtc,
    DateTimeOffset? CompletedAtUtc = null, string? ResultReason = null, double? RemainingSeconds = null,
    [property: JsonIgnore] long AcceptedTimestamp = 0);

// Delivery receipts only. Unity remains responsible for final admission and execution.
public sealed class CellCommandStore(CellEventJournal journal, Guid serverInstanceId)
{
    public const double LifetimeSeconds = 5;
    private readonly object gate = new();
    private readonly Dictionary<(string CellId, Guid CommandId), CellCommand> commands = new();
    private long sequence;

    public bool TrySubmit(string cellId, CommandRequest request, out CellCommand command, out bool created)
    {
        lock (gate)
        {
            created = false;
            if (commands.TryGetValue((cellId, request.CommandId!.Value), out command!))
                return command.Action == request.Action && command.SessionId == request.SessionId;
            var now = DateTimeOffset.UtcNow;
            command = new CellCommand(cellId, request.CommandId.Value, request.Action!, sequence + 1, now, "Pending",
                serverInstanceId, request.SessionId!.Value, now.AddSeconds(LifetimeSeconds), AcceptedTimestamp: Stopwatch.GetTimestamp());
            journal.Append("CommandAccepted", command);
            commands.Add((cellId, command.CommandId), command);
            sequence = command.Sequence;
            created = true; return true;
        }
    }
    public CellCommand? Get(string cellId, Guid commandId)
    {
        lock (gate) return commands.GetValueOrDefault((cellId, commandId));
    }
    public CellCommand[] Pending(string cellId)
    {
        lock (gate) return commands.Values.Where(c => c.CellId == cellId && c.Status == "Pending").OrderBy(c => c.Sequence)
            .Select(c => c with { RemainingSeconds = Math.Max(0, LifetimeSeconds - Stopwatch.GetElapsedTime(c.AcceptedTimestamp).TotalSeconds) }).ToArray();
    }
    public bool TryReport(string cellId, Guid commandId, CommandResultRequest result, out CellCommand? command)
    {
        lock (gate)
        {
            if (!commands.TryGetValue((cellId, commandId), out command)) return false;
            string status = result.Succeeded == true ? "Succeeded" : "Rejected";
            if (command.Status != "Pending") return command.Status == status && command.ResultReason == result.Reason;
            command = command with { Status = status, CompletedAtUtc = DateTimeOffset.UtcNow, ResultReason = result.Reason };
            journal.Append("CommandResultReported", command);
            commands[(cellId, commandId)] = command;
            return true;
        }
    }
}
