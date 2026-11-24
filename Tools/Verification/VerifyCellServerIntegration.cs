using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LineWatch;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Networking;

public static class VerifyCellServerIntegration
{
    public static async Task<object> Run(string serverUrl)
    {
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused, "Use a fresh running LineWatch Play.");
        var l = UnityEngine.Object.FindFirstObjectByType<LineWatchCellLayout>();
        Require(l != null && l.gameObject.scene.path == "Assets/01.Scenes/LineWatch.unity", "Use LineWatch.");
        var c = l.GetComponent<CellRunController>(); var t = l.GetComponent<CellProductTracker>();
        var p = l.GetComponent<CellStatePublisher>(); var client = l.GetComponent<CellCommandClient>();
        var sq = l.Scara.GetComponent<RobotWaypointSequence>(); var fq = l.Fanuc.GetComponent<RobotWaypointSequence>();
        var sg = l.Scara.GetComponent<RobotGripper>(); var fg = l.Fanuc.GetComponent<RobotGripper>();
        Require(c.State == CellRunState.Stopped && !c.IsFaulted && client.ExecutionAttempts == 0 && t.Count == 1,
            "Use an untouched single-product session.");
        string id = t.InputProductId;
        Require(t.TryGet(id, out var initial) && initial.Destination == ProductDestination.A, "Initial A input missing.");
        Require(t.TryGetItem(id, out var item), "Initial physical item missing.");
        string path = serverUrl + "/api/cells/" + p.CellId;
        var settings = new SerializedObject(p); settings.FindProperty("serverUrl").stringValue = serverUrl; settings.ApplyModifiedPropertiesWithoutUndo();
        int posts = p.SuccessfulPosts;
        await Until(() => p.CommandsReady && p.SuccessfulPosts >= posts + 2, "Server handshake failed.");
        float originalScale = Time.timeScale; var elapsed = Stopwatch.StartNew(); var checkpoints = new List<object>();
        object report;
        try
        {
            Time.timeScale = 1;
            Require(c.TryPrepareAutomaticTransfer(out var error), error);
            var start = await Submit(path, "Start"); await Succeeded(path, start.id);
            await Until(() => { Healthy(); return item.Owner == sg; }, "SCARA did not grip the original product.");
            Time.timeScale = .1f;
            var pause = await Submit(path, "Pause"); await Succeeded(path, pause.id);
            Time.timeScale = 1;
            await HeldCheckpoint("scara-paused", sg, ProductLocation.Scara, CellRunState.Paused);
            var duplicate = await Send("POST", path + "/commands", start.json);
            Require(duplicate.code == 200 && (string)duplicate.body["status"] == "Succeeded" && c.State == CellRunState.Paused &&
                client.ExecutionAttempts == 2, "Start receipt retry resumed the held paused route.");
            Require(!c.CanIssueManualCommand(l.Scara, out _), "Manual command bypassed the controlled held route.");
            Require(c.TryExecute(CellRunCommand.Resume, out error), error); // External Resume is intentionally not part of the API.

            await Until(() => { Healthy(); return item.Owner == fg; }, "FANUC did not receive/grip the original product.");
            Require(sq.State == RobotWaypointSequence.RunState.Completed && sq.GripCount == 1 && sq.ReleaseCount == 1 && sg.HeldItem == null,
                "FANUC started before SCARA release/retreat completion.");
            Time.timeScale = .1f;
            var stop = await Submit(path, "Stop"); await Succeeded(path, stop.id);
            Time.timeScale = 1;
            await HeldCheckpoint("fanuc-stopped", fg, ProductLocation.Fanuc, CellRunState.Stopped);
            Require(!c.CanIssueManualCommand(l.Fanuc, out _), "Manual command bypassed the stopped pending FANUC route.");
            var restart = await Submit(path, "Start"); await Succeeded(path, restart.id);
            await Until(() => { Healthy(); return c.AutomaticPhase == CellRunController.AutomaticTransferPhase.Completed && c.State == CellRunState.Stopped; },
                "Automatic transfer did not complete after held-route restart.");
            Require(t.TryGet(id, out var completed) && completed.Location == ProductLocation.OutputA && completed.Destination == ProductDestination.A &&
                t.TryGetItem(id, out var original) && ReferenceEquals(original, item) && item.IsReady && item.Owner == null && sg.HeldItem == null && fg.HeldItem == null &&
                sq.State == RobotWaypointSequence.RunState.Completed && fq.State == RobotWaypointSequence.RunState.Completed &&
                sq.GripCount == 1 && sq.ReleaseCount == 1 && fq.GripCount == 1 && fq.ReleaseCount == 1 &&
                t.WaitingSnapshot().Count == 0 && t.InputProductId == null && t.ScaraProductId == null && t.HandoffProductId == null && t.FanucProductId == null,
                "Final identity/ownership/slots/FIFO/action counts mismatch.");
            float position = Vector3.Distance(item.Body.position, l.OutputA.position);
            float rotation = RobotGripper.RotationError(item.Body.rotation, l.OutputA.rotation);
            Require(position <= .002f && rotation <= .5f, "Actual output pose is outside tolerance.");
            posts = p.SuccessfulPosts;
            await Until(() => p.SuccessfulPosts >= posts + 2, "Final state was not uploaded.");
            var final = (await Send("GET", path + "/state")).body["snapshot"];
            var events = (JArray)(await Send("GET", path + "/events")).body;
            var finalProduct = ((JArray)final["products"]["records"]).Single(r => (string)r["id"] == id);
            Require((string)final["state"] == "Stopped" && (string)finalProduct["location"] == "OutputA" &&
                (bool)final["products"]["physicalStateMatches"] && !(bool)final["products"]["trackerFaulted"] &&
                client.ExecutionAttempts == 4 && events.Count == 8 && t.Count == 1, "Final server state/events/accounting mismatch.");
            report = new { passed = true, integratedProducts = 1, destination = "A", physicalHeldCheckpoints = checkpoints,
                externalCommands = new[] { "Start", "Pause", "Stop", "Start" }, commandExecutionAttempts = 4, commandEvents = 8,
                duplicateStartDoesNotResume = true, localResumeCalls = 1, manualOverrideBlocked = true,
                registered = 1, completedA = 1, completedB = 0, removed = 0, confirmedLost = 0, verifiedRemaining = 0, unconfirmed = 0,
                scaraGrips = 1, scaraReleases = 1, fanucGrips = 1, fanucReleases = 1, positionErrorMetres = position,
                rotationErrorDegrees = rotation, elapsedRealSeconds = elapsed.Elapsed.TotalSeconds, finalServerState = "Stopped" };
        }
        finally
        {
            if (c != null && c.State != CellRunState.Stopped) c.TryExecute(CellRunCommand.Stop, out _);
            Time.timeScale = originalScale;
        }
        Directory.CreateDirectory("Logs/LW19");
        File.WriteAllText("Logs/LW19/cell-server-integration.json", JsonConvert.SerializeObject(report, Formatting.Indented));
        return report;

