using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Rendering;

namespace LineWatch
{
    // Opt-in observer. Attaching this component never starts the cell or changes product ownership.
    [DisallowMultipleComponent]
    public sealed class CellPerformanceRecorder : MonoBehaviour
    {
        public const double DefaultWarmupSeconds = 10;
        public const double DefaultMeasurementSeconds = 180;
        private const int PreallocatedSamplesPerSecond = 3000;
        public enum CaptureState { Idle, WarmingUp, Recording, Completed, Interrupted }
        public CaptureState State { get; private set; }
        public Report LastReport { get; private set; }
        public int SampleCount => samples != null ? samples.Count : LastReport?.FrameIntervalMs.Samples ?? 0;

        private struct Sample { public double FrameMs, CpuMs, GpuMs, GcBytes; }
        private List<Sample> samples;
        private readonly FrameTiming[] timings = new FrameTiming[1];
        private ProfilerRecorder gcRecorder;
        private CellRunController cell;
        private CellProductTracker tracker;
        private CellStatePublisher publisher;
        private Camera observedCamera;
        private Conditions conditions;
        private double warmup, duration, warmupUntil, measuredAt = -1;
        private DateTime? measuredUtc;
        private ulong lastTimingStamp;
        private int completedBefore, stoppedFrames, runningFrames, pausedFrames, faultedFrames;
        private int[] gcBefore;
        private MemoryReading memoryBefore;
        private bool conditionsChanged;

        public bool TryBegin(out string error, double warmupSeconds = DefaultWarmupSeconds, double measurementSeconds = DefaultMeasurementSeconds)
        {
            error = null;
            if (!Application.isPlaying || !isActiveAndEnabled) { error = "활성 Play 상태에서 측정을 시작하세요."; return false; }
            if (State == CaptureState.WarmingUp || State == CaptureState.Recording) { error = "이미 성능 측정 중입니다."; return false; }
            if (double.IsNaN(warmupSeconds) || double.IsInfinity(warmupSeconds) || warmupSeconds < 0 || warmupSeconds > 60 ||
                double.IsNaN(measurementSeconds) || double.IsInfinity(measurementSeconds) || measurementSeconds < .1 || measurementSeconds > 600)
            { error = "준비 시간은 0~60초, 측정 시간은 0.1~600초여야 합니다."; return false; }
            cell = GetComponent<CellRunController>(); tracker = GetComponent<CellProductTracker>(); publisher = GetComponent<CellStatePublisher>();
            if (cell == null || tracker == null || GetComponent<LineWatchCellLayout>() == null)
            { error = "LineWatch 셀 루트에 기록기를 연결하세요."; return false; }
            // Allocate before warmup. If an unusually fast run grows this buffer, report that fact.
            samples = new List<Sample>((int)Math.Ceiling(measurementSeconds * PreallocatedSamplesPerSecond) + 16);
            gcRecorder = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame", 1);
            warmup = warmupSeconds; duration = measurementSeconds; warmupUntil = Time.realtimeSinceStartupAsDouble + warmup;
            measuredAt = -1; measuredUtc = null; conditions = null; memoryBefore = null; gcBefore = null;
            LastReport = null; lastTimingStamp = 0; conditionsChanged = false;
            stoppedFrames = runningFrames = pausedFrames = faultedFrames = 0;
            State = CaptureState.WarmingUp;
            return true;
        }

        private void Update()
        {
            if (State != CaptureState.WarmingUp && State != CaptureState.Recording) return;
            double now = Time.realtimeSinceStartupAsDouble;
            bool hasTiming = false;
            if (FrameTimingManager.IsFeatureEnabled())
            {
                FrameTimingManager.CaptureFrameTimings();
                hasTiming = FrameTimingManager.GetLatestTimings(1, timings) > 0;
            }
            if (State == CaptureState.WarmingUp)
            {
                if (now < warmupUntil) return;
                observedCamera = Camera.main; conditions = ReadConditions();
                completedBefore = CompletedProducts(); memoryBefore = ReadMemory(); gcBefore = Collections();
                measuredUtc = DateTime.UtcNow; measuredAt = Time.realtimeSinceStartupAsDouble;
                if (hasTiming) lastTimingStamp = timings[0].frameStartTimestamp;
                State = CaptureState.Recording;
                return;
            }
            if (now - measuredAt >= duration) { Finish(true, null); return; }
            conditionsChanged |= Screen.width != conditions.Width || Screen.height != conditions.Height ||
                Time.timeScale != conditions.TimeScale || QualitySettings.vSyncCount != conditions.VSyncCount ||
                Application.targetFrameRate != conditions.TargetFrameRate || Camera.main != observedCamera ||
                (observedCamera != null && (!observedCamera.transform.position.Equals(conditions.CameraPosition) ||
                !observedCamera.transform.rotation.Equals(conditions.CameraRotation) || observedCamera.orthographicSize != conditions.CameraSize));
            double cpu = double.NaN, gpu = double.NaN;
            if (hasTiming && timings[0].frameStartTimestamp != 0 && timings[0].frameStartTimestamp != lastTimingStamp)
            {
                lastTimingStamp = timings[0].frameStartTimestamp;
                cpu = timings[0].cpuFrameTime > 0 ? timings[0].cpuFrameTime : double.NaN;
                gpu = timings[0].gpuFrameTime > 0 ? timings[0].gpuFrameTime : double.NaN;
            }
            samples.Add(new Sample { FrameMs = Time.unscaledDeltaTime * 1000d, CpuMs = cpu, GpuMs = gpu,
                GcBytes = gcRecorder.Valid && gcRecorder.Count > 0 ? gcRecorder.LastValue : double.NaN });
            switch (cell.State)
            {
                case CellRunState.Running: runningFrames++; break;
                case CellRunState.Paused: pausedFrames++; break;
                case CellRunState.Faulted: faultedFrames++; break;
                default: stoppedFrames++; break;
            }
        }

