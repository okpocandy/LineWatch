using LineWatch.Server;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(builder.Configuration["urls"] ?? "http://127.0.0.1:5080");
var app = builder.Build();
var journal = new CellEventJournal(Path.GetFullPath(builder.Configuration["EventFile"]
    ?? Path.Combine(app.Environment.ContentRootPath, "Logs", "events.jsonl")));
var serverInstanceId = Guid.NewGuid();
var states = new CellStateStore(serverInstanceId);
var commands = new CellCommandStore(journal, serverInstanceId);

app.Use(async (context, next) =>
{
    try { await next(context); }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
    {
        app.Logger.LogError(ex, "Event journal access failed.");
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        await context.Response.WriteAsJsonAsync(new { error = "이벤트 기록을 이용할 수 없습니다. 잠시 후 재시도하세요." });
    }
});

app.MapGet("/api/cells/{cellId}/events", (string cellId, int? limit) =>
    limit is < 1 or > 100 ? (IResult)Results.BadRequest(new { error = "limit는 1~100이어야 합니다." })
        : Results.Ok(journal.Recent(cellId, limit ?? 20)));

app.MapGet("/health", () => Results.Ok(new { status = "ok", serverInstanceId }));
app.MapGet("/api/cells/{cellId}/state/freshness", (string cellId) =>
    states.Freshness(cellId) is { } freshness ? (IResult)Results.Ok(freshness)
        : Results.NotFound(new { error = "아직 수신한 셀 상태가 없습니다." }));
app.MapGet("/api/cells/{cellId}/state", (string cellId) =>
    states.Get(cellId) is { } state ? (IResult)Results.Ok(state)
        : Results.NotFound(new { error = "아직 수신한 셀 상태가 없습니다.", serverInstanceId, revision = 0 }));
app.MapPost("/api/cells/{cellId}/state", (string cellId, CellSnapshot snapshot) =>
{
    if (!CellSnapshot.ValidId(cellId)) return (IResult)Results.BadRequest(new { error = "앞뒤 공백 없는 셀 ID가 필요합니다." });
    var error = snapshot.Validate();
    if (error != null) return Results.BadRequest(new { error });
    if (!states.TryReceive(cellId, snapshot, out var received))
        return Results.Conflict(new { error = "이전 서버 또는 오래된 상태 버전입니다. 다시 조회한 뒤 현재 상태를 새로 보내세요." });
    return Results.Ok(received);
});

app.MapPost("/api/cells/{cellId}/commands", (string cellId, CommandRequest request) =>
{
    var error = request.Validate();
    if (error != null) return (IResult)Results.BadRequest(new { error });
    if (request.ServerInstanceId != serverInstanceId) return Results.Conflict(new { error = "이전 서버 실행의 명령은 접수하지 않습니다." });
    if (commands.Get(cellId, request.CommandId!.Value) is { } existing)
        return existing.Action == request.Action && existing.SessionId == request.SessionId ? Results.Ok(existing)
            : Results.Conflict(new { error = "같은 명령 ID의 동작·연결 세션을 바꿀 수 없습니다.", command = existing });
    if (states.Get(cellId) is not { } state) return Results.NotFound(new { error = "상태를 수신한 셀에만 명령을 전달합니다." });
    if (state.Snapshot.SessionId == null || state.Snapshot.SessionId != request.SessionId)
        return Results.Conflict(new { error = "최신 연결 세션의 새 명령이 필요합니다." });
    if (!commands.TrySubmit(cellId, request, out var command, out bool created))
        return Results.Conflict(new { error = "같은 명령 ID를 다른 동작에 사용할 수 없습니다.", command });
    return created ? Results.Accepted($"/api/cells/{Uri.EscapeDataString(cellId)}/commands/{command.CommandId:D}", command) : Results.Ok(command);
});
app.MapGet("/api/cells/{cellId}/commands/pending", (string cellId) =>
    states.Get(cellId) != null ? (IResult)Results.Ok(commands.Pending(cellId))
        : Results.NotFound(new { error = "아직 수신한 셀 상태가 없습니다." }));
app.MapGet("/api/cells/{cellId}/commands/{commandId:guid}", (string cellId, Guid commandId) =>
    commands.Get(cellId, commandId) is { } command ? (IResult)Results.Ok(command)
        : Results.NotFound(new { error = "등록된 명령이 없습니다." }));
app.MapPost("/api/cells/{cellId}/commands/{commandId:guid}/result", (string cellId, Guid commandId, CommandResultRequest result) =>
{
    var error = result.Validate();
    if (error != null) return (IResult)Results.BadRequest(new { error });
    if (result.ServerInstanceId != serverInstanceId) return Results.Conflict(new { error = "이전 서버 실행의 결과는 보고할 수 없습니다." });
    if (!commands.TryReport(cellId, commandId, result, out var command))
        return command == null ? Results.NotFound(new { error = "등록된 명령이 없습니다." })
            : Results.Conflict(new { error = "이미 보고된 실행 결과를 바꿀 수 없습니다.", command });
    return Results.Ok(command);
});

app.Run();
