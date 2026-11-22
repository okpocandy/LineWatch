using System.Collections.Concurrent;
using LineWatch.Server;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.UseUrls(builder.Configuration["urls"] ?? "http://127.0.0.1:5080");
var app = builder.Build();
var latest = new ConcurrentDictionary<string, ReceivedCellState>(StringComparer.Ordinal);
var journal = new CellEventJournal(Path.GetFullPath(builder.Configuration["EventFile"]
    ?? Path.Combine(app.Environment.ContentRootPath, "Logs", "events.jsonl")));
var commands = new CellCommandStore(journal);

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

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapGet("/api/cells/{cellId}/state", (string cellId) =>
    latest.TryGetValue(cellId, out var state) ? (IResult)Results.Ok(state)
        : Results.NotFound(new { error = "아직 수신한 셀 상태가 없습니다." }));
app.MapPost("/api/cells/{cellId}/state", (string cellId, CellSnapshot snapshot) =>
{
    if (!CellSnapshot.ValidId(cellId)) return (IResult)Results.BadRequest(new { error = "앞뒤 공백 없는 셀 ID가 필요합니다." });
    var error = snapshot.Validate();
    if (error != null) return Results.BadRequest(new { error });
    var received = new ReceivedCellState(cellId, DateTimeOffset.UtcNow, snapshot);
    latest[cellId] = received;
    return Results.Ok(received);
});

app.MapPost("/api/cells/{cellId}/commands", (string cellId, CommandRequest request) =>
{
    var error = request.Validate();
    if (error != null) return (IResult)Results.BadRequest(new { error });
    if (!latest.ContainsKey(cellId)) return Results.NotFound(new { error = "상태를 수신한 셀에만 명령을 전달합니다." });
    if (!commands.TrySubmit(cellId, request, out var command, out bool created))
        return Results.Conflict(new { error = "같은 명령 ID를 다른 동작에 사용할 수 없습니다.", command });
    return created ? Results.Accepted($"/api/cells/{Uri.EscapeDataString(cellId)}/commands/{command.CommandId:D}", command) : Results.Ok(command);
});
app.MapGet("/api/cells/{cellId}/commands/pending", (string cellId) =>
    latest.ContainsKey(cellId) ? (IResult)Results.Ok(commands.Pending(cellId))
        : Results.NotFound(new { error = "아직 수신한 셀 상태가 없습니다." }));
app.MapGet("/api/cells/{cellId}/commands/{commandId:guid}", (string cellId, Guid commandId) =>
    commands.Get(cellId, commandId) is { } command ? (IResult)Results.Ok(command)
        : Results.NotFound(new { error = "등록된 명령이 없습니다." }));
app.MapPost("/api/cells/{cellId}/commands/{commandId:guid}/result", (string cellId, Guid commandId, CommandResultRequest result) =>
{
    var error = result.Validate();
    if (error != null) return (IResult)Results.BadRequest(new { error });
    if (!commands.TryReport(cellId, commandId, result, out var command))
        return command == null ? Results.NotFound(new { error = "등록된 명령이 없습니다." })
            : Results.Conflict(new { error = "이미 보고된 실행 결과를 바꿀 수 없습니다.", command });
    return Results.Ok(command);
});

app.Run();
