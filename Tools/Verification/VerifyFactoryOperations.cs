using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using LineWatch;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

public static class VerifyFactoryOperations
{
    public static async Task<object> Run()
    {
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused && Time.timeScale == 1, "Use fresh unpaused Play at normal clock.");
        var l = UnityEngine.Object.FindFirstObjectByType<LineWatchCellLayout>();
        var c = l.GetComponent<CellRunController>(); var t = l.GetComponent<CellProductTracker>(); var d = l.GetComponent<CellIncidentDirector>();
        var hud = l.GetComponent<FactoryOperationsHud>(); var demo = l.GetComponent<CellPlayDemo>();
        Require(demo.Started && demo.Continuous && demo.ResidentTarget == 8 && d.IntervalSeconds == 120, "Continuous/incident setup failed.");
        Require(l.Scara.Axis1.SpeedDegreesPerSecond == 180 && l.Scara.Axis2.SpeedDegreesPerSecond == 180 && l.Scara.Axis4.SpeedDegreesPerSecond == 180 &&
            Mathf.Abs(l.Scara.Axis3.SpeedMetresPerSecond - .3f) < .000001f && l.Fanuc.Joints.All(a => a.SpeedDegreesPerSecond == 120), "6x axis profile failed.");
        await Task.Delay(300);
        var ui = hud.Document.rootVisualElement;
        Require(ui.Q("equipment-list").childCount == 5 && ui.Q<Label>("cell-state").text == "운전 중" && ui.Q("product-rows").worldBound.width > 0, "HUD binding/layout failed.");
        Directory.CreateDirectory("Logs/FactoryOperations");
        ScreenCapture.CaptureScreenshot("Logs/FactoryOperations/normal.png");
        var start = DateTime.UtcNow;
        while (d.Current == null)
        {
            Require(!c.IsFaulted && !t.IsFaulted, c.FaultReason ?? t.FaultReason);
            Require((DateTime.UtcNow - start).TotalSeconds < 150, "120-second automatic incident timed out.");
            await Task.Delay(20);
        }
        Require(d.RunningSeconds >= 119.9 && c.IsFaulted && d.HasUnresolvedCause, "Automatic interlock did not trigger at 120 running seconds.");
        var automaticKind = d.Current.Kind; var rows = new List<object>();
        await CheckRecovery(true);
        foreach (CellIncidentDirector.IncidentKind kind in Enum.GetValues(typeof(CellIncidentDirector.IncidentKind)))
        {
            if (kind == automaticKind) continue;
            Require(d.TryTriggerIncident(kind, out var error), error);
            await CheckRecovery(false);
        }
        await Task.Delay(300);
        Require(c.State == CellRunState.Running && !c.IsFaulted && !t.IsFaulted && d.Current == null && d.ResolvedCount == 3 && d.SecondsToNext > 119,
            "Explicit recovery did not restart the next interval.");
        Require(t.Snapshot().All(r => r.Location != ProductLocation.Lost && r.Location != ProductLocation.Removed) && t.OutfeedSnapshot().Any(r => r.Dispatched), "Conservation/real dispatch failed.");
        ScreenCapture.CaptureScreenshot("Logs/FactoryOperations/recovered.png");
        var report = new { passed = true, speedFromOriginal = 6, timeScale = Time.timeScale, residentTarget = 8, devices = 5,
            automaticPeriodSeconds = d.IntervalSeconds, automaticKind = automaticKind.ToString(), d.RunningSeconds, registered = t.Count,
            completed = t.DispatchedOutfeedCount, normalRecoveryCases = rows, buttonInputInjected = false, screenshots = "Logs/FactoryOperations" };
        File.WriteAllText("Logs/FactoryOperations/verification.json", JsonConvert.SerializeObject(report, Formatting.Indented));
        return report;

        async Task CheckRecovery(bool automatic)
        {
            var incident = d.Current;
            Require(!c.CanExecute(CellRunCommand.Reset, out _) && !d.TryRecoverAndResume(out _), "Unresolved cause allowed reset/resume.");
            d.enabled = false; d.enabled = true;
            Require(d.HasUnresolvedCause && c.IsFaulted && !c.CanExecute(CellRunCommand.Reset, out _), "Re-enable cleared the cause/latch.");
            await Task.Delay(300);
            var queue = t.WaitingSnapshot().ToArray(); var ids = t.Snapshot().Select(r => r.Id).ToArray();
            var positions = t.Snapshot().Where(r => t.TryGetItem(r.Id, out _)).ToDictionary(r => r.Id, r => { t.TryGetItem(r.Id, out var item); return item.Body.position; });
            Require(ui.Q<Label>("alarm-title").text == incident.Title && ui.Q<Button>("remedy").enabledInHierarchy && !ui.Q<Button>("recover").enabledInHierarchy, "Fault UI instructions/buttons incorrect.");
            if (automatic) ScreenCapture.CaptureScreenshot("Logs/FactoryOperations/fault.png");
            await Task.Delay(100);
            Require(t.WaitingSnapshot().SequenceEqual(queue) && t.Snapshot().Select(r => r.Id).SequenceEqual(ids), "Fault changed IDs/FIFO.");
            foreach (var p in positions) Require(t.TryGetItem(p.Key, out var item) && Vector3.Distance(item.Body.position,p.Value)<.00001f, "Fault moved product.");
            Require(d.TryApplyRemedy(out var error) && c.IsFaulted && !d.HasUnresolvedCause, error ?? "Remedy cleared cell latch automatically.");
            await Task.Delay(300);
            Require(ui.Q<Button>("recover").enabledInHierarchy && ui.Q<Label>("repair-step").text.Contains("원인 조치 완료"), "Remedied UI did not offer explicit recovery.");
            Require(d.TryRecoverAndResume(out error), error);
            Require(!c.IsFaulted && c.State == CellRunState.Running && !t.IsFaulted, "Recovery failed.");
            rows.Add(new { automatic, kind = incident.Kind.ToString(), equipment = incident.EquipmentId, idsAndFifoPreserved = true, positionsPreserved = true,
                causeClearDidNotReset = true, explicitRecovery = true });
        }
    }
    private static void Require(bool value,string message) { if(!value) throw new InvalidOperationException(message); }
}
