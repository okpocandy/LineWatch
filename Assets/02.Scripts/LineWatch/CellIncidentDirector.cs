using System;
using System.Collections.Generic;
using UnityEngine;

namespace LineWatch
{
    // Training interlocks model causes without deleting goods, corrupting ownership, or faking PLC data.
    [DefaultExecutionOrder(600)]
    [DisallowMultipleComponent]
    public sealed class CellIncidentDirector : MonoBehaviour
    {
        public enum IncidentKind { PhotoeyeObstructed, OutfeedBlocked, ServoTemperature }
        public sealed class Incident
        {
            public int Number { get; internal set; }
            public IncidentKind Kind { get; internal set; }
            public string EquipmentId { get; internal set; }
            public string Title { get; internal set; }
            public string Detail { get; internal set; }
            public string Remedy { get; internal set; }
            public bool CausePresent { get; internal set; }
            public DateTime OccurredUtc { get; internal set; }
            public DateTime? ResolvedUtc { get; internal set; }
        }
        [SerializeField, Min(10)] private float intervalSeconds = 120;
        [SerializeField] private bool scheduleAutomatically = true;
        private readonly System.Random random = new System.Random();
        private readonly List<Incident> history = new List<Incident>();
        private CellRunController cell;
        private LineWatchCellLayout layout;
        private double elapsed;
        public Incident Current { get; private set; }
        public bool HasUnresolvedCause => Current != null && Current.CausePresent;
        public double RunningSeconds { get; private set; }
        public double SecondsToNext => Current == null ? Math.Max(0, intervalSeconds - elapsed) : 0;
        public float IntervalSeconds => intervalSeconds;
        public int ResolvedCount { get; private set; }
        public string LastError { get; private set; }
        public IReadOnlyList<Incident> History => history;

        private void Awake() { cell = GetComponent<CellRunController>(); layout = GetComponent<LineWatchCellLayout>(); }
        private void Update()
        {
            if (cell == null || cell.State != CellRunState.Running || cell.IsFaulted || Time.timeScale <= 0) return;
            RunningSeconds += Time.deltaTime;
            if (!scheduleAutomatically) return;
            if (Current != null) return;
            elapsed += Time.deltaTime;
            if (elapsed >= intervalSeconds) TryTriggerIncident((IncidentKind)random.Next(3), out _);
        }
        public bool TryTriggerIncident(IncidentKind kind, out string error)
        {
            error = null;
            if (!Application.isPlaying || !isActiveAndEnabled || cell == null || layout == null || Current != null ||
                cell.State != CellRunState.Running || cell.IsFaulted || !Enum.IsDefined(typeof(IncidentKind), kind))
            { error = "정상 운전 중이며 미해결 훈련 알람이 없어야 합니다."; return false; }
            var incident = new Incident { Number = history.Count + 1, Kind = kind, CausePresent = true, OccurredUtc = DateTime.UtcNow };
            if (kind == IncidentKind.PhotoeyeObstructed)
            {
                incident.EquipmentId = "INFEED-01"; incident.Title = "투입 광센서 오염";
                incident.Detail = "광센서가 상자 통과를 확인하지 못했습니다. 가상 이물질을 제거하고 센서 청소를 확인하세요.";
                incident.Remedy = "센서 청소 · 광경로 확보";
            }
            else if (kind == IncidentKind.OutfeedBlocked)
            {
                incident.EquipmentId = random.Next(2) == 0 ? "OUTFEED-A" : "OUTFEED-B"; incident.Title = "출구 적재구 막힘";
                incident.Detail = "수거 포트의 가상 적재 장애물이 감지됐습니다. 배출구를 비우고 이송 경로를 확인하세요.";
                incident.Remedy = "배출구 장애물 제거";
            }
            else
            {
                incident.EquipmentId = random.Next(2) == 0 ? layout.ScaraId : layout.FanucId; incident.Title = "로봇 서보 온도 점검";
                incident.Detail = "가상 서보 온도 경보입니다. 냉각 계통 점검을 확인한 뒤 인터록을 해제하세요.";
                incident.Remedy = "냉각 · 서보 점검 확인";
            }
            // Publish the cause first so Reset cannot race ahead of an unresolved interlock.
            Current = incident;
            if (!cell.TryTriggerTrainingFault(this, incident.EquipmentId, incident.Title, out error)) { Current = null; return false; }
            history.Add(incident); LastError = null; return true;
        }
        public bool TryApplyRemedy(out string error)
        {
            error = null;
            if (!Application.isPlaying || !isActiveAndEnabled || Current == null || !Current.CausePresent || !cell.IsFaulted)
            { error = "조치할 훈련 알람과 고장 상태를 확인하세요."; return false; }
            Current.CausePresent = false; LastError = null;
            // Cause clearance is not fault acknowledgement. The cell stays Faulted until explicit recovery.
            return true;
        }
        public bool TryRecoverAndResume(out string error)
        {
            error = null;
            if (!Application.isPlaying || !isActiveAndEnabled || Current == null || Current.CausePresent)
            { error = "먼저 알람에 표시된 원인 조치를 완료하세요."; return false; }
            if (cell.IsFaulted && !cell.TryExecute(CellRunCommand.Reset, out error)) { LastError = error; return false; }
            var command = cell.State == CellRunState.Paused ? CellRunCommand.Resume : CellRunCommand.Start;
            if (cell.State != CellRunState.Running && !cell.TryExecute(command, out error)) { LastError = error; return false; }
            Current.ResolvedUtc = DateTime.UtcNow; ResolvedCount++; Current = null; elapsed = 0; LastError = null;
            return true;
        }
    }
}
