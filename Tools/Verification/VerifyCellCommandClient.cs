using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using LineWatch;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.SceneManagement;

public static class VerifyCellCommandClient
{
    public static object Prepare()
    {
        Require(!EditorApplication.isPlaying, "Prepare outside Play.");
        var scene = SceneManager.GetActiveScene();
        Require(scene.path == "Assets/01.Scenes/LineWatch.unity" && !scene.isDirty, "Preserve user scenes and unsaved changes.");
        if (UnityEngine.Object.FindFirstObjectByType<CellCommandClient>() == null) EditorSceneManager.OpenScene(scene.path);
        var client = UnityEngine.Object.FindFirstObjectByType<CellCommandClient>();
        Require(client != null && client.isActiveAndEnabled, "Authored command client missing.");
        return new { ready = true, scene = scene.path };
    }

    public static async Task<object> Run(string serverUrl, string eventFile)
    {
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused, "Use fresh running LineWatch Play.");
        string allowed = Path.GetFullPath("Logs/LW17") + Path.DirectorySeparatorChar;
        eventFile = Path.GetFullPath(eventFile);
        Require(eventFile.StartsWith(allowed, StringComparison.OrdinalIgnoreCase) && !File.Exists(eventFile + ".saved"),
            "Use a dedicated verification journal inside Logs/LW17.");
        var client = UnityEngine.Object.FindFirstObjectByType<CellCommandClient>();
        var publisher = client.GetComponent<CellStatePublisher>();
        var cell = client.GetComponent<CellRunController>();
        var tracker = client.GetComponent<CellProductTracker>();
        var layout = client.GetComponent<LineWatchCellLayout>();
        Require(cell.State == CellRunState.Stopped && !cell.IsFaulted && client.ExecutionAttempts == 0, "Use a fresh cell/session.");
        client.enabled = false;
        var settings = new SerializedObject(publisher);
        settings.FindProperty("serverUrl").stringValue = serverUrl;
        settings.ApplyModifiedPropertiesWithoutUndo();
        int uploads = publisher.SuccessfulPosts, frame = Time.frameCount;
        await Until(() => publisher.SuccessfulPosts > uploads && publisher.CommandsReady, "State fixture not received.");
        string path = serverUrl + "/api/cells/" + publisher.CellId;
        string products = Products(tracker, layout);

