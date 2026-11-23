using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using LineWatch;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Networking;

public static class VerifyCommandSessions
{
    private const string Folder = "Logs/LW18";

    public static async Task<object> CurrentSession(string serverUrl, string eventFile)
    {
        var p = Publisher(); var client = p.GetComponent<CellCommandClient>(); var cell = p.GetComponent<CellRunController>();
        Require(cell.State == CellRunState.Stopped && !cell.IsFaulted && client.ExecutionAttempts == 0, "Use a fresh Play.");
        string products = Products(p);
        client.enabled = false;
        await Configure(p, serverUrl);
        string path = serverUrl + "/api/cells/" + p.CellId;

        var expired = await Submit(path, "Start");
        await Task.Delay(5200); // Real monotonic lifetime, no clock/command field injection.
        client.enabled = true;
        var expiryResult = await Terminal(path, expired.id);
        Require((string)expiryResult["status"] == "Rejected" && ((string)expiryResult["resultReason"]).Contains("5초") &&
            client.ExecutionAttempts == 0 && cell.State == CellRunState.Stopped, "Expired command executed.");

        client.enabled = false;
        await Ready(p);
        var oldConnection = await Submit(path, "Start");
        var oldSession = p.CommandSessionId;
        p.enabled = false; p.enabled = true;
        await Ready(p);
        Require(p.CommandSessionId != oldSession, "Reconnect did not rotate command session.");
        client.enabled = true;
        var connectionResult = await Terminal(path, oldConnection.id);
        Require((string)connectionResult["status"] == "Rejected" && ((string)connectionResult["resultReason"]).Contains("이전 연결") &&
            client.ExecutionAttempts == 0 && cell.State == CellRunState.Stopped, "Pre-reconnect Pending executed.");

        client.enabled = false;
        await Ready(p);
        var executed = await Submit(path, "Start");
        var executedSession = p.CommandSessionId;
        eventFile = Path.GetFullPath(eventFile);
        Require(eventFile.StartsWith(Path.GetFullPath(Folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
            File.Exists(eventFile) && !File.Exists(eventFile + ".saved"), "Use a dedicated verification journal.");
        File.Move(eventFile, eventFile + ".saved"); Directory.CreateDirectory(eventFile);
        try
        {
            client.enabled = true;
            await Until(() => client.ExecutionAttempts == 1 && client.ReplayedResults > 0, "Executed result was not retained after failed report.");
            await Task.Delay(5200);
            Require(client.ExecutionAttempts == 1 && cell.State == CellRunState.Running && p.CommandSessionId != executedSession,
                "Failed reports/reconnects repeated execution.");
        }
        finally { Directory.Delete(eventFile); File.Move(eventFile + ".saved", eventFile); }
        var executedResult = await Terminal(path, executed.id);
        Require((string)executedResult["status"] == "Succeeded" && client.ExecutionAttempts == 1,
            "Expiry/session guard overwrote the actual cached execution result.");
        Require(cell.TryExecute(CellRunCommand.Stop, out var error), error);
        Require(products == Products(p) && !cell.IsFaulted, "Policy changed product records or latched a cell fault.");

        client.enabled = false;
        await Ready(p);
        var restartPending = await Submit(path, "Start");
        Save("command-session-context.json", new { serverUrl, oldServerInstanceId = p.ServerInstanceId, pendingId = restartPending.id,
            oldSessionId = p.CommandSessionId });
        var report = new { passed = true, expiredRejected = true, preReconnectRejected = true,
            executedResultReportedAfterExpiry = true, executionAttempts = client.ExecutionAttempts,
            rejectedBeforeExecution = client.RejectedBeforeExecution, productsPreserved = true, oldPlayPending = restartPending.id };
        Save("command-session-current.json", report);
        return report;
    }

    public static async Task<object> AfterPlayRestart()
    {
        var context = LoadContext(); string server = (string)context["serverUrl"];
        var p = Publisher(); var client = p.GetComponent<CellCommandClient>(); var cell = p.GetComponent<CellRunController>();
        Require(client.ExecutionAttempts == 0 && cell.State == CellRunState.Stopped, "Use the second fresh Play.");
        await Configure(p, server);
        string path = server + "/api/cells/" + p.CellId;
        var previous = await Terminal(path, (Guid)context["pendingId"]);
        Require((string)previous["status"] == "Rejected" && ((string)previous["resultReason"]).Contains("이전 연결") &&
            p.CommandSessionId != (Guid)context["oldSessionId"] && client.ExecutionAttempts == 0, "Previous Play command executed.");
        var fresh = await Submit(path, "Start");
        var result = await Terminal(path, fresh.id);
        Require((string)result["status"] == "Succeeded" && cell.State == CellRunState.Running && client.ExecutionAttempts == 1,
            "Fresh command was not executable after new Play handshake.");
        Require(cell.TryExecute(CellRunCommand.Stop, out var error), error);
        context["oldRequestJson"] = fresh.json; context["oldResultId"] = fresh.id.ToString();
        context["oldServerInstanceId"] = p.ServerInstanceId.ToString();
        Save("command-session-context.json", context);
        var report = new { passed = true, previousPlayPendingRejected = true, freshCommandSucceeded = true, executionAttempts = 1 };
        Save("command-session-new-play.json", report);
        return report;
    }

    public static async Task<object> AfterServerRestart()
    {
        var context = LoadContext(); var p = Publisher();
        var client = p.GetComponent<CellCommandClient>(); var cell = p.GetComponent<CellRunController>();
        string products = Products(p); string path = p.ServerUrl + "/api/cells/" + p.CellId;
        await Until(() => p.CommandsReady && p.ServerInstanceId != (Guid)context["oldServerInstanceId"], "New server handshake not observed.");
        var oldRequest = await Send("POST", path + "/commands", (string)context["oldRequestJson"]);
        var oldResult = await Send("POST", path + "/commands/" + (string)context["oldResultId"] + "/result",
            JsonConvert.SerializeObject(new { succeeded = true, serverInstanceId = (Guid)context["oldServerInstanceId"] }));
        Require(oldRequest.code == 409 && oldResult.code == 409 && client.ExecutionAttempts == 1 && cell.State == CellRunState.Stopped,
            "Prior-server request/result was rebound to the new server.");
        var fresh = await Submit(path, "Start"); var result = await Terminal(path, fresh.id);
        Require((string)result["status"] == "Succeeded" && client.ExecutionAttempts == 2 && cell.State == CellRunState.Running,
            "Fresh new-server command failed.");
        Require(cell.TryExecute(CellRunCommand.Stop, out var error), error);
        Require(products == Products(p) && !cell.IsFaulted, "Restart protection changed products or caused cell fault.");
        var report = new { passed = true, priorServerCommand = 409, priorServerResult = 409, newServerCommandSucceeded = true,
            executionAttempts = client.ExecutionAttempts, productsPreserved = true, cellFaulted = false };
        Save("command-session-new-server.json", report);
        return report;
    }

    private static async Task Configure(CellStatePublisher p, string url)
    {
        int posts = p.SuccessfulPosts;
        var fields = new SerializedObject(p); fields.FindProperty("serverUrl").stringValue = url; fields.ApplyModifiedPropertiesWithoutUndo();
        await Until(() => p.SuccessfulPosts >= posts + 2 && p.CommandsReady, "State/session handshake timed out.");
    }
    private static Task Ready(CellStatePublisher p) => Until(() => p.CommandsReady, "Connection session was not acknowledged.");
    private static async Task<(Guid id, string json)> Submit(string path, string action)
    {
        var state = await Send("GET", path + "/state"); Guid id = Guid.NewGuid();
        string json = JsonConvert.SerializeObject(new { commandId = id, action, serverInstanceId = (string)state.body["serverInstanceId"],
            sessionId = (string)state.body["snapshot"]["sessionId"] });
        var result = await Send("POST", path + "/commands", json);
        Require(result.code == 202, "Command receipt failed: " + result.body);
        return (id, json);
    }
    private static async Task<JToken> Terminal(string path, Guid id)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var result = await Send("GET", path + "/commands/" + id);
            Require(result.code == 200, "Command lookup failed.");
            if ((string)result.body["status"] != "Pending") return result.body;
            Require(watch.Elapsed.TotalSeconds < 10, "Result reporting timed out."); await Task.Delay(50);
        }
    }
    private static async Task<(long code, JToken body)> Send(string method, string url, string json = null)
    {
        using (var request = new UnityWebRequest(url, method))
        {
            request.downloadHandler = new DownloadHandlerBuffer(); request.timeout = 3;
            if (json != null) { request.uploadHandler = new UploadHandlerRaw(System.Text.Encoding.UTF8.GetBytes(json)); request.SetRequestHeader("Content-Type", "application/json"); }
            var operation = request.SendWebRequest(); await Until(() => operation.isDone, "HTTP timeout.");
            Require(request.responseCode > 0, request.error);
            return (request.responseCode, JToken.Parse(request.downloadHandler.text));
        }
    }
    private static CellStatePublisher Publisher()
    { Require(EditorApplication.isPlaying && !EditorApplication.isPaused, "Use the dedicated verification Play."); return UnityEngine.Object.FindFirstObjectByType<CellStatePublisher>(); }
    private static string Products(CellStatePublisher p)
    { var t = p.GetComponent<CellProductTracker>(); return JsonConvert.SerializeObject(new { records = t.Snapshot(), fifo = t.WaitingSnapshot(), t.InputProductId, t.ScaraProductId, t.HandoffProductId, t.FanucProductId }); }
    private static JObject LoadContext() => JObject.Parse(File.ReadAllText(Folder + "/command-session-context.json"));
    private static async Task Until(Func<bool> condition, string message)
    { var watch = Stopwatch.StartNew(); while (!condition()) { Require(watch.Elapsed.TotalSeconds < 12, message); await Task.Delay(10); } }
    private static void Save(string name, object report)
    { Directory.CreateDirectory(Folder); File.WriteAllText(Folder + "/" + name, JsonConvert.SerializeObject(report, Formatting.Indented)); }
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
}
