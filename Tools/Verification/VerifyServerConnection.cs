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
using UnityEngine.UIElements;

public static class VerifyServerConnection
{
    private const string Folder = "Logs/LW18";

    public static async Task<object> Connected(string serverUrl)
    {
        var p = Publisher();
        var cell = p.GetComponent<CellRunController>();
        Require(cell.State == CellRunState.Stopped && !cell.IsFaulted, "Use a fresh LineWatch Play.");
        var fields = new SerializedObject(p);
        fields.FindProperty("serverUrl").stringValue = serverUrl;
        fields.ApplyModifiedPropertiesWithoutUndo();
        int baseline = p.SuccessfulPosts;
        await Until(() => p.SuccessfulPosts >= baseline + 2 && p.ConnectionState == CellStatePublisher.LinkState.Online,
            "Online state not observed.");
        var ui = ReadUi(cell);
        Require(p.LastSuccessUtc.HasValue && ui.state.Contains("연결됨") && ui.history.Contains("UTC") &&
            p.SecondsSinceLastSuccess >= 0 && p.SecondsSinceLastSuccess < 3, "Online timestamp/UI mismatch.");
        Require(cell.TryExecute(CellRunCommand.Start, out var error), error);
        var result = new { passed = true, phase = "connected", online = true, lastSuccessUtc = p.LastSuccessUtc,
            ui = ui.state, history = ui.history, localStartSucceeded = true };
        Save("connection-connected.json", result);
        return result;
    }

    public static async Task<object> Offline()
    {
        var p = Publisher();
        var cell = p.GetComponent<CellRunController>();
        string products = Products(p);
        int frame = Time.frameCount;
        await Until(() => p.ConnectionState == CellStatePublisher.LinkState.Offline && !string.IsNullOrEmpty(p.LastError),
            "Offline state not observed after stopping the dedicated server.");
        Require(p.LastSuccessUtc.HasValue && cell.State == CellRunState.Running && !cell.IsFaulted,
            "Network failure changed cell state or discarded last success.");
        var stamp = p.LastSuccessUtc.Value;
        await Task.Delay(100);
        var ui = ReadUi(cell);
        Require(ui.state.Contains("오프라인") && ui.history.Contains("최근 전송 오류:") &&
            ui.history.Contains(stamp.ToString("yyyy-MM-dd HH:mm:ss")) && p.LastSuccessUtc == stamp,
            "Offline UI/timestamp preservation mismatch.");
        Require(cell.TryExecute(CellRunCommand.Stop, out var error), error);
        Require(cell.State == CellRunState.Stopped && products == Products(p) && Time.frameCount > frame && !cell.IsFaulted,
            "Offline local stop/product/frame preservation failed.");
        var result = new { passed = true, phase = "offline", lastSuccessUtc = stamp, lastSuccessTicks = stamp.Ticks,
            ui = ui.state, history = ui.history, error = p.LastError, localStopSucceeded = true,
            productsPreserved = true, frameAdvanced = true, cellFaulted = false };
        Save("connection-offline.json", result);
        return result;
    }

    public static async Task<object> Restored()
    {
        var p = Publisher();
        var cell = p.GetComponent<CellRunController>();
        string products = Products(p);
        long oldTicks = (long)JObject.Parse(File.ReadAllText(Folder + "/connection-offline.json"))["lastSuccessTicks"];
        await Until(() => p.ConnectionState == CellStatePublisher.LinkState.Online && p.LastSuccessUtc.HasValue &&
            p.LastSuccessUtc.Value.Ticks > oldTicks, "Connection/timestamp did not recover.");
        using (var request = UnityWebRequest.Get(p.ServerUrl + "/api/cells/" + p.CellId + "/state"))
        {
            request.timeout = 3;
            var operation = request.SendWebRequest();
            await Until(() => operation.isDone, "Restored state query timed out.");
            Require(request.result == UnityWebRequest.Result.Success, request.error);
            var state = JObject.Parse(request.downloadHandler.text);
            Require((string)state["snapshot"]["state"] == "Stopped", "Latest local stopped state was not sent to restarted server.");
        }
        var ui = ReadUi(cell);
        Require(ui.state.Contains("연결됨") && !ui.history.Contains("최근 전송 오류:") && p.LastError == null &&
            cell.State == CellRunState.Stopped && !cell.IsFaulted && products == Products(p), "Recovery changed local state or left stale error.");
        var result = new { passed = true, phase = "restored", lastSuccessUtc = p.LastSuccessUtc, lastSuccessAdvanced = true,
            ui = ui.state, history = ui.history, latestSnapshot = "Stopped", productsPreserved = true,
            serverCommandsExecuted = p.GetComponent<CellCommandClient>().ExecutionAttempts };
        Save("connection-restored.json", result);
        return result;
    }