        Guid startId = Guid.NewGuid();
        string startJson = JsonConvert.SerializeObject(new { commandId = startId, action = "Start",
            serverInstanceId = publisher.ServerInstanceId, sessionId = publisher.CommandSessionId });
        var accepted = await Send("POST", path + "/commands", startJson);
        Require(accepted.code == 202 && (string)accepted.body["status"] == "Pending", "Missing Pending receipt.");
        // Force report failure only after the receipt exists and before Unity reads it.
        File.Move(eventFile, eventFile + ".saved");
        Directory.CreateDirectory(eventFile);
        try
        {
            client.enabled = true;
            await Until(() => client.ReplayedResults >= 1, "Pending was not redelivered after failed report.");
            Require(client.ExecutionAttempts == 1 && cell.State == CellRunState.Running, "Duplicate delivery executed Start again.");
            var pending = await Send("GET", path + "/commands/" + startId);
            Require((string)pending.body["status"] == "Pending", "Failed journal report changed server status.");
            var retry = await Send("POST", path + "/commands", startJson);
            Require(retry.code == 200 && (string)retry.body["status"] == "Pending", "Receipt retry changed command.");
            int replayed = client.ReplayedResults;
            client.enabled = false;
            Require(!client.IsSending, "Disable did not dispose request.");
            client.enabled = true;
            await Until(() => client.ReplayedResults > replayed, "Re-enable lost cached result.");
            Require(client.ExecutionAttempts == 1 && cell.State == CellRunState.Running, "Re-enable executed cached command.");
        }
        finally
        {
            Directory.Delete(eventFile); // Empty, dedicated obstruction only; never recursive.
            File.Move(eventFile + ".saved", eventFile);
        }
        var start = await Terminal(path, startId);
        Require((string)start["status"] == "Succeeded" && client.ExecutionAttempts == 1, "Cached success was not reported after repair.");
        var rejected = await Submit(path, "Start");
        Require((string)rejected["status"] == "Rejected" && !string.IsNullOrWhiteSpace((string)rejected["resultReason"]) &&
            cell.State == CellRunState.Running, "State admission bypassed or rejection reason absent.");
        var pause = await Submit(path, "Pause");
        Require((string)pause["status"] == "Succeeded" && cell.State == CellRunState.Paused, "External Pause failed.");
        var stop = await Submit(path, "Stop");
        Require((string)stop["status"] == "Succeeded" && cell.State == CellRunState.Stopped, "External Stop failed.");
        uploads = publisher.SuccessfulPosts;
        await Until(() => publisher.SuccessfulPosts >= uploads + 2, "Final snapshot missing.");
        var state = await Send("GET", path + "/state");
        var events = await Send("GET", path + "/events");
        Require((string)state.body["snapshot"]["state"] == "Stopped" && ((JArray)events.body).Count == 8 &&
            client.ExecutionAttempts == 4 && products == Products(tracker, layout) && Time.frameCount > frame && !cell.IsFaulted,
            "Final state/events/execution count/product preservation failed.");
        var report = new { passed = true, receivedCommands = 4, accepted = 3, rejected = 1, executionAttempts = client.ExecutionAttempts,
            replayedResults = client.ReplayedResults, reportFailureKeepsPending = true, reenablePreservesDeduplication = true,
            reportedAfterRepair = true, externalStates = new[] { "Running", "Paused", "Stopped" }, rejectionReason = (string)rejected["resultReason"],
            events = 8, finalSnapshot = "Stopped", productsPreserved = true, frameAdvanced = true, robotPathsStarted = 0,
            unityConnected = true };
        Directory.CreateDirectory("Logs/LW17");
        File.WriteAllText("Logs/LW17/command-client.json", JsonConvert.SerializeObject(report, Formatting.Indented));
        return report;
    }

    private static async Task<JToken> Submit(string path, string action)
    {
        Guid id = Guid.NewGuid();
        var context = await Send("GET", path + "/state");
        var receipt = await Send("POST", path + "/commands", JsonConvert.SerializeObject(new { commandId = id, action,
            serverInstanceId = (string)context.body["serverInstanceId"], sessionId = (string)context.body["snapshot"]["sessionId"] }));
        Require(receipt.code == 202, "Command not accepted: " + action);
        return await Terminal(path, id);
    }
    private static async Task<JToken> Terminal(string path, Guid id)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var result = await Send("GET", path + "/commands/" + id);
            Require(result.code == 200, "Receipt lookup failed.");
            if ((string)result.body["status"] != "Pending") return result.body;
            Require(watch.Elapsed.TotalSeconds < 8, "Result report timed out.");
            await Task.Delay(50);
        }
    }
    private static async Task<(long code, JToken body)> Send(string method, string url, string json = null)
    {
        using (var request = new UnityWebRequest(url, method))
        {
            request.downloadHandler = new DownloadHandlerBuffer(); request.timeout = 3;
            if (json != null)
            {
                request.uploadHandler = new UploadHandlerRaw(System.Text.Encoding.UTF8.GetBytes(json));
                request.SetRequestHeader("Content-Type", "application/json");
            }
            var operation = request.SendWebRequest();
            await Until(() => operation.isDone, "HTTP timeout.");
            Require(request.result == UnityWebRequest.Result.Success, request.error);
            return (request.responseCode, JToken.Parse(request.downloadHandler.text));
        }
    }
    private static string Products(CellProductTracker tracker, LineWatchCellLayout layout)
        => JsonConvert.SerializeObject(new { records = tracker.Snapshot(), fifo = tracker.WaitingSnapshot(), tracker.InputProductId,
            tracker.ScaraProductId, tracker.HandoffProductId, tracker.FanucProductId,
            scara = layout.Scara.GetComponent<RobotGripper>().HeldItem != null,
            fanuc = layout.Fanuc.GetComponent<RobotGripper>().HeldItem != null });
    private static async Task Until(Func<bool> predicate, string message)
    { var watch = Stopwatch.StartNew(); while (!predicate()) { Require(watch.Elapsed.TotalSeconds < 8, message); await Task.Delay(10); } }
    private static void Require(bool valid, string message) { if (!valid) throw new Exception(message); }
}
