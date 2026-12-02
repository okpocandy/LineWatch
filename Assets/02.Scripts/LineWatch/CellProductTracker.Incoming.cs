using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace LineWatch
{
    public sealed partial class CellProductTracker
    {
        private sealed class IncomingRun
        {
            public Vector3[] Points;
            public int Next = 1;
            public Vector3 Expected;
            public bool TrafficBlocked;
            public FactorySupplyLine Line;
        }
        private readonly Dictionary<string, IncomingRun> incoming = new Dictionary<string, IncomingRun>();
        internal bool TryAcceptSharedSupply(FactorySupplyLine source, GrippableItem item, string id, ProductDestination destination, out string error)
        {
            error = null;
            if (source == null || !source.Serves(layout) || !layout.HasSharedSupply ||
                Vector3.Distance(item.Body.position, layout.SharedSupplyRoute[0].position) > RobotGripper.PositionToleranceMetres)
            { error = "공통 입고구와 이 셀의 공급 경로를 확인하세요."; return false; }
            if (!TryRegisterAutomaticSupply(cellController, item, id, destination, out error)) return false;
            incoming.Add(id, new IncomingRun { Points = layout.SharedSupplyRoute.Select(t => t.position).ToArray(), Expected = item.Body.position, Line = source });
            return true;
        }
        private bool CheckIncomingEvidence(ProductRecord record, GrippableItem item, out string error)
        {
            error = null;
            if (Terminal(record.Location)) return true;
            if (!incoming.TryGetValue(record.Id, out var run)) return true;
            if (record.Location != ProductLocation.Waiting || item == null || !item.IsReady || item.Owner != null ||
                Vector3.Distance(item.Body.position, run.Expected) > RobotGripper.PositionToleranceMetres)
            { error = "공통 공급 상품 " + record.Id + "의 원래 실물·경로 위치가 맞지 않습니다."; return false; }
            return true;
        }
        private bool AdvanceIncoming(GrippableItem item, float seconds, out string error)
        {
            var run = incoming[item.ProductId]; error = null;
            if (run.Line == null || !run.Line.isActiveAndEnabled) { error = "공통 입고 관리자가 비활성 상태입니다."; return false; }
            var target = run.Points[run.Next];
            var delta = target - item.Body.position; float requested = Mathf.Min(delta.magnitude, ConveyorSpeedMetresPerSecond * seconds);
            float allowed = run.Line.LimitTravel(item, item.Body.position, delta.normalized, requested);
            run.TrafficBlocked = allowed + .00001f < requested;
            run.Expected = item.Body.position + delta.normalized * allowed;
            item.Body.MovePosition(run.Expected);
            if (Vector3.Distance(run.Expected, target) < .00001f)
            {
                run.Next++;
                if (run.Next == run.Points.Length) incoming.Remove(item.ProductId);
            }
            return true;
        }
        internal Vector3 ConveyorPosition(GrippableItem item) => incoming.TryGetValue(item.ProductId, out var run) ? run.Expected :
            outfeeds.TryGetValue(item.ProductId,out var output) ? output.Expected : item.Body.position;
        internal IEnumerable<GrippableItem> TransportItems()
        {
            foreach (var record in Snapshot())
                if ((record.Location == ProductLocation.Waiting || record.Location == ProductLocation.OutfeedA || record.Location == ProductLocation.OutfeedB) && TryGetItem(record.Id,out var item)) yield return item;
        }
        internal bool IsSharedTrafficBlocked(string id) => id != null && incoming.TryGetValue(id, out var run) && run.TrafficBlocked;
        internal float SupplyDistanceRemaining(string id)
        {
            if (!TryGetItem(id, out var item)) return 0;
            if (!incoming.TryGetValue(id, out var run)) return Vector3.Distance(item.Body.position, layout.InputStop.position);
            float length = Vector3.Distance(item.Body.position, run.Points[run.Next]);
            for (int i = run.Next; i < run.Points.Length-1; i++) length += Vector3.Distance(run.Points[i],run.Points[i+1]);
            return length + Vector3.Distance(run.Points[run.Points.Length-1], layout.InputStop.position);
        }
    }
}
