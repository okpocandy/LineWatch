using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using UnityEngine;

namespace LineWatch
{
    // Added to the build's scene copy only. Normal Editor Play continues using CellPlayDemo.
    [DefaultExecutionOrder(450)]
    [DisallowMultipleComponent]
    public sealed class CellBenchmarkRunner : MonoBehaviour
    {
        public const int WorkloadProducts = 20;
        public const string ServerUrl = "http://127.0.0.1:5089";
        private enum Phase { Display, Server, Capture, Finished }
        private Phase phase;
        private LineWatchCellLayout layout;
        private CellRunController cell;
        private CellProductTracker tracker;
        private CellStatePublisher publisher;
        private CellPerformanceRecorder recorder;
        private double warmup, seconds, deadline;
        private string reportPath;
        private bool quit;
        private int postsBefore;
        private CellSupplyStream stream;
        private string[] args;

        private void Awake()
        {
            args = Environment.GetCommandLineArgs();
            if (!args.Contains("--lw-benchmark")) { enabled = false; return; }
            var demo = GetComponent<CellPlayDemo>(); if (demo != null) demo.enabled = false;
            var incidents = GetComponent<CellIncidentDirector>(); if (incidents != null) incidents.enabled = false;
            var hud = GetComponent<FactoryOperationsHud>(); if (hud != null) hud.enabled = false;
            var ui = GetComponent<UnityEngine.UIElements.UIDocument>(); if (ui != null) ui.enabled = false;
            quit = args.Contains("--lw-quit");
            reportPath = Path.Combine(Application.persistentDataPath, "Performance", "one-cell.json");
            try
            {
                reportPath = Path.GetFullPath(Option("--lw-report", reportPath));
                warmup = double.Parse(Option("--lw-warmup", "10"), CultureInfo.InvariantCulture);
                seconds = double.Parse(Option("--lw-seconds", "180"), CultureInfo.InvariantCulture);
                if (double.IsNaN(warmup) || double.IsInfinity(warmup) || warmup < 0 || warmup > 60 ||
                    double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 1 || seconds > 180)
                    throw new InvalidOperationException("Use warmup 0..60 and measurement 1..180 seconds with the fixed 20-product workload.");
                layout = GetComponent<LineWatchCellLayout>(); cell = GetComponent<CellRunController>();
                tracker = GetComponent<CellProductTracker>(); publisher = GetComponent<CellStatePublisher>();
                if (layout == null || cell == null || tracker == null || publisher == null) throw new InvalidOperationException("Benchmark cell wiring missing.");
                QualitySettings.vSyncCount = 0; Application.targetFrameRate = -1; Time.timeScale = 1;
                Screen.SetResolution(1920, 1080, FullScreenMode.Windowed);
                deadline = Time.realtimeSinceStartupAsDouble + 10;
            }
            catch (Exception ex) { Finish(false, ex.Message); }
        }

        private void Update()
        {
            if (phase == Phase.Finished) return;
            try { Advance(); }
            catch (Exception ex) { Finish(false, ex.Message); }
        }
        private void Advance()
        {
            double now = Time.realtimeSinceStartupAsDouble;
            if (phase == Phase.Display)
            {
                if (Screen.width != 1920 || Screen.height != 1080)
                { if (now >= deadline) throw new InvalidOperationException("1920x1080 window was not established."); return; }
                phase = Phase.Server; deadline = now + 15;
            }
            if (phase == Phase.Server)
            {
                if (!publisher.CommandsReady)
                { if (now >= deadline) throw new InvalidOperationException("Local benchmark server handshake timed out: " + publisher.LastError); return; }
                if (tracker.Count != 1 || cell.State != CellRunState.Stopped || !layout.HasConveyors)
                    throw new InvalidOperationException("Use the initial single-product stopped conveyor cell.");
                stream = new CellSupplyStream(layout, WorkloadProducts, "BENCH-", true);
                if (!stream.TryFill(false, out var supplyError)) throw new InvalidOperationException(supplyError);
                recorder = gameObject.AddComponent<CellPerformanceRecorder>(); postsBefore = publisher.SuccessfulPosts;
                if (!cell.TryPrepareContinuousTransfer(out var e) || !cell.TryExecute(CellRunCommand.Start, out e) || !recorder.TryBegin(out e, warmup, seconds))
                    throw new InvalidOperationException(e);
                phase = Phase.Capture;
                return;
            }
            if (phase != Phase.Capture) return;
            if (cell.IsFaulted || tracker.IsFaulted) throw new InvalidOperationException(cell.FaultReason ?? tracker.FaultReason);
            if (publisher.ConnectionState != CellStatePublisher.LinkState.Online) throw new InvalidOperationException("Server disconnected during capture.");
            if (recorder.State == CellPerformanceRecorder.CaptureState.Completed) { Finish(true, null); return; }
            if (cell.State != CellRunState.Running) throw new InvalidOperationException("The fixed workload stopped before capture finished.");
            // This controlled workload has no removals/losses. Refill from exit receipts without allocating a snapshot per frame.
            if (!stream.TryFill(true, out var error)) throw new InvalidOperationException(error);
        }

