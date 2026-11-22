using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LineWatch;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.SceneManagement;

public static class VerifyCellStatePublisher
{
    private const string Folder = "Logs/LW17";
    public static object Prepare()
    {
        Require(!EditorApplication.isPlaying, "Prepare outside Play.");
        var scene = SceneManager.GetActiveScene();
        Require(scene.path == "Assets/01.Scenes/LineWatch.unity" && !scene.isDirty, "Keep user scenes/unsaved changes intact.");
        if (UnityEngine.Object.FindFirstObjectByType<CellStatePublisher>() == null)
            EditorSceneManager.OpenScene(scene.path);
        var publisher = UnityEngine.Object.FindFirstObjectByType<CellStatePublisher>();
        Require(publisher != null && publisher.isActiveAndEnabled && publisher.CellId == "LineWatchCell", "Authored publisher missing.");
        return new { ready = true, scene = scene.path, serverUrl = publisher.ServerUrl };
    }

    public static async Task<object> Connected(string serverUrl)
    {
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused, "Use a fresh running LineWatch Play.");
        var publisher = UnityEngine.Object.FindFirstObjectByType<CellStatePublisher>();
        Require(publisher != null, "Missing publisher.");
        string server = serverUrl;
        // Runtime serialized configuration only, no button/event/callback injection.
        var settings = new SerializedObject(publisher);
        settings.FindProperty("serverUrl").stringValue = server;
        settings.ApplyModifiedPropertiesWithoutUndo();
        var cell = publisher.GetComponent<CellRunController>();
        var tracker = publisher.GetComponent<CellProductTracker>();
        var layout = publisher.GetComponent<LineWatchCellLayout>();
        string products = Products(tracker, layout);
        int frame = Time.frameCount;
        await Until(() => publisher.SuccessfulPosts >= 2, "Initial state upload timed out: " + publisher.LastError);
        var initial = await Read(server, publisher.CellId);
        Match(initial, cell, tracker, layout);
        Require(cell.State == CellRunState.Stopped && !cell.IsFaulted, "Initial cell state changed.");
        int posts = publisher.SuccessfulPosts;
        var clock = Stopwatch.StartNew();
        await Task.Delay(2100);
        int sent = publisher.SuccessfulPosts - posts;
        double rate = sent / clock.Elapsed.TotalSeconds;
        Require(rate >= 3 && rate <= 6, "Unexpected upload cadence: " + rate);
        Require(cell.TryExecute(CellRunCommand.Start, out var error), error);
        posts = publisher.SuccessfulPosts;
        await Until(() => publisher.SuccessfulPosts >= posts + 2, "Changed state upload timed out.");
        var running = await Read(server, publisher.CellId);
        Match(running, cell, tracker, layout);
        Require(cell.State == CellRunState.Running && (string)running["snapshot"]["state"] == "Running", "Local state change not received.");
        Require(products == Products(tracker, layout) && Time.frameCount > frame && publisher.LastError == null,
            "Telemetry changed products, blocked frames or failed.");
        var report = new { passed = true, actualUnitySnapshots = true, initialState = "Stopped", changedState = "Running",
            uploadsPerSecond = rate, receivedAtUtc = (string)running["receivedAtUtc"], productsPreserved = true,
            frameAdvanced = true, serverCommandsExecuted = 0, cellId = publisher.CellId };
        Save("state-publisher-connected.json", report);
        return report;
    }

    public static async Task<object> Kinematics(string serverUrl)
    {
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused, "Use a fresh running LineWatch Play.");
        var publisher = UnityEngine.Object.FindFirstObjectByType<CellStatePublisher>();
        var cell = publisher.GetComponent<CellRunController>();
        var tracker = publisher.GetComponent<CellProductTracker>();
        var layout = publisher.GetComponent<LineWatchCellLayout>();
        string products = Products(tracker, layout);
        var settings = new SerializedObject(publisher);
        settings.FindProperty("serverUrl").stringValue = serverUrl;
        settings.ApplyModifiedPropertiesWithoutUndo();
        int uploads = publisher.SuccessfulPosts, frame = Time.frameCount;
        await Until(() => publisher.SuccessfulPosts >= uploads + 2, "Detailed upload timed out: " + publisher.LastError);
        var received = await Read(serverUrl, publisher.CellId);
        var robots = (JArray)received["snapshot"]["robots"];
        var scara = robots.Single(r => (string)r["id"] == layout.ScaraId)["kinematics"];
        var fanuc = robots.Single(r => (string)r["id"] == layout.FanucId)["kinematics"];
        Require(scara != null && fanuc != null && scara["error"].Type == JTokenType.Null && fanuc["error"].Type == JTokenType.Null,
            "Kinematics unavailable.");
        CheckJoints((JArray)scara["joints"], new[] { "Q1", "Q2", "D3", "Q4" },
            new[] { "deg", "deg", "m", "deg" },
            new[] { layout.Scara.Axis1.CurrentPosition, layout.Scara.Axis2.CurrentPosition, layout.Scara.Axis3.CurrentPosition, layout.Scara.Axis4.CurrentPosition },
            new[] { layout.Scara.Axis1.TargetPosition, layout.Scara.Axis2.TargetPosition, layout.Scara.Axis3.TargetPosition, layout.Scara.Axis4.TargetPosition });
        CheckJoints((JArray)fanuc["joints"], Enumerable.Range(1, 6).Select(i => "J" + i).ToArray(),
            Enumerable.Repeat("deg", 6).ToArray(), layout.Fanuc.Joints.Select(j => j.CurrentPosition).ToArray(),
            layout.Fanuc.Joints.Select(j => j.TargetPosition).ToArray());
        Require(layout.Scara.TryReadFkDiagnostics(out var s, out var error), error);
        Require(layout.Fanuc.TryReadFkDiagnostics(out var f, out error), error);
        CheckPosition(scara["tcp"], s.ActualPositionMetres);
        CheckPosition(fanuc["tcp"], f.ActualPositionMetres);
        Require(Math.Abs(Mathf.DeltaAngle((float)scara["tcp"]["yawDegrees"], s.ActualYawDegrees)) < .0001f &&
            scara["tcp"]["rotationQuaternion"].Type == JTokenType.Null && fanuc["tcp"]["yawDegrees"].Type == JTokenType.Null,
            "SCARA yaw/FANUC orientation representations mixed.");
        var q = fanuc["tcp"]["rotationQuaternion"];
        Require(Close(q["x"], f.ActualRotation.x) && Close(q["y"], f.ActualRotation.y) &&
            Close(q["z"], f.ActualRotation.z) && Close(q["w"], f.ActualRotation.w), "FANUC quaternion mismatch.");
        // Pause only uploads while proving rejection preserves the exact previous receipt.
        publisher.enabled = false;
        try
        {
            var before = await Read(serverUrl, publisher.CellId);
            var invalid = before["snapshot"].DeepClone();
            invalid["robots"][0]["kinematics"]["joints"][2]["unit"] = "mm";
            using (var request = new UnityWebRequest(serverUrl + "/api/cells/" + publisher.CellId + "/state", "POST"))
            {
                request.uploadHandler = new UploadHandlerRaw(System.Text.Encoding.UTF8.GetBytes(invalid.ToString(Formatting.None)));
                request.downloadHandler = new DownloadHandlerBuffer(); request.timeout = 3;
                request.SetRequestHeader("Content-Type", "application/json");
                var operation = request.SendWebRequest();
                await Until(() => operation.isDone, "Invalid unit request timed out.");
                Require(request.responseCode == 400, "Wrong D3 unit accepted.");
            }
            var after = await Read(serverUrl, publisher.CellId);
            Require(JToken.DeepEquals(before, after), "Rejected unit replaced the prior snapshot/receipt.");
        }
        finally { publisher.enabled = true; }
        Require(cell.State == CellRunState.Stopped && !cell.IsFaulted && products == Products(tracker, layout) && Time.frameCount > frame,
            "Read-only telemetry changed operation/products or blocked frames.");
        var report = new { passed = true, actualUnitySnapshots = true, scaraJoints = 4, fanucJoints = 6,
            currentAndTargetValues = 20, tcpPositionsMatched = 2, scaraYawMatched = true, fanucQuaternionMatched = true,
            coordinateFrame = "RobotFrame", d3Unit = "m", rotaryUnit = "deg", wrongUnit = 400,
            rejectedRequestPreservesReceipt = true, productsPreserved = true, frameAdvanced = true, robotPathsStarted = 0 };
        Save("state-publisher-kinematics.json", report);
        return report;
    }

    private static void CheckJoints(JArray actual, string[] ids, string[] units, float[] current, float[] target)
    {
        Require(actual.Count == ids.Length, "Joint count mismatch.");
        for (int i = 0; i < ids.Length; i++)
            Require((string)actual[i]["id"] == ids[i] && (string)actual[i]["unit"] == units[i] &&
                Close(actual[i]["current"], current[i]) && Close(actual[i]["target"], target[i]), "Joint ID/unit/value mismatch.");
    }
    private static void CheckPosition(JToken tcp, Vector3 expected)
    {
        var p = tcp["positionMetres"];
        Require((string)tcp["frame"] == "RobotFrame" && Close(p["x"], expected.x) && Close(p["y"], expected.y) && Close(p["z"], expected.z),
            "TCP frame or position mismatch.");
    }
    private static bool Close(JToken actual, float expected) => actual != null && Math.Abs((double)actual - expected) < .00001;

    public static async Task<object> ProductDetails(string serverUrl)
    {
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused, "Use a fresh running LineWatch Play.");
        var publisher = UnityEngine.Object.FindFirstObjectByType<CellStatePublisher>();
        var cell = publisher.GetComponent<CellRunController>();
        var tracker = publisher.GetComponent<CellProductTracker>();
        var layout = publisher.GetComponent<LineWatchCellLayout>();
        Require(cell.State == CellRunState.Stopped && !tracker.IsFaulted && tracker.Count == 1, "Use a fresh initial sample.");
        var settings = new SerializedObject(publisher);
        settings.FindProperty("serverUrl").stringValue = serverUrl;
        settings.ApplyModifiedPropertiesWithoutUndo();
        // Real registered B then A items; IDs intentionally differ from lexical ordering.
        foreach (var item in new[] { (id: "FIFO-Z-B", destination: ProductDestination.B, offset: 2f),
            (id: "FIFO-A-A", destination: ProductDestination.A, offset: 3f) })
        {
            var product = UnityEngine.Object.Instantiate(layout.ProductPrefab);
            product.Body.position = layout.InputStop.TransformPoint(new Vector3(0, 0, item.offset));
            product.Body.rotation = layout.InputStop.rotation;
            Require(tracker.TryRegister(product, item.id, item.destination, out var error), error);
        }
        string logical = Products(tracker, layout);
        int uploads = publisher.SuccessfulPosts, frame = Time.frameCount;
        await Until(() => publisher.SuccessfulPosts >= uploads + 2, "Product upload timed out: " + publisher.LastError);
        var normal = await Read(serverUrl, publisher.CellId);
        CheckProducts(normal["snapshot"]["products"], tracker);
        Require((bool)normal["snapshot"]["products"]["physicalStateMatches"] &&
            tracker.WaitingSnapshot().SequenceEqual(new[] { "FIFO-Z-B", "FIFO-A-A" }), "Normal audit/FIFO mismatch.");
        publisher.enabled = false;
        try
        {
            var before = await Read(serverUrl, publisher.CellId);
            var invalid = before["snapshot"].DeepClone();
            invalid["products"]["waitingIds"][1] = invalid["products"]["waitingIds"][0].DeepClone();
            using (var request = new UnityWebRequest(serverUrl + "/api/cells/" + publisher.CellId + "/state", "POST"))
            {
                request.uploadHandler = new UploadHandlerRaw(System.Text.Encoding.UTF8.GetBytes(invalid.ToString(Formatting.None)));
                request.downloadHandler = new DownloadHandlerBuffer(); request.timeout = 3;
                request.SetRequestHeader("Content-Type", "application/json");
                var operation = request.SendWebRequest();
                await Until(() => operation.isDone, "Duplicate FIFO request timed out.");
                Require(request.responseCode == 400, "Duplicate FIFO ID accepted.");
            }
            Require(JToken.DeepEquals(before, await Read(serverUrl, publisher.CellId)), "Rejected FIFO replaced the prior receipt.");
        }
        finally { publisher.enabled = true; }

        Require(tracker.TryGetItem(tracker.InputProductId, out var input), "Initial physical input missing.");
        var originalPosition = input.Body.position; var originalRotation = input.Body.rotation;
        string faultReason;
        try
        {
            input.Body.position = originalPosition + Vector3.up * .25f;
            await Until(() => tracker.IsFaulted && cell.IsFaulted, "Physical mismatch did not latch the existing fault.");
            faultReason = tracker.FaultReason;
            var mismatch = await ProductAudit(serverUrl, publisher.CellId, false, true);
            CheckProducts(mismatch["snapshot"]["products"], tracker);
            Require((string)mismatch["snapshot"]["products"]["physicalMismatchProductId"] == input.ProductId &&
                !string.IsNullOrWhiteSpace((string)mismatch["snapshot"]["products"]["physicalStateError"]), "Missing unresolved physical audit reason/ID.");
        }
        finally { input.Body.position = originalPosition; input.Body.rotation = originalRotation; }
        var restored = await ProductAudit(serverUrl, publisher.CellId, true, true);
        CheckProducts(restored["snapshot"]["products"], tracker);
        Require(cell.IsFaulted && tracker.IsFaulted && tracker.FaultReason == faultReason &&
            (string)restored["snapshot"]["state"] == "Faulted" && logical == Products(tracker, layout) && Time.frameCount > frame,
            "Position restoration cleared fault or telemetry changed logical products.");
        var report = new { passed = true, registeredProducts = 3, inputProducts = 1, waitingProducts = 2,
            fifo = new[] { "FIFO-Z-B", "FIFO-A-A" }, destinations = new[] { "A", "B", "A" }, duplicateFifo = 400,
            rejectedRequestPreservesReceipt = true, physicalMismatchReported = true, mismatchProductId = input.ProductId,
            physicalMatchAfterRestore = true, faultRemainsAfterRestore = true, logicalRecordsAndSlotsPreserved = true,
            frameAdvanced = true, robotPathsStarted = 0 };
        Save("state-publisher-products.json", report);
        return report;
    }

    private static void CheckProducts(JToken actual, CellProductTracker tracker)
    {
        var records = (JArray)actual["records"];
        Require(records.Count == tracker.Count && ((JArray)actual["waitingIds"]).Values<string>().SequenceEqual(tracker.WaitingSnapshot()),
            "Record count/FIFO mismatch.");
        foreach (var record in tracker.Snapshot())
        {
            var received = records.Single(p => (string)p["id"] == record.Id);
            Require((string)received["destination"] == record.Destination.ToString() && (string)received["location"] == record.Location.ToString() &&
                (string)received["lostFrom"] == record.LostFrom?.ToString() && (string)received["lossReason"] == record.LossReason, "Product record mismatch.");
        }
        Require((string)actual["inputProductId"] == tracker.InputProductId && (string)actual["scaraProductId"] == tracker.ScaraProductId &&
            (string)actual["handoffProductId"] == tracker.HandoffProductId && (string)actual["fanucProductId"] == tracker.FanucProductId &&
            (bool)actual["trackerFaulted"] == tracker.IsFaulted && (string)actual["trackerFaultReason"] == tracker.FaultReason &&
            (string)actual["trackerFaultProductId"] == tracker.FaultProductId, "Slot or latched fault mismatch.");
    }

    private static async Task<JObject> ProductAudit(string server, string cellId, bool matches, bool faulted)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var result = await Read(server, cellId);
            var products = result["snapshot"]["products"];
            if ((bool)products["physicalStateMatches"] == matches && (bool)products["trackerFaulted"] == faulted) return result;
            Require(watch.Elapsed.TotalSeconds < 8, "Physical audit upload timed out.");
            await Task.Delay(50);
        }
    }

    public static async Task<object> Disconnected()
    {
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused, "Keep the verification Play running.");
        var publisher = UnityEngine.Object.FindFirstObjectByType<CellStatePublisher>();
        var cell = publisher.GetComponent<CellRunController>();
        var tracker = publisher.GetComponent<CellProductTracker>();
        var layout = publisher.GetComponent<LineWatchCellLayout>();
        string products = Products(tracker, layout);
        int frame = Time.frameCount, failures = publisher.FailedPosts;
        await Until(() => publisher.FailedPosts > failures, "Unavailable server did not produce a bounded request failure.");
        Require(!string.IsNullOrEmpty(publisher.LastError) && !cell.IsFaulted && cell.State == CellRunState.Running,
            "Transport failure changed cell operation.");
        Require(cell.TryExecute(CellRunCommand.Stop, out var error), error);
        Require(cell.State == CellRunState.Stopped && products == Products(tracker, layout) && Time.frameCount > frame,
            "Offline local Stop or product preservation failed.");
        publisher.enabled = false;
        Require(!publisher.IsSending, "Disable left a request active.");
        var report = new { passed = true, transportFailureObserved = true, localStopSucceeded = true, productsPreserved = true,
            frameAdvanced = true, requestDisposedOnDisable = true, cellFaulted = cell.IsFaulted, error = publisher.LastError,
            serverCommandsExecuted = 0 };
        Save("state-publisher-disconnected.json", report);
        return report;
    }

    private static async Task<JObject> Read(string server, string cellId)
    {
        using (var request = UnityWebRequest.Get(server + "/api/cells/" + Uri.EscapeDataString(cellId) + "/state"))
        {
            request.timeout = 3;
            var operation = request.SendWebRequest();
            await Until(() => operation.isDone, "State query timed out.");
            Require(request.result == UnityWebRequest.Result.Success, request.error);
            return JsonConvert.DeserializeObject<JObject>(request.downloadHandler.text,
                new JsonSerializerSettings { DateParseHandling = DateParseHandling.None });
        }
    }

    private static void Match(JObject received, CellRunController cell, CellProductTracker tracker, LineWatchCellLayout layout)
    {
        var snapshot = received["snapshot"];
        Require((string)snapshot["state"] == cell.State.ToString() && (string)snapshot["faultReason"] == cell.FaultReason &&
            (string)snapshot["handoffProductId"] == tracker.HandoffProductId && received["receivedAtUtc"] != null,
            "Cell fields do not match live Unity values.");
        var robots = (JArray)snapshot["robots"];
        Require(robots.Count == 2, "Robot count mismatch.");
        foreach (var pair in new[] { (id: layout.ScaraId, kind: "SCARA", target: layout.Scara.gameObject),
            (id: layout.FanucId, kind: "FANUC", target: layout.Fanuc.gameObject) })
        {
            var robot = robots.Single(r => (string)r["id"] == pair.id);
            var sequence = pair.target.GetComponent<RobotWaypointSequence>();
            var held = pair.target.GetComponent<RobotGripper>().HeldItem;
            Require((string)robot["kind"] == pair.kind && (string)robot["state"] == sequence.State.ToString() &&
                (string)robot["step"] == sequence.StepName && (string)robot["heldProductId"] == (held != null ? held.ProductId : null),
                "Robot fields do not match live Unity values.");
        }
    }

    private static string Products(CellProductTracker tracker, LineWatchCellLayout layout)
        => JsonConvert.SerializeObject(new { records = tracker.Snapshot(), fifo = tracker.WaitingSnapshot(), tracker.InputProductId,
            tracker.ScaraProductId, tracker.HandoffProductId, tracker.FanucProductId,
            scara = layout.Scara.GetComponent<RobotGripper>().HeldItem != null,
            fanuc = layout.Fanuc.GetComponent<RobotGripper>().HeldItem != null });
    private static async Task Until(Func<bool> condition, string message)
    { var watch = Stopwatch.StartNew(); while (!condition()) { Require(watch.Elapsed.TotalSeconds < 8, message); await Task.Delay(10); } }
    private static void Save(string name, object report)
    { Directory.CreateDirectory(Folder); File.WriteAllText(Folder + "/" + name, JsonConvert.SerializeObject(report, Formatting.Indented)); }
    private static void Require(bool valid, string message) { if (!valid) throw new Exception(message); }
}