        void Healthy() => Require(!c.IsFaulted && !t.IsFaulted && sq.State != RobotWaypointSequence.RunState.Faulted &&
            fq.State != RobotWaypointSequence.RunState.Faulted, "Cell/robot/tracker fault: " + c.FaultReason + " / " + t.FaultReason);

        async Task HeldCheckpoint(string name, RobotGripper owner, ProductLocation location, CellRunState state)
        {
            await Task.Delay(60); Healthy();
            Require(c.State == state && item.Owner == owner && owner.HeldItem == item && item.IsReady &&
                t.TryGet(id, out var record) && record.Location == location && record.Destination == ProductDestination.A,
                "Held interruption did not preserve physical/logical identity: " + name);
            string frozen = Frozen(); var pose = item.Body.position; var orientation = item.Body.rotation;
            await Task.Delay(300); Healthy();
            Require(frozen == Frozen() && Vector3.Distance(pose, item.Body.position) < .000001f &&
                RobotGripper.RotationError(orientation, item.Body.rotation) < .001f, "Interrupted route/physical pose moved: " + name);
            int sent = p.SuccessfulPosts;
            await Until(() => p.SuccessfulPosts >= sent + 2, "Held state upload timed out.");
            var remote = (await Send("GET", path + "/state")).body["snapshot"];
            var robots = (JArray)remote["robots"]; string robotId = owner == sg ? l.ScaraId : l.FanucId;
            var product = ((JArray)remote["products"]["records"]).Single(r => (string)r["id"] == id);
            Require((string)remote["state"] == state.ToString() && (string)product["location"] == location.ToString() &&
                (string)product["destination"] == "A" && (string)robots.Single(r => (string)r["id"] == robotId)["heldProductId"] == id &&
                robots.Count(r => (string)r["heldProductId"] == id) == 1 && (bool)remote["products"]["physicalStateMatches"] &&
                !(bool)remote["products"]["trackerFaulted"] && t.Count == 1 && t.WaitingSnapshot().Count == 0,
                "Server did not report the real held interruption: " + name);
            checkpoints.Add(new { name, productId = id, location = location.ToString(), physicalOwner = robotId,
                cellState = state.ToString(), registered = 1, verifiedRemaining = 1, unconfirmed = 0, frozen = true });
        }

