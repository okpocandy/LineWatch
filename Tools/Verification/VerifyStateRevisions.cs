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

public static class VerifyStateRevisions
{
    private const string Folder = "Logs/LW18";

    public static async Task<object> Run(string serverUrl)
    {
        var p = Publisher(); var cell = p.GetComponent<CellRunController>();
        Require(cell.State == CellRunState.Stopped && !cell.IsFaulted, "Use a fresh LineWatch Play.");
        string products = Products(p); int frame = Time.frameCount, posts = p.SuccessfulPosts;
        var fields = new SerializedObject(p); fields.FindProperty("serverUrl").stringValue = serverUrl; fields.ApplyModifiedPropertiesWithoutUndo();
        await Until(() => p.CommandsReady && p.SuccessfulPosts >= posts + 2, "Initial version handshake failed.");
        string path = serverUrl + "/api/cells/" + p.CellId + "/state";
        var initial = await Get(path);
        Require((long)initial["revision"] > 0 && (string)initial["snapshot"]["state"] == "Stopped", "Initial receipt mismatch.");
        var delayed = WriteBody(initial);
        Require(cell.TryExecute(CellRunCommand.Start, out var error), error);
        posts = p.SuccessfulPosts;
        await Until(() => p.SuccessfulPosts >= posts + 2, "Running snapshot not sent.");
        p.enabled = false;
        var current = await Get(path);
        Require((long)current["revision"] > (long)initial["revision"] && (string)current["snapshot"]["state"] == "Running", "Revision/state did not advance.");
        var late = await Send("POST", path, delayed);
        Require(late.code == 409 && JToken.DeepEquals(current, await Get(path)), "Delayed old state replaced latest receipt.");

        var priorSessionBody = WriteBody(current);
        Guid oldSession = (Guid)current["snapshot"]["sessionId"];
        p.enabled = true; posts = p.SuccessfulPosts;
        await Until(() => p.CommandsReady && p.SuccessfulPosts >= posts + 2, "New session state handshake failed.");
        p.enabled = false;
        current = await Get(path);
        Require((Guid)current["snapshot"]["sessionId"] != oldSession, "Connection session did not change.");
        var oldSessionResult = await Send("POST", path, priorSessionBody);
        Require(oldSessionResult.code == 409 && JToken.DeepEquals(current, await Get(path)), "Old session request replaced new session state.");

        // Two writers with the same precondition: exactly one commit, not two check-then-writes.
        var sameVersion = WriteBody(current);
        var race = await Task.WhenAll(Send("POST", path, sameVersion), Send("POST", path, sameVersion.DeepClone()));
        Require((race[0].code == 200 && race[1].code == 409 || race[0].code == 409 && race[1].code == 200) &&
            (long)(await Get(path))["revision"] == (long)current["revision"] + 1, "State compare/commit was not atomic.");
        p.enabled = true; posts = p.SuccessfulPosts;
        await Until(() => p.CommandsReady && p.SuccessfulPosts >= posts + 2, "Publisher did not resume with a fresh version.");

        // A legitimate competing write invalidates the publisher's last acknowledged version.
        int failures = p.FailedPosts; posts = p.SuccessfulPosts;
        var watch = Stopwatch.StartNew();
        while (true)
        {
            await Until(() => !p.IsSending, "No upload gap observed.");
            var context = await Get(path);
            var competing = await Send("POST", path, WriteBody(context));
            if (competing.code == 200) break;
            Require(competing.code == 409 && watch.Elapsed.TotalSeconds < 3, "Could not arrange the competing write.");
        }
        Require(cell.TryExecute(CellRunCommand.Stop, out error), error);
        await Until(() => p.FailedPosts > failures && p.CommandsReady && p.SuccessfulPosts >= posts + 2,
            "Publisher did not detect conflict, re-query and send a fresh snapshot.");
        var recovered = await Get(path);
        Require((string)recovered["snapshot"]["state"] == "Stopped" && p.LastAcknowledgedRevision.HasValue &&
            !cell.IsFaulted && products == Products(p) && Time.frameCount > frame, "Resync reused stale values or changed products.");
        Save("state-revision-context.json", new { serverUrl, oldServerInstanceId = p.ServerInstanceId, oldBody = delayed });
        var report = new { passed = true, initialRevision = (long)initial["revision"], finalRevision = (long)recovered["revision"],
            delayedWrite = 409, oldSessionWrite = 409, rejectedReceiptUnchanged = true, concurrentCommitCount = 1,
            conflictResyncSentFreshStopped = true, productsPreserved = true, frameAdvanced = true, robotPathsStarted = 0 };
        Save("state-revision.json", report);
        return report;
    }

