using System.Linq;
using UnityEngine;

namespace LineWatch
{
    // One physical entrance distributes cartons to working zones. Tracking and movement remain in each tracker.
    [DefaultExecutionOrder(550)]
    public sealed class FactorySupplyLine : MonoBehaviour
    {
        [SerializeField] private LineWatchCellLayout[] cells;
        [SerializeField] private Transform entrance;
        private int nextCell, ordinal = 2;
        private float headway;
        public int SuppliedCount => ordinal - 2;
        public Transform Entrance => entrance;
        public string LastError { get; private set; }
        internal bool Serves(LineWatchCellLayout layout) => isActiveAndEnabled && cells.Contains(layout);
        private void Update()
        {
            if (Time.timeScale <= 0) return;
            headway = Mathf.Max(0, headway - Time.deltaTime);
            if (headway > 0 || !EntranceClear()) return;
            for (int offset = 0; offset < cells.Length; offset++)
            {
                int index = (nextCell + offset) % cells.Length;
                var l = cells[index]; var cell = l.GetComponent<CellRunController>(); var tracker = l.GetComponent<CellProductTracker>();
                if (cell.State != CellRunState.Running || cell.IsFaulted || !cell.IsAutomaticContinuous ||
                    tracker.ResidentProductCount >= l.GetComponent<CellPlayDemo>().ResidentTarget) continue;
                var item = Instantiate(l.ProductPrefab,l.transform); item.name = "Incoming_" + ordinal;
                item.Body.position = entrance.position; item.Body.rotation = l.InputStop.rotation;
                if (!tracker.TryAcceptSharedSupply(this,item,"F-"+ordinal.ToString("000000"),ordinal%2==0?ProductDestination.B:ProductDestination.A,out var error))
                { Destroy(item.gameObject); LastError = error; cell.TryExecute(CellRunCommand.Stop,out _); Debug.LogError(error,this); return; }
                ordinal++; nextCell = (index+1)%cells.Length; headway = .6f; return;
            }
        }
        private bool EntranceClear()
        {
            foreach (var l in cells)
            {
                var tracker=l.GetComponent<CellProductTracker>();
                foreach (var id in tracker.WaitingSnapshot())
                    if (tracker.TryGetItem(id,out var item) && Vector3.Distance(tracker.ConveyorPosition(item),entrance.position) < CellProductTracker.ConveyorPitchMetres) return false;
            }
            return true;
        }
        internal float LimitTravel(GrippableItem moving, Vector3 from, Vector3 direction, float requested)
        {
            float pitch=CellProductTracker.ConveyorPitchMetres;
            foreach (var l in cells)
            {
                var tracker=l.GetComponent<CellProductTracker>();
                foreach (var other in tracker.TransportItems())
                {
                    if (other == moving) continue;
                    var delta=tracker.ConveyorPosition(other)-from; float ahead=Vector3.Dot(delta,direction);
                    float sideSquared=(delta-direction*ahead).sqrMagnitude;
                    if (ahead <= 0 || sideSquared >= pitch*pitch) continue;
                    requested=Mathf.Min(requested,Mathf.Max(0,ahead-Mathf.Sqrt(pitch*pitch-sideSquared)));
                }
            }
            return requested;
        }
    }
}
