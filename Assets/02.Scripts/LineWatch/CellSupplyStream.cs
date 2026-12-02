using UnityEngine;

namespace LineWatch
{
    // Shared bounded FIFO source for the playable factory and the separate benchmark workload.
    public sealed class CellSupplyStream
    {
        private readonly LineWatchCellLayout layout;
        private readonly CellProductTracker tracker;
        private readonly CellRunController cell;
        private readonly int target;
        private readonly string prefix;
        private readonly bool primeQueue;
        private int ordinal = 2;
        public int AddedProducts => ordinal - 2;
        // Priming is reserved for the existing finite/benchmark fixture. Play delivers at the authored entrance.
        public CellSupplyStream(LineWatchCellLayout layout, int target, string prefix, bool primeQueue = false)
        { this.layout = layout; this.target = target; this.prefix = prefix; this.primeQueue = primeQueue; tracker = layout.GetComponent<CellProductTracker>(); cell = layout.GetComponent<CellRunController>(); }
        public bool TryFill(bool automatic, out string error)
        {
            error = null;
            int resident = tracker.ResidentProductCount;
            while (resident < target)
            {
                var waiting = tracker.WaitingSnapshot();
                Vector3 direction = layout.InfeedUpstream;
                Vector3 position = layout.InputStop.position + direction * CellProductTracker.ConveyorPitchMetres;
                if (waiting.Count > 0)
                {
                    if (!tracker.TryGetItem(waiting[waiting.Count - 1], out var tail)) { error = "공급 대기열의 원래 실물이 없습니다."; return false; }
                    position = tail.Body.position + direction * CellProductTracker.ConveyorPitchMetres;
                }
                if (!primeQueue && layout.InfeedEntrance != null)
                {
                    position = layout.InfeedEntrance.position;
                    // Back pressure: never create another carton until the entrance has a full pitch free.
                    foreach (var queuedId in waiting)
                    {
                        if (!tracker.TryGetItem(queuedId, out var queued)) { error = "공급 레일의 원래 실물이 없습니다."; return false; }
                        if (Vector3.Distance(queued.Body.position, position) < CellProductTracker.ConveyorPitchMetres) return true;
                    }
                }
                else if (Vector3.Dot(position - layout.InputStop.position, direction) > 3f) return true;
                var item = Object.Instantiate(layout.ProductPrefab, layout.transform);
                item.name = prefix + "Parcel_" + ordinal;
                item.Body.position = position; item.Body.rotation = layout.InputStop.rotation;
                string id = prefix + ordinal.ToString("000000");
                var destination = ordinal % 2 == 0 ? ProductDestination.B : ProductDestination.A;
                bool accepted = automatic ? tracker.TryRegisterAutomaticSupply(cell, item, id, destination, out error)
                    : tracker.TryRegister(item, id, destination, out error);
                if (!accepted) { Object.Destroy(item.gameObject); return false; }
                ordinal++; resident++;
                if (!primeQueue && layout.InfeedEntrance != null) return true;
            }
            return true;
        }
    }
}
