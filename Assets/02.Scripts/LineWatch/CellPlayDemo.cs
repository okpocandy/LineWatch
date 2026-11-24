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
        public bool RunOnPlay => runOnPlay;
        public bool StartAttempted { get; private set; }
        public bool Started { get; private set; }
        public string LastError { get; private set; }
        public const string SecondProductId = "DEMO-B-000002";
        public const int ProductCount = 6;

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

            for (int i = 1; i < ProductCount; i++)
            {
                var item = Instantiate(layout.ProductPrefab, layout.transform);
                item.name = "Demo_Parcel_" + (i + 1);
                item.Body.position = layout.InputStop.position + Vector3.right * (CellProductTracker.ConveyorPitchMetres * i);
                item.Body.rotation = layout.InputStop.rotation;
                string id = i == 1 ? SecondProductId : "DEMO-" + (i + 1).ToString("000000");
                if (!tracker.TryRegister(item, id, i % 2 == 0 ? ProductDestination.A : ProductDestination.B, out error))
                { Destroy(item.gameObject); Fail(error); return; }
            }
            // Once registered, keep the original item/history even if preparation/start is refused.
            if (!cell.TryPrepareContinuousTransfer(initial, out error) || !cell.TryExecute(CellRunCommand.Start, out error))
            { Fail(error); return; }
            Started = true;
        }

        private void Fail(string error)
        {
            LastError = error;
            Debug.LogWarning("LineWatch Play 시연 시작 거부: " + error, this);
        }
    }
}