    public static async Task<object> Freshness(string serverUrl)
    {
        var p = Publisher(); var cell = p.GetComponent<CellRunController>();
        Require(cell.State == CellRunState.Stopped && !cell.IsFaulted, "Use a fresh LineWatch Play.");
        string path = serverUrl + "/api/cells/" + p.CellId + "/state";
        var missing = await GetJson(path + "/freshness");
        Require(missing.code == 404 && missing.body["isStale"] == null, "Missing data was represented as fresh data.");
        int posts = p.SuccessfulPosts;
        var fields = new SerializedObject(p); fields.FindProperty("serverUrl").stringValue = serverUrl; fields.ApplyModifiedPropertiesWithoutUndo();
        await Until(() => p.CommandsReady && p.SuccessfulPosts >= posts + 2 && !p.IsSending, "Fresh upload not observed.");
        p.enabled = false;
        var before = await GetJson(path);
        var fresh = await GetJson(path + "/freshness");
        var freshUi = ReadUi(cell);
        Require(fresh.code == 200 && !(bool)fresh.body["isStale"] && (double)fresh.body["ageSeconds"] < 5 &&
            (double)fresh.body["staleAfterSeconds"] == 5 && p.IsLastAcknowledgedStateStale == false &&
            freshUi.history.Contains("최근 확인"), "Fresh metadata/UI mismatch.");
        string products = Products(p); var stamp = p.LastSuccessUtc;
        int frame = Time.frameCount; float originalScale = Time.timeScale;
        JObject staleBody = null;
        try
        {
            Time.timeScale = 0;
            await Task.Delay(5300); // Real time, even while simulation time is stopped.
            var stale = await GetJson(path + "/freshness"); staleBody = stale.body;
            var unchanged = await GetJson(path);
            var ui = ReadUi(cell);
            Require(stale.code == 200 && (bool)stale.body["isStale"] && (double)stale.body["ageSeconds"] >= 5 &&
                (long)stale.body["revision"] == (long)fresh.body["revision"] && p.IsLastAcknowledgedStateStale == true &&
                ui.history.Contains("오래됨") && ui.history.Contains(stamp.Value.ToString("yyyy-MM-dd HH:mm:ss")), "Stale metadata/UI mismatch.");
            Require(JToken.DeepEquals(before.body, unchanged.body) && p.LastSuccessUtc == stamp && products == Products(p) &&
                cell.State == CellRunState.Stopped && !cell.IsFaulted && Time.frameCount > frame,
                "Aging changed retained snapshot, timestamp, operation or products.");
        }
        finally { Time.timeScale = originalScale; p.enabled = true; }
        posts = p.SuccessfulPosts;
        await Until(() => p.CommandsReady && p.SuccessfulPosts > posts && p.IsLastAcknowledgedStateStale == false, "Fresh state did not recover.");
        var restored = await GetJson(path + "/freshness");
        Require(restored.code == 200 && !(bool)restored.body["isStale"] && (double)restored.body["ageSeconds"] < 5 &&
            (long)restored.body["revision"] > (long)fresh.body["revision"] && ReadUi(cell).history.Contains("최근 확인") &&
            products == Products(p) && cell.State == CellRunState.Stopped && !cell.IsFaulted && Time.timeScale == originalScale,
            "Fresh metadata/UI recovery changed local state or left stale state.");
        var report = new { passed = true, missingData = 404, staleAfterSeconds = 5, initialFresh = true,
            measuredStaleAgeSeconds = (double)staleBody["ageSeconds"], staleDuringTimeScaleZero = true,
            retainedSnapshotAndReceiptUnchanged = true, oldUiShown = true, freshUiRestored = true, newRevisionReceived = true,
            productsPreserved = true, cellFaulted = false, timeScaleRestored = true, serverCommandsExecuted = 0 };
        Save("state-freshness.json", report);
        return report;
    }

    private static async Task<(long code, JObject body)> GetJson(string url)
    {
        using (var request = UnityWebRequest.Get(url))
        {
            request.timeout = 3;
            var operation = request.SendWebRequest(); await Until(() => operation.isDone, "Freshness query timeout.");
            Require(request.responseCode > 0, request.error);
            return (request.responseCode, JsonConvert.DeserializeObject<JObject>(request.downloadHandler.text,
                new JsonSerializerSettings { DateParseHandling = DateParseHandling.None }));
        }
    }

    private static CellStatePublisher Publisher()
    {
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused, "Use the dedicated running verification Play.");
        var publisher = UnityEngine.Object.FindFirstObjectByType<CellStatePublisher>();
        Require(publisher != null, "Publisher missing.");
        return publisher;
    }
    private static (string state, string history) ReadUi(CellRunController cell)
    {
        // Build/read the shared Inspector renderer only. No button, callback or input injection.
        var editor = UnityEditor.Editor.CreateEditor(cell);
        try
        {
            var root = editor.CreateInspectorGUI();
            return (root.Q<Label>("cell-run-server-connection").text, root.Q<Label>("cell-run-server-history").text);
        }
        finally { UnityEngine.Object.DestroyImmediate(editor); }
    }
    private static string Products(CellStatePublisher p)
    {
        var tracker = p.GetComponent<CellProductTracker>();
        return JsonConvert.SerializeObject(new { records = tracker.Snapshot(), fifo = tracker.WaitingSnapshot(),
            tracker.InputProductId, tracker.ScaraProductId, tracker.HandoffProductId, tracker.FanucProductId });
    }
    private static async Task Until(Func<bool> predicate, string message)
    { var watch = Stopwatch.StartNew(); while (!predicate()) { Require(watch.Elapsed.TotalSeconds < 10, message); await Task.Delay(10); } }
    private static void Save(string name, object report)
    { Directory.CreateDirectory(Folder); File.WriteAllText(Folder + "/" + name, JsonConvert.SerializeObject(report, Formatting.Indented)); }
    private static void Require(bool valid, string message) { if (!valid) throw new Exception(message); }
}
