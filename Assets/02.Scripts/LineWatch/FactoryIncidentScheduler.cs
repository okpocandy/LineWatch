using System.Collections.Generic;
using UnityEngine;

namespace LineWatch
{
    // One factory-wide training event per interval; each cell retains its own cause and recovery authority.
    [DefaultExecutionOrder(700)]
    public sealed class FactoryIncidentScheduler : MonoBehaviour
    {
        public const float IntervalSeconds = 120;
        private CellIncidentDirector[] directors;
        private float elapsed;
        private readonly System.Random random = new System.Random();
        private readonly List<CellIncidentDirector> available = new List<CellIncidentDirector>();
        public float SecondsToNext => Mathf.Max(0, IntervalSeconds - elapsed);
        private void Start() => directors = FindObjectsByType<CellIncidentDirector>(FindObjectsSortMode.None);
        private void Update()
        {
            RefreshAvailable();
            if (available.Count == 0 || Time.timeScale <= 0) return;
            elapsed += Time.deltaTime;
            if (elapsed >= IntervalSeconds) TryTriggerNext(out _);
        }
        private void RefreshAvailable()
        {
            available.Clear();
            foreach (var d in directors)
            {
                var cell = d.GetComponent<CellRunController>();
                if (d.isActiveAndEnabled && d.Current == null && cell.State == CellRunState.Running && !cell.IsFaulted) available.Add(d);
            }
        }
        public bool TryTriggerNext(out string error)
        {
            error = null; RefreshAvailable();
            if (!isActiveAndEnabled || available.Count == 0) { error = "훈련 장애를 받을 정상 운전 구역이 없습니다."; return false; }
            if (!available[random.Next(available.Count)].TryTriggerIncident((CellIncidentDirector.IncidentKind)random.Next(3),out error)) return false;
            elapsed = 0; return true;
        }
    }
}