        public bool TryStopCapture(out string error)
        {
            error = null;
            if (State != CaptureState.WarmingUp && State != CaptureState.Recording) { error = "진행 중인 측정이 없습니다."; return false; }
            Finish(false, "측정 중지 요청"); return true;
        }

        private void OnDisable()
        {
            if (State == CaptureState.WarmingUp || State == CaptureState.Recording) Finish(false, "기록기 비활성화 또는 Play 종료");
        }

        private void Finish(bool complete, string reason)
        {
            double seconds = measuredAt >= 0 ? Time.realtimeSinceStartupAsDouble - measuredAt : 0;
            var memoryAfter = ReadMemory(); var gcAfter = Collections();
            int completedAfter = CompletedProducts();
            gcRecorder.Dispose();
            LastReport = new Report {
                Completed = complete, InterruptedReason = reason, MeasuredStartUtc = measuredUtc, EndUtc = DateTime.UtcNow,
                WarmupSeconds = warmup, RequestedSeconds = duration, ActualSeconds = seconds, Environment = conditions,
                ConditionsChanged = conditionsChanged, BufferGrew = samples.Capacity > (int)Math.Ceiling(duration * PreallocatedSamplesPerSecond) + 16,
                FrameIntervalMs = MetricSummary.From(samples.Select(s => s.FrameMs)),
                CpuTotalMs = MetricSummary.From(samples.Select(s => s.CpuMs)), GpuMs = MetricSummary.From(samples.Select(s => s.GpuMs)),
                GcAllocatedBytesPerFrame = MetricSummary.From(samples.Select(s => s.GcBytes)),
                GcAllocatedBytes = samples.Any(s => !double.IsNaN(s.GcBytes)) ? (double?)samples.Where(s => !double.IsNaN(s.GcBytes)).Sum(s => s.GcBytes) : null,
                MemoryBefore = memoryBefore, MemoryAfter = memoryAfter,
                CollectionsByGeneration = gcBefore == null ? null : gcAfter.Select((n, i) => n - gcBefore[i]).ToArray(),
                CompletedProductsBefore = measuredAt >= 0 ? completedBefore : (int?)null, CompletedProductsAfter = completedAfter,
                ProductsPerMinute = measuredAt >= 0 && seconds > 0 ? (completedAfter - completedBefore) * 60d / seconds : (double?)null,
                RunningFrames = runningFrames, PausedFrames = pausedFrames, StoppedFrames = stoppedFrames, FaultedFrames = faultedFrames,
                NetworkAtEnd = publisher != null ? publisher.ConnectionState.ToString() : "Absent"
            };
            samples = null;
            State = complete ? CaptureState.Completed : CaptureState.Interrupted;
        }

        public bool TryWriteReport(string path, out string error)
        {
            error = null;
            if (LastReport == null || State == CaptureState.WarmingUp || State == CaptureState.Recording)
            { error = "완료 또는 중단된 측정 결과가 필요합니다."; return false; }
            try
            {
                string fullPath = Path.GetFullPath(path); Directory.CreateDirectory(Path.GetDirectoryName(fullPath));
                File.WriteAllText(fullPath, JsonConvert.SerializeObject(LastReport, Formatting.Indented)); return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
            { error = ex.Message; return false; }
        }

        private int CompletedProducts() => tracker.Snapshot().Count(r => r.Location == ProductLocation.OutputA || r.Location == ProductLocation.OutputB);
        private static int[] Collections() => new[] { GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2) };
        private static MemoryReading ReadMemory() => new MemoryReading { UnityAllocatedBytes = Profiler.GetTotalAllocatedMemoryLong(),
            UnityReservedBytes = Profiler.GetTotalReservedMemoryLong(), ManagedUsedBytes = Profiler.GetMonoUsedSizeLong() };

