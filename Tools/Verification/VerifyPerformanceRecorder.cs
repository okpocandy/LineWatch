using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LineWatch;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEngine;

public static class VerifyPerformanceRecorder
{
    public static async Task<object> Run()
    {
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused, "Use fresh unpaused LineWatch Play.");
        var l = UnityEngine.Object.FindFirstObjectByType<LineWatchCellLayout>();
        var cell = l.GetComponent<CellRunController>(); var tracker = l.GetComponent<CellProductTracker>();
        Require(cell.State == CellRunState.Stopped && !cell.IsFaulted && tracker.Count == 1 && tracker.TryGetItem(tracker.InputProductId, out _), "Use untouched cell.");
        tracker.TryGetItem(tracker.InputProductId, out var item);
        var inputId = tracker.InputProductId; var beforePosition = item.Body.position; var beforeRotation = item.Body.rotation;
        var median = CellPerformanceRecorder.MetricSummary.From(Enumerable.Range(1, 20).Select(n => (double)n));
        var missing = CellPerformanceRecorder.MetricSummary.From(new[] { double.NaN, double.PositiveInfinity });
        Require(median.Median == 10.5 && median.P95 == 19 && missing.Samples == 0 && missing.Median == null && missing.P95 == null, "Median/P95 or unavailable semantics failed.");
        var recorder = l.gameObject.AddComponent<CellPerformanceRecorder>();
        try
        {
            Require(recorder.TryBegin(out var error, .25, 2), error);
            Require(!recorder.TryBegin(out _, .25, 2) && recorder.State == CellPerformanceRecorder.CaptureState.WarmingUp, "Duplicate begin changed capture.");
            var start = DateTime.UtcNow;
            while (recorder.State != CellPerformanceRecorder.CaptureState.Completed)
            {
                Require((DateTime.UtcNow - start).TotalSeconds < 20, "Capture did not advance/finish.");
                await Task.Delay(1);
            }
            var report = recorder.LastReport;
            Require(report.Completed && report.ActualSeconds >= 2 && report.FrameIntervalMs.Samples >= 2 && report.FrameIntervalMs.Median > 0 &&
                report.FrameIntervalMs.P95 >= report.FrameIntervalMs.Median && report.Environment.IsEditor && report.Environment.ActiveCells == 1 &&
                report.Environment.ScaraRobots == 1 && report.Environment.FanucRobots == 1 && !report.ConditionsChanged && report.RunningFrames == 0 &&
                report.StoppedFrames == report.FrameIntervalMs.Samples && report.CompletedProductsBefore == 0 && report.CompletedProductsAfter == 0,
                "Live frame/context/idle workload summary failed.");
            Require(cell.State == CellRunState.Stopped && !cell.IsFaulted && !tracker.IsFaulted && tracker.Count == 1 && tracker.InputProductId == inputId &&
                item.Owner == null && item.Body.position == beforePosition && item.Body.rotation == beforeRotation, "Observer changed cell/product state.");
            const string path = "Logs/Performance/editor-recorder-smoke.json";
            Require(recorder.TryWriteReport(path, out error), error);
            var json = JObject.Parse(File.ReadAllText(path));
            Require((bool)json["Environment"]["IsEditor"] && (int)json["FrameIntervalMs"]["Samples"] == report.FrameIntervalMs.Samples &&
                (string)json["Scope"] != null && json["CpuTotalMs"]["Median"].Type != JTokenType.Undefined, "Saved report contract failed.");
            return new { passed = true, editorDiagnosticOnly = true, measuredSeconds = report.ActualSeconds, samples = report.FrameIntervalMs.Samples,
                cpuSamples = report.CpuTotalMs.Samples, gpuSamples = report.GpuMs.Samples, gcSamples = report.GcAllocatedBytesPerFrame.Samples,
                duplicateBeginRejected = true, cellAndProductPreserved = true, report = path };
        }
        finally { UnityEngine.Object.Destroy(recorder); }
    }
    private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
}
