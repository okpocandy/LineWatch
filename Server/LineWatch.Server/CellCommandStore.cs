namespace LineWatch.Server;

public sealed record CommandRequest(Guid? CommandId, string? Action)
{
    public string? Validate() => CommandId is null || CommandId == Guid.Empty ? "비어 있지 않은 GUID 명령 ID가 필요합니다."
        : Action is not ("Start" or "Pause" or "Stop") ? "명령은 Start/Pause/Stop만 허용합니다." : null;
}
public sealed record CommandResultRequest(bool? Succeeded, string? Reason)
{
    public string? Validate() => Succeeded is null ? "실행 결과 succeeded가 필요합니다."
        : Succeeded == false && string.IsNullOrWhiteSpace(Reason) ? "실행 거부 사유가 필요합니다." : null;
}
public sealed record CellCommand(string CellId, Guid CommandId, string Action, long Sequence, DateTimeOffset RequestedAtUtc,
    string Status, DateTimeOffset? CompletedAtUtc = null, string? ResultReason = null);

// Delivery receipts only. Unity remains responsible for final admission and execution.
public sealed class CellCommandStore(CellEventJournal journal)
{
    private readonly object gate = new();
    private readonly Dictionary<(string CellId, Guid CommandId), CellCommand> commands = new();
    private long sequence;

    public bool TrySubmit(string cellId, CommandRequest request, out CellCommand command, out bool created)
    {
        lock (gate)
        {
            created = false;
            if (commands.TryGetValue((cellId, request.CommandId!.Value), out command!))
                return command.Action == request.Action;
            command = new CellCommand(cellId, request.CommandId.Value, request.Action!, sequence + 1, DateTimeOffset.UtcNow, "Pending");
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
        lock (gate) return commands.Values.Where(c => c.CellId == cellId && c.Status == "Pending").OrderBy(c => c.Sequence).ToArray();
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
