using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LineWatch;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;

// One continuous scenario: the initial A parcel, then one B parcel supplied from the extended rail.
public static class VerifyFactoryExpansion
{
    public static async Task<object> Run()
    {
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused, "Use fresh unpaused Play.");
        var l = UnityEngine.Object.FindFirstObjectByType<LineWatchCellLayout>();
        var t = l.GetComponent<CellProductTracker>(); var c = l.GetComponent<CellRunController>();
        var sg = l.Scara.GetComponent<RobotGripper>(); var fg = l.Fanuc.GetComponent<RobotGripper>();
        var sq = l.Scara.GetComponent<RobotWaypointSequence>(); var fq = l.Fanuc.GetComponent<RobotWaypointSequence>();
        Require(t.Count == 1 && c.State == CellRunState.Stopped && !c.IsFaulted, "Use untouched LineWatch.");
        string firstId = t.InputProductId;
        Require(t.TryGetItem(firstId, out var first) && first.IsReady, "Initial carton is not ready.");
        var next = UnityEngine.Object.Instantiate(l.ProductPrefab);
        next.Body.position = l.InputStop.position + Vector3.right * 2.7f;
        next.Body.rotation = l.InputStop.rotation;
        Require(next.IsReady && t.TryRegister(next, "FACTORY-B", ProductDestination.B, out var error), "New carton registration failed.");
        float originalScale = Time.timeScale; bool moved = false;
        var rows = new System.Collections.Generic.List<object>();
        try
        {
            Time.timeScale = 3;
            Require(c.TryPrepareContinuousTransfer(out error) && c.TryExecute(CellRunCommand.Start, out error), error);
            foreach (var item in new[] { first, next })
            {
                bool scaraHeld = false, fanucHeld = false;
                await Until(() =>
                {
                    Require(!c.IsFaulted && !t.IsFaulted, c.FaultReason ?? t.FaultReason);
                    if (item == next && Vector3.Distance(item.Body.position, l.InputStop.position) < 2.5f) moved = true;
                    if (item.Owner == sg) { scaraHeld = true; Require(sg.HeldItem == item && t.ScaraProductId == item.ProductId, "SCARA identity mismatch."); }
                    if (item.Owner == fg) { fanucHeld = true; Require(fg.HeldItem == item && t.FanucProductId == item.ProductId, "FANUC identity mismatch."); }
                    return fq.CycleItem == item && fq.State == RobotWaypointSequence.RunState.Completed;
                });
                var output = item == first ? l.OutputA : l.OutputB;
                var location = item == first ? ProductLocation.OutputA : ProductLocation.OutputB;
                Require(scaraHeld && fanucHeld && sq.GripCount == 1 && sq.ReleaseCount == 1 && fq.GripCount == 1 && fq.ReleaseCount == 1, "Actual two-robot actions missing.");
                Require(t.TryGet(item.ProductId, out var record) && record.Location == location && item.Owner == null && item.IsReady, "Output state mismatch.");
                float positionError = Vector3.Distance(item.Body.position, output.position);
                float rotationError = RobotGripper.RotationError(item.Body.rotation, output.rotation);
                Require(positionError <= .002f && rotationError <= .5f, "Actual output alignment failed.");
                rows.Add(new { id = item.ProductId, location = location.ToString(), positionError, rotationError, scaraHeld, fanucHeld });
            }
            Require(moved && !c.IsFaulted && !t.IsFaulted && first.Owner == null && next.Owner == null && sg.HeldItem == null && fg.HeldItem == null, "Extended rail supply/physical state failed.");
            Require(t.Snapshot().Count == 2 && t.Snapshot().All(r => r.Location == ProductLocation.OutputA || r.Location == ProductLocation.OutputB) && t.WaitingSnapshot().Count == 0, "Conservation failed.");
            var report = new { passed = true, suppliedDistanceMetres = 2.7f, rows, registered = 2, completed = 2, unconfirmed = 0,
                vendorRuntimeScripts = l.GetComponentsInChildren<MonoBehaviour>(true).Count(x => x != null && x.GetType().Namespace == "realvirtual"),
                scope = "FactoryParcel A/B, extended input supply; no full regression or collision-avoidance certification." };
            Directory.CreateDirectory("Logs/FactoryExpansion");
            File.WriteAllText("Logs/FactoryExpansion/verification.json", JsonConvert.SerializeObject(report, Formatting.Indented));
            return report;
        }
        finally { Time.timeScale = originalScale; c.TryExecute(CellRunCommand.Stop, out _); }
    }
    private static async Task Until(Func<bool> condition)
    {
        var start = DateTime.UtcNow;
        while (!condition()) { Require((DateTime.UtcNow - start).TotalSeconds < 60, "Factory flow timed out."); await Task.Delay(1); }
    }
    private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
}