    public static async Task<object> AfterServerRestart()
    {
        var context = JObject.Parse(File.ReadAllText(Folder + "/state-revision-context.json"));
        var p = Publisher(); var cell = p.GetComponent<CellRunController>(); string products = Products(p);
        await Until(() => p.CommandsReady && p.ServerInstanceId != (Guid)context["oldServerInstanceId"], "New server version handshake failed.");
        p.enabled = false;
        string path = p.ServerUrl + "/api/cells/" + p.CellId + "/state";
        var before = await Get(path);
        var oldServerBody = context["oldBody"].DeepClone();
        // Match the current counter to isolate the server-instance guard from the revision guard.
        oldServerBody["expectedRevision"] = before["revision"].DeepClone();
        var rejected = await Send("POST", path, oldServerBody);
        Require(rejected.code == 409 && JToken.DeepEquals(before, await Get(path)), "Prior server instance overwrote current state.");
        p.enabled = true; int posts = p.SuccessfulPosts;
        await Until(() => p.CommandsReady && p.SuccessfulPosts > posts, "Fresh current-server state did not recover.");
        Require(cell.State == CellRunState.Stopped && !cell.IsFaulted && products == Products(p), "Server restart changed local state/products.");
        var report = new { passed = true, oldServerWithMatchingRevision = 409, rejectedReceiptUnchanged = true,
            freshStateAccepted = true, productsPreserved = true, cellState = "Stopped" };
        Save("state-revision-new-server.json", report);
        return report;
    }

    private static JToken WriteBody(JObject receipt)
    {
        var body = receipt["snapshot"].DeepClone();
        body["expectedServerInstanceId"] = receipt["serverInstanceId"].DeepClone(); body["expectedRevision"] = receipt["revision"].DeepClone();
        return body;
    }
    private static async Task<JObject> Get(string path)
    { var result = await Send("GET", path); Require(result.code == 200, "State GET failed."); return (JObject)result.body; }
    private static async Task<(long code, JToken body)> Send(string method, string path, JToken body = null)
    {
        using (var request = new UnityWebRequest(path, method))
        {
            request.timeout = 3; request.downloadHandler = new DownloadHandlerBuffer();
            if (body != null) { request.uploadHandler = new UploadHandlerRaw(System.Text.Encoding.UTF8.GetBytes(body.ToString(Formatting.None))); request.SetRequestHeader("Content-Type", "application/json"); }
            var operation = request.SendWebRequest(); await Until(() => operation.isDone, "HTTP timeout.");
            Require(request.responseCode > 0, request.error);
            return (request.responseCode, JsonConvert.DeserializeObject<JToken>(request.downloadHandler.text,
                new JsonSerializerSettings { DateParseHandling = DateParseHandling.None }));
        }
    }
    private static CellStatePublisher Publisher()
    { Require(EditorApplication.isPlaying && !EditorApplication.isPaused, "Use the dedicated running Play."); return UnityEngine.Object.FindFirstObjectByType<CellStatePublisher>(); }
    private static string Products(CellStatePublisher p)
    { var t = p.GetComponent<CellProductTracker>(); return JsonConvert.SerializeObject(new { records = t.Snapshot(), fifo = t.WaitingSnapshot(), t.InputProductId, t.ScaraProductId, t.HandoffProductId, t.FanucProductId }); }
    private static async Task Until(Func<bool> condition, string message)
    { var watch = Stopwatch.StartNew(); while (!condition()) { Require(watch.Elapsed.TotalSeconds < 10, message); await Task.Delay(10); } }
    private static void Save(string name, object report)
    { Directory.CreateDirectory(Folder); File.WriteAllText(Folder + "/" + name, JsonConvert.SerializeObject(report, Formatting.Indented)); }
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
}