        string Frozen() => JsonConvert.SerializeObject(new { c.State, c.AutomaticPhase, c.AutomaticProductId, c.HasControlledSequence,
            controlled = c.ControlledSequence != null ? c.ControlledSequence.GetInstanceID() : 0,
            records = t.Snapshot(), fifo = t.WaitingSnapshot(), t.InputProductId, t.ScaraProductId, t.HandoffProductId, t.FanucProductId,
            scara = new { sq.ProgramRevision, sq.State, sq.StepIndex, sq.GripCount, sq.ReleaseCount,
                current = new[] { l.Scara.Axis1.CurrentPosition, l.Scara.Axis2.CurrentPosition, l.Scara.Axis3.CurrentPosition, l.Scara.Axis4.CurrentPosition },
                target = new[] { l.Scara.Axis1.TargetPosition, l.Scara.Axis2.TargetPosition, l.Scara.Axis3.TargetPosition, l.Scara.Axis4.TargetPosition } },
            fanuc = new { fq.ProgramRevision, fq.State, fq.StepIndex, fq.GripCount, fq.ReleaseCount,
                current = l.Fanuc.Joints.Select(j => j.CurrentPosition).ToArray(), target = l.Fanuc.Joints.Select(j => j.TargetPosition).ToArray() } });
    }

    public static async Task<object> DisconnectWhileHeld(string serverUrl, int serverPid, string serverStartUtcTicks)
    {
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused, "Use a fresh dedicated LineWatch Play.");
        long expectedTicks = long.Parse(serverStartUtcTicks, System.Globalization.CultureInfo.InvariantCulture);
        using (var candidate = Process.GetProcessById(serverPid))
            Require(candidate.ProcessName == "dotnet" && candidate.StartTime.ToUniversalTime().Ticks == expectedTicks,
                "Dedicated verification server identity changed before motion.");
        var l = UnityEngine.Object.FindFirstObjectByType<LineWatchCellLayout>();
        var c = l.GetComponent<CellRunController>(); var t = l.GetComponent<CellProductTracker>();
        var p = l.GetComponent<CellStatePublisher>(); var client = l.GetComponent<CellCommandClient>();
        var sg = l.Scara.GetComponent<RobotGripper>(); var fg = l.Fanuc.GetComponent<RobotGripper>();
        var sq = l.Scara.GetComponent<RobotWaypointSequence>(); var fq = l.Fanuc.GetComponent<RobotWaypointSequence>();
        Require(c.State == CellRunState.Stopped && !c.IsFaulted && t.Count == 1 && client.ExecutionAttempts == 0, "Use an untouched session.");
        string id = t.InputProductId;
        Require(t.TryGetItem(id, out var item), "Original input item missing.");
        Require(t.TryGet(id, out var record) && record.Destination == ProductDestination.A, "Initial A record missing.");
        var fields = new SerializedObject(p); fields.FindProperty("serverUrl").stringValue = serverUrl; fields.ApplyModifiedPropertiesWithoutUndo();
        int posts = p.SuccessfulPosts;
        await Until(() => p.CommandsReady && p.SuccessfulPosts >= posts + 2, "Server handshake failed.");
        string path = serverUrl + "/api/cells/" + p.CellId; float originalScale = Time.timeScale;
        object report;
        try
        {
            Time.timeScale = 1;
            Require(c.TryPrepareAutomaticTransfer(out var error), error);
            var start = await Submit(path, "Start"); await Succeeded(path, start.id);
            await Until(() =>
            {
                Require(!c.IsFaulted && !t.IsFaulted, c.FaultReason ?? t.FaultReason);
                return item.Owner == fg;
            }, "FANUC did not grip the original item.");
            Require(sq.State == RobotWaypointSequence.RunState.Completed && sq.GripCount == 1 && sq.ReleaseCount == 1 &&
                sg.HeldItem == null && fq.GripCount == 1 && fq.ReleaseCount == 0, "Handoff/action counts mismatch.");
            Time.timeScale = .1f;
            Guid oldServer = p.ServerInstanceId;
            using (var process = Process.GetProcessById(serverPid))
            {
                Require(process.ProcessName == "dotnet" && process.StartTime.ToUniversalTime().Ticks == expectedTicks,
                    "Dedicated verification server identity changed; do not terminate it.");
                process.Kill(); // Only the hidden test server created for this scenario.
                await Until(() => process.HasExited, "Verification server did not exit.");
            }
            Require(c.TryExecute(CellRunCommand.Stop, out error), error); // Real local operation while the server is down.
            Time.timeScale = 1;
            await Task.Delay(60);
            string frozen = HeldFingerprint(l, item); var position = item.Body.position; var rotation = item.Body.rotation;
            int frame = Time.frameCount;
            await Until(() => p.ConnectionState == CellStatePublisher.LinkState.Offline && !string.IsNullOrEmpty(p.LastError), "Offline was not detected.");
            await Task.Delay(300);
            Require(c.State == CellRunState.Stopped && !c.IsFaulted && !t.IsFaulted && item.Owner == fg && fg.HeldItem == item &&
                t.FanucProductId == id && t.HandoffProductId == null && frozen == HeldFingerprint(l, item) &&
                Vector3.Distance(position, item.Body.position) < .000001f && RobotGripper.RotationError(rotation, item.Body.rotation) < .001f &&
                Time.frameCount > frame, "Offline stop changed the held item, route, pose or product records.");
            Directory.CreateDirectory("Logs/LW19");
            File.WriteAllText("Logs/LW19/held-outage-context.json", JsonConvert.SerializeObject(new { serverUrl, productId = id,
                itemInstanceId = item.GetInstanceID(), oldServerInstanceId = oldServer, oldRequestJson = start.json, frozen,
                position = new[] { position.x, position.y, position.z }, rotation = new[] { rotation.x, rotation.y, rotation.z, rotation.w } }, Formatting.Indented));
            report = new { passed = true, serverStoppedByVerifier = true, physicalOwner = l.FanucId, productId = id,
                localStopSucceeded = true, cellState = "Stopped", registered = 1, verifiedRemaining = 1, unconfirmed = 0,
                heldPoseAndRoutePreserved = true, frameAdvanced = true, cellFaulted = false, error = p.LastError };
        }
        finally
        {
            if (c != null && c.State != CellRunState.Stopped) c.TryExecute(CellRunCommand.Stop, out _);
            Time.timeScale = originalScale;
        }
        File.WriteAllText("Logs/LW19/held-outage-offline.json", JsonConvert.SerializeObject(report, Formatting.Indented));
        return report;
    }

    public static async Task<object> ReconnectAndFinish()
    {
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused, "Continue the same verification Play.");
        var context = JObject.Parse(File.ReadAllText("Logs/LW19/held-outage-context.json"));
        var l = UnityEngine.Object.FindFirstObjectByType<LineWatchCellLayout>();
        var c = l.GetComponent<CellRunController>(); var t = l.GetComponent<CellProductTracker>();
        var p = l.GetComponent<CellStatePublisher>(); var client = l.GetComponent<CellCommandClient>();
        var sg = l.Scara.GetComponent<RobotGripper>(); var fg = l.Fanuc.GetComponent<RobotGripper>();
        var sq = l.Scara.GetComponent<RobotWaypointSequence>(); var fq = l.Fanuc.GetComponent<RobotWaypointSequence>();
        string id = (string)context["productId"];
        Require(t.TryGetItem(id, out var item) && item.GetInstanceID() == (int)context["itemInstanceId"], "Original held object/session changed.");
        await Until(() => p.CommandsReady && p.ServerInstanceId != (Guid)context["oldServerInstanceId"], "Restarted server handshake failed.");
        await Task.Delay(300);
        Require(c.State == CellRunState.Stopped && item.Owner == fg && fg.HeldItem == item && client.ExecutionAttempts == 1 &&
            (string)context["frozen"] == HeldFingerprint(l, item) && !c.IsFaulted && !t.IsFaulted,
            "Reconnect automatically resumed or changed the held path.");
        var oldPosition = context["position"].ToObject<float[]>(); var oldRotation = context["rotation"].ToObject<float[]>();
        Require(Vector3.Distance(item.Body.position, new Vector3(oldPosition[0], oldPosition[1], oldPosition[2])) < .000001f &&
            RobotGripper.RotationError(item.Body.rotation, new Quaternion(oldRotation[0], oldRotation[1], oldRotation[2], oldRotation[3])) < .001f,
            "Reconnect moved the held physical item.");
        string path = (string)context["serverUrl"] + "/api/cells/" + p.CellId;
        var held = (await Send("GET", path + "/state")).body["snapshot"];
        Require((string)held["state"] == "Stopped" && (string)held["products"]["fanucProductId"] == id &&
            (string)((JArray)held["robots"]).Single(r => (string)r["id"] == l.FanucId)["heldProductId"] == id &&
            (bool)held["products"]["physicalStateMatches"], "Fresh server snapshot lost actual holding.");
        var oldRequest = await Send("POST", path + "/commands", (string)context["oldRequestJson"]);
        Require(oldRequest.code == 409 && c.State == CellRunState.Stopped && client.ExecutionAttempts == 1,
            "Previous server command resumed the held route.");
        var start = await Submit(path, "Start"); await Succeeded(path, start.id);
        await Until(() =>
        {
            Require(!c.IsFaulted && !t.IsFaulted, c.FaultReason ?? t.FaultReason);
            return c.AutomaticPhase == CellRunController.AutomaticTransferPhase.Completed && c.State == CellRunState.Stopped;
        }, "Held path did not finish after the new Start.");
        Require(t.TryGet(id, out var result) && result.Location == ProductLocation.OutputA && result.Destination == ProductDestination.A &&
            item.IsReady && item.Owner == null && sg.HeldItem == null && fg.HeldItem == null &&
            sq.GripCount == 1 && sq.ReleaseCount == 1 && fq.GripCount == 1 && fq.ReleaseCount == 1 &&
            t.InputProductId == null && t.ScaraProductId == null && t.HandoffProductId == null && t.FanucProductId == null &&
            t.Count == 1 && t.WaitingSnapshot().Count == 0, "Completion identity/ownership/action counts mismatch.");
        float positionError = Vector3.Distance(item.Body.position, l.OutputA.position);
        float rotationError = RobotGripper.RotationError(item.Body.rotation, l.OutputA.rotation);
        Require(positionError <= .002f && rotationError <= .5f && client.ExecutionAttempts == 2, "Output pose or execution count mismatch.");
        int posts = p.SuccessfulPosts;
        await Until(() => p.SuccessfulPosts >= posts + 2, "Final state upload missing.");
        var final = (await Send("GET", path + "/state")).body["snapshot"];
        var events = (JArray)(await Send("GET", path + "/events")).body;
        Require((string)final["state"] == "Stopped" &&
            (string)((JArray)final["products"]["records"]).Single(r => (string)r["id"] == id)["location"] == "OutputA" && events.Count == 4,
            "Final remote state or cross-restart event history mismatch.");
        var report = new { passed = true, reconnectDoesNotResume = true, freshHeldStateReceived = true, oldServerRequest = 409,
            newStartCompletes = true, executionAttempts = 2, commandEventsAcrossRestart = 4, registered = 1, completedA = 1,
            removed = 0, confirmedLost = 0, verifiedRemaining = 0, unconfirmed = 0,
            scaraGrips = 1, scaraReleases = 1, fanucGrips = 1, fanucReleases = 1,
            positionErrorMetres = positionError, rotationErrorDegrees = rotationError, cellFaulted = false, finalServerState = "Stopped" };
        File.WriteAllText("Logs/LW19/held-outage-restored.json", JsonConvert.SerializeObject(report, Formatting.Indented));
        return report;
    }

    private static string HeldFingerprint(LineWatchCellLayout l, GrippableItem item)
    {
        var c = l.GetComponent<CellRunController>(); var t = l.GetComponent<CellProductTracker>();
        var sq = l.Scara.GetComponent<RobotWaypointSequence>(); var fq = l.Fanuc.GetComponent<RobotWaypointSequence>();
        return JsonConvert.SerializeObject(new { c.State, c.AutomaticPhase, c.AutomaticProductId, c.HasControlledSequence,
            controlled = c.ControlledSequence != null ? c.ControlledSequence.GetInstanceID() : 0,
            records = t.Snapshot(), fifo = t.WaitingSnapshot(), t.InputProductId, t.ScaraProductId, t.HandoffProductId, t.FanucProductId,
            owner = item.Owner != null ? item.Owner.GetInstanceID() : 0,
            scara = new { sq.ProgramRevision, sq.State, sq.StepIndex, sq.GripCount, sq.ReleaseCount,
                current = new[] { l.Scara.Axis1.CurrentPosition, l.Scara.Axis2.CurrentPosition, l.Scara.Axis3.CurrentPosition, l.Scara.Axis4.CurrentPosition },
                target = new[] { l.Scara.Axis1.TargetPosition, l.Scara.Axis2.TargetPosition, l.Scara.Axis3.TargetPosition, l.Scara.Axis4.TargetPosition } },
            fanuc = new { fq.ProgramRevision, fq.State, fq.StepIndex, fq.GripCount, fq.ReleaseCount,
                current = l.Fanuc.Joints.Select(j => j.CurrentPosition).ToArray(), target = l.Fanuc.Joints.Select(j => j.TargetPosition).ToArray() } });
    }

    private static async Task<(Guid id, string json)> Submit(string path, string action)
    {
        var state = await Send("GET", path + "/state"); Guid id = Guid.NewGuid();
        string json = JsonConvert.SerializeObject(new { commandId = id, action, serverInstanceId = (string)state.body["serverInstanceId"],
            sessionId = (string)state.body["snapshot"]["sessionId"] });
        var result = await Send("POST", path + "/commands", json);
        Require(result.code == 202, "Command not accepted: " + result.body); return (id, json);
    }
    private static async Task Succeeded(string path, Guid id)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            var result = await Send("GET", path + "/commands/" + id);
            Require(result.code == 200, "Command lookup failed.");
            if ((string)result.body["status"] != "Pending")
            { Require((string)result.body["status"] == "Succeeded", "Execution rejected: " + result.body); return; }
            Require(watch.Elapsed.TotalSeconds < 8, "Result reporting timeout."); await Task.Delay(20);
        }
    }
    private static async Task<(long code, JToken body)> Send(string method, string url, string json = null)
    {
        using (var request = new UnityWebRequest(url, method))
        {
            request.timeout = 3; request.downloadHandler = new DownloadHandlerBuffer();
            if (json != null) { request.uploadHandler = new UploadHandlerRaw(System.Text.Encoding.UTF8.GetBytes(json)); request.SetRequestHeader("Content-Type", "application/json"); }
            var operation = request.SendWebRequest(); await Until(() => operation.isDone, "HTTP timeout.");
            Require(request.responseCode > 0, request.error); return (request.responseCode, JToken.Parse(request.downloadHandler.text));
        }
    }
    private static async Task Until(Func<bool> condition, string message)
    { var watch = Stopwatch.StartNew(); while (!condition()) { Require(watch.Elapsed.TotalSeconds < 35, message); await Task.Delay(5); } }
    private static void Require(bool valid, string message) { if (!valid) throw new Exception(message); }
}