        private Conditions ReadConditions()
        {
            var layouts = FindObjectsByType<LineWatchCellLayout>(FindObjectsSortMode.None);
            var own = GetComponent<LineWatchCellLayout>();
            return new Conditions {
                IsEditor = Application.isEditor, DevelopmentBuild = Debug.isDebugBuild, UnityVersion = Application.unityVersion,
                BuildGuid = Application.buildGUID, ProductVersion = Application.version,
                Scene = gameObject.scene.path, Platform = Application.platform.ToString(), Cpu = SystemInfo.processorType,
                LogicalCores = SystemInfo.processorCount, SystemMemoryMiB = SystemInfo.systemMemorySize, Gpu = SystemInfo.graphicsDeviceName,
                GraphicsApi = SystemInfo.graphicsDeviceType.ToString(), GpuMemoryMiB = SystemInfo.graphicsMemorySize,
                Width = Screen.width, Height = Screen.height, TimeScale = Time.timeScale, VSyncCount = QualitySettings.vSyncCount,
                TargetFrameRate = Application.targetFrameRate, Quality = QualitySettings.names[QualitySettings.GetQualityLevel()],
                RenderPipeline = GraphicsSettings.currentRenderPipeline != null ? GraphicsSettings.currentRenderPipeline.name : "BuiltIn",
                ActiveCells = layouts.Length, ScaraRobots = layouts.Count(l => l.Scara != null && l.Scara.isActiveAndEnabled),
                FanucRobots = layouts.Count(l => l.Fanuc != null && l.Fanuc.isActiveAndEnabled), TrackedCell = name,
                CameraPosition = observedCamera != null ? observedCamera.transform.position : Vector3.zero,
                CameraRotation = observedCamera != null ? observedCamera.transform.rotation : Quaternion.identity,
                CameraSize = observedCamera != null ? observedCamera.orthographicSize : 0,
                FrameTimingEnabled = FrameTimingManager.IsFeatureEnabled(), NetworkAtStart = publisher != null ? publisher.ConnectionState.ToString() : "Absent",
                ScaraRotaryDegreesPerSecond = new[] { own.Scara.Axis1.SpeedDegreesPerSecond, own.Scara.Axis2.SpeedDegreesPerSecond, own.Scara.Axis4.SpeedDegreesPerSecond },
                ScaraSlideMetresPerSecond = own.Scara.Axis3.SpeedMetresPerSecond,
                FanucDegreesPerSecond = own.Fanuc.Joints.Select(a => a.SpeedDegreesPerSecond).ToArray()
            };
        }

        public sealed class MetricSummary
        {
            public int Samples;
            public double? Median, P95;
            public static MetricSummary From(IEnumerable<double> values)
            {
                var sorted = values.Where(n => !double.IsNaN(n) && !double.IsInfinity(n) && n >= 0).OrderBy(n => n).ToArray();
                int n = sorted.Length;
                return new MetricSummary { Samples = n,
                    Median = n == 0 ? (double?)null : n % 2 == 1 ? sorted[n / 2] : (sorted[n / 2 - 1] + sorted[n / 2]) * .5,
                    P95 = n == 0 ? (double?)null : sorted[(int)Math.Ceiling(n * .95) - 1] };
            }
        }
        public sealed class MemoryReading { public long UnityAllocatedBytes, UnityReservedBytes, ManagedUsedBytes; }
        public sealed class Conditions
        {
            public bool IsEditor, DevelopmentBuild, FrameTimingEnabled;
            public string UnityVersion, BuildGuid, ProductVersion, Scene, Platform, Cpu, Gpu, GraphicsApi, Quality, RenderPipeline, TrackedCell, NetworkAtStart;
            public int LogicalCores, SystemMemoryMiB, GpuMemoryMiB, Width, Height, VSyncCount, TargetFrameRate, ActiveCells, ScaraRobots, FanucRobots;
            public float TimeScale, CameraSize;
            public float[] ScaraRotaryDegreesPerSecond, FanucDegreesPerSecond;
            public float ScaraSlideMetresPerSecond;
            [JsonIgnore] public Vector3 CameraPosition;
            [JsonIgnore] public Quaternion CameraRotation;
            public float[] CameraPositionMetres => new[] { CameraPosition.x, CameraPosition.y, CameraPosition.z };
            public float[] CameraQuaternion => new[] { CameraRotation.x, CameraRotation.y, CameraRotation.z, CameraRotation.w };
        }
        public sealed class Report
        {
            public int SchemaVersion = 1;
            public string Scope = "Frame metrics preparation; workload orchestration and per-robot IK statistics are not implemented here. Editor captures are diagnostics, not Player baselines.";
            public string TimingSource = "FrameTimingManager completed frame timestamps, deduplicated; CPU total includes waits. Missing timing/GC samples are null, not zero.";
            public bool Completed, ConditionsChanged, BufferGrew;
            public string InterruptedReason, NetworkAtEnd;
            public DateTime? MeasuredStartUtc;
            public DateTime EndUtc;
            public double WarmupSeconds, RequestedSeconds, ActualSeconds;
            public Conditions Environment;
            public MetricSummary FrameIntervalMs, CpuTotalMs, GpuMs, GcAllocatedBytesPerFrame;
            public double? GcAllocatedBytes, ProductsPerMinute;
            public MemoryReading MemoryBefore, MemoryAfter;
            public int[] CollectionsByGeneration;
            public int? CompletedProductsBefore;
            public int CompletedProductsAfter, RunningFrames, PausedFrames, StoppedFrames, FaultedFrames;
        }
    }
}