        private void Finish(bool success, string error)
        {
            if (phase == Phase.Finished) return;
            phase = Phase.Finished;
            if (recorder != null && (recorder.State == CellPerformanceRecorder.CaptureState.WarmingUp || recorder.State == CellPerformanceRecorder.CaptureState.Recording))
                recorder.TryStopCapture(out _);
            if (cell != null && cell.State == CellRunState.Running && !cell.TryExecute(CellRunCommand.Stop, out var stopError))
            { success = false; error = error ?? stopError; }
            if (tracker != null && !tracker.TryCheckPhysicalState(out var physicalError)) { success = false; error = error ?? physicalError; }
            var metrics = recorder != null ? recorder.LastReport : null;
            bool fixedConditions = metrics != null && metrics.Completed && !metrics.ConditionsChanged && metrics.Environment != null &&
                !metrics.Environment.IsEditor && !metrics.Environment.DevelopmentBuild && metrics.Environment.Width == 1920 && metrics.Environment.Height == 1080 &&
                metrics.Environment.ActiveCells == 1 && metrics.Environment.ScaraRobots == 1 && metrics.Environment.FanucRobots == 1 &&
                metrics.Environment.TimeScale == 1 && metrics.Environment.VSyncCount == 0 && metrics.Environment.TargetFrameRate == -1 &&
                metrics.RunningFrames == metrics.FrameIntervalMs.Samples && metrics.PausedFrames == 0 && metrics.StoppedFrames == 0 && metrics.FaultedFrames == 0;
            success &= fixedConditions;
            if (!fixedConditions) error = error ?? "Fixed Player/frame/workload conditions did not hold.";
            var report = new {
                schemaVersion = 2, succeeded = success, failureReason = error, smoke = warmup < 10 || seconds < 180,
                frameBaselineReady = success && warmup >= 10 && seconds >= 180 && !metrics.BufferGrew && metrics.CpuTotalMs.Samples > 0 && metrics.GpuMs.Samples > 0,
                scope = "One SCARA + one FANUC, bounded resident FIFO replenishment; per-robot IK statistics and 5/10-cell comparison remain pending.",
                residentProductTarget = WorkloadProducts, totalRegisteredProducts = tracker != null ? tracker.Count : 0,
                replenishedProducts = stream != null ? Math.Max(0, stream.AddedProducts - WorkloadProducts + 1) : 0, pitchMetres = CellProductTracker.ConveyorPitchMetres,
                serverUrl = publisher != null ? publisher.ServerUrl : null, successfulPosts = publisher != null ? publisher.SuccessfulPosts - postsBefore : 0,
                stateAfterStop = cell != null ? cell.State.ToString() : null,
                recordsAfterStop = tracker != null ? tracker.Snapshot() : null, receipts = tracker != null ? tracker.OutfeedSnapshot() : null,
                metrics
            };
            int exitCode = success ? 0 : 1;
            try { Directory.CreateDirectory(Path.GetDirectoryName(reportPath)); File.WriteAllText(reportPath, JsonConvert.SerializeObject(report, Formatting.Indented)); }
            catch (Exception ex) { Debug.LogError("Benchmark report write failed: " + ex.Message); exitCode = 1; }
            if (!success) Debug.LogError("Benchmark failed: " + error);
            if (quit) Application.Quit(exitCode);
        }
        private string Option(string name, string fallback)
        {
            int i = Array.IndexOf(args, name);
            if (i < 0) return fallback;
            if (i + 1 >= args.Length || args[i + 1].StartsWith("--")) throw new ArgumentException("Missing value: " + name);
            return args[i + 1];
        }
    }
}
