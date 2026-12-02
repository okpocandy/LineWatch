using UnityEngine;

namespace LineWatch
{
    // Runs once after the tracker's initial sample registration (order 200).
    // The normal controller owns all subsequent supply, motion and command permissions.
    [DefaultExecutionOrder(500)]
    [DisallowMultipleComponent]
    public sealed class CellPlayDemo : MonoBehaviour
    {
        [SerializeField] private bool runOnPlay = true;
        [SerializeField] private bool continuous = true;
        [SerializeField, Range(2, 20)] private int residentProducts = 8;
        public bool RunOnPlay => runOnPlay;
        public bool StartAttempted { get; private set; }
        public bool Started { get; private set; }
        public string LastError { get; private set; }
        public const int ProductCount = 6;
        public bool Continuous => continuous;
        public int ResidentTarget => continuous ? residentProducts : ProductCount;
        private CellSupplyStream stream;
        private CellRunController controller;

        private void Start()
        {
            if (!runOnPlay) return;
            StartAttempted = true;
            var layout = GetComponent<LineWatchCellLayout>();
            var tracker = GetComponent<CellProductTracker>();
            var cell = GetComponent<CellRunController>();
            if (layout == null || tracker == null || cell == null || layout.ProductPrefab == null || layout.InputStop == null)
            { Fail("셀 배치·상품 프리팹·추적기·운전 관리자를 확인하세요."); return; }
            if (tracker.Count != 1 || tracker.IsFaulted || cell.IsFaulted || cell.State != CellRunState.Stopped ||
                !tracker.TryGet(tracker.InputProductId, out var initial) || initial.Location != ProductLocation.Input || initial.Destination != ProductDestination.A)
            { Fail("새 Play의 초기 A 상품 1개와 정상 정지 상태에서 시연을 시작하세요."); return; }
            if (!cell.CanPrepareContinuousTransfer(out var error)) { Fail(error); return; }

            var publisher = GetComponent<CellStatePublisher>();
            string prefix = (publisher != null ? publisher.CellId : name) + "-";
            stream = new CellSupplyStream(layout, ResidentTarget, prefix, !continuous); controller = cell;
            if (!layout.HasSharedSupply && !stream.TryFill(false, out error)) { Fail(error); return; }
            // Once registered, keep the original item/history even if preparation/start is refused.
            if (!cell.TryPrepareContinuousTransfer(initial, out error) || !cell.TryExecute(CellRunCommand.Start, out error))
            { Fail(error); return; }
            Started = true;
        }

        private void Update()
        {
            if (!Started || !continuous || controller.State != CellRunState.Running || controller.IsFaulted) return;
            if (GetComponent<LineWatchCellLayout>().HasSharedSupply) return;
            if (!stream.TryFill(true, out var error)) { controller.TryExecute(CellRunCommand.Stop, out _); Fail(error); }
        }

        private void Fail(string error)
        {
            LastError = error;
            Debug.LogWarning("LineWatch Play 시연 시작 거부: " + error, this);
        }
    }
}
