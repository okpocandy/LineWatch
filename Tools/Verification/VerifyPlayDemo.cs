using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LineWatch;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;

// Production demo observer; commands use public APIs, never UI callbacks.
public static class VerifyPlayDemo
{
    public static async Task<object> Run()
    {
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused, "Use fresh Play.");
        var l = UnityEngine.Object.FindFirstObjectByType<LineWatchCellLayout>();
        var c = l.GetComponent<CellRunController>(); var t = l.GetComponent<CellProductTracker>();
        Require(l.GetComponent<CellPlayDemo>().Started && t.Count == CellPlayDemo.ProductCount, "Six-product startup failed.");
        bool prefeed = false, travelling = false, overlap = false, pauseStop = false;
        float scale = Time.timeScale;
        try
        {
            Time.timeScale = 3; var start = DateTime.UtcNow;
            while (c.AutomaticPhase != CellRunController.AutomaticTransferPhase.Completed || c.State != CellRunState.Stopped)
            {
                Healthy(); Require((DateTime.UtcNow - start).TotalSeconds < 100, "Conveyor demo timed out.");
                if (c.AutomaticPhase == CellRunController.AutomaticTransferPhase.Fanuc && t.InputProductId != null && t.InputProductId != c.AutomaticProductId) prefeed = true;
                foreach (var r in t.Snapshot().Where(r => r.Location == ProductLocation.OutfeedA || r.Location == ProductLocation.OutfeedB))
                {
                    Require(t.TryGetItem(r.Id, out var item) && item.Owner == null, "Outfeed original/owner missing.");
                    var source = r.Destination == ProductDestination.A ? l.OutputA : l.OutputB;
                    if (Vector3.Distance(item.Body.position, source.position) < .2f) continue;
                    travelling = true;
                    if (c.AutomaticProductId != r.Id) overlap = true;
                }
                if (travelling && !pauseStop)
                {
                    Require(c.TryExecute(CellRunCommand.Pause, out var error), error); await Task.Delay(30);
                    var queue = t.WaitingSnapshot().ToArray(); var input = t.InputProductId;
                    var held = t.Snapshot().Where(r => t.TryGetItem(r.Id, out var item) && item.Owner == null)
                        .ToDictionary(r => r.Id, r => { t.TryGetItem(r.Id, out var item); return item.Body.position; });
                    await Task.Delay(100); CheckStill();
                    Require(c.TryExecute(CellRunCommand.Stop, out error), error); await Task.Delay(100); CheckStill();
                    Require(c.TryExecute(CellRunCommand.Start, out error), error); pauseStop = true;
                    void CheckStill()
                    {
                        Require(t.InputProductId == input && t.WaitingSnapshot().SequenceEqual(queue), "Paused/stopped Input or FIFO changed.");
                        foreach (var p in held) Require(t.TryGetItem(p.Key, out var item) && Vector3.Distance(item.Body.position, p.Value) < .00001f, "Belt moved while paused/stopped.");
                    }
                }
                await Task.Delay(1);
            }
            Healthy(); var records = t.Snapshot(); var receipts = t.OutfeedSnapshot();
            Require(prefeed && travelling && overlap && pauseStop, "Prefeed/outfeed/overlap/pause evidence missing.");
            Require(records.Count == 6 && records.Count(r => r.Location == ProductLocation.OutputA) == 3 && records.Count(r => r.Location == ProductLocation.OutputB) == 3 &&
                receipts.Length == 6 && receipts.All(r => r.Dispatched && r.ExitErrorMetres <= .002f) && !t.HasPendingOutfeed &&
                t.WaitingSnapshot().Count == 0 && t.InputProductId == null && t.ScaraProductId == null && t.HandoffProductId == null && t.FanucProductId == null &&
                records.All(r => !t.TryGetItem(r.Id, out _)), "Exit retirement/conservation failed.");
            var report = new { passed = true, registered = 6, completedA = 3, completedB = 3, unconfirmed = 0,
                prefeedBeforePreviousFanucCompletion = prefeed, outfeedTravelObserved = travelling, nextProductOverlappedOutfeed = overlap,
                pauseStopPreservedBeltsSlotsAndFifo = pauseStop, pitchMetres = CellProductTracker.ConveyorPitchMetres, receipts };
            Write("normal.json", report); return report;
        }
        catch (Exception ex) { Write("failed.json", new { error = ex.Message, state = c.State.ToString(), phase = c.AutomaticPhase.ToString(), c.FaultReason, trackerFault = t.FaultReason, records = t.Snapshot(), receipts = t.OutfeedSnapshot(), prefeed, travelling, overlap, pauseStop }); throw; }
        finally { Time.timeScale = scale; c.TryExecute(CellRunCommand.Stop, out _); }
        void Healthy() => Require(!c.IsFaulted && !t.IsFaulted, c.FaultReason ?? t.FaultReason);
    }

    public static async Task<object> MissingOutfeed()
    {
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused, "Use fresh Play.");
        var l = UnityEngine.Object.FindFirstObjectByType<LineWatchCellLayout>();
        var c = l.GetComponent<CellRunController>(); var t = l.GetComponent<CellProductTracker>();
        float scale = Time.timeScale;
        try
        {
            Time.timeScale = 3; string id = null; var start = DateTime.UtcNow;
            while (id == null)
            {
                Require(!c.IsFaulted && !t.IsFaulted && (DateTime.UtcNow - start).TotalSeconds < 30, "Outfeed not reached.");
                var r = t.Snapshot().FirstOrDefault(r => r.Location == ProductLocation.OutfeedA || r.Location == ProductLocation.OutfeedB);
                if (r != null && t.TryGetItem(r.Id, out var item) && item.Owner == null &&
                    Vector3.Distance(item.Body.position, (r.Destination == ProductDestination.A ? l.OutputA : l.OutputB).position) > .1f)
                { id = r.Id; UnityEngine.Object.Destroy(item.gameObject); }
                await Task.Delay(1);
            }
            for (int i = 0; i < 20 && !c.IsFaulted; i++) await Task.Delay(10);
            Require(c.IsFaulted && t.IsFaulted && t.FaultProductId == id && !t.WasDispatched(id) &&
                t.TryGet(id, out var unresolved) && (unresolved.Location == ProductLocation.OutfeedA || unresolved.Location == ProductLocation.OutfeedB), "Missing outfeed counted as completion/residual.");
            t.enabled = false; t.enabled = true; await Task.Delay(50);
            Require(c.IsFaulted && t.IsFaulted && !t.WasDispatched(id), "Re-enable cleared fault.");
            var report = new { passed = true, id, unconfirmedMissingOutfeed = 1, excludedFromCompleted = true, faultLatchedAfterReenable = true, t.FaultReason };
            Write("missing-outfeed.json", report); return report;
        }
        finally { Time.timeScale = scale; }
    }
    private static void Write(string name, object report) { Directory.CreateDirectory("Logs/Conveyors"); File.WriteAllText("Logs/Conveyors/" + name, JsonConvert.SerializeObject(report, Formatting.Indented)); }
    private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
}
