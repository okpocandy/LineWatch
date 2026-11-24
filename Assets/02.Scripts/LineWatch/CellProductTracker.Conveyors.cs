using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace LineWatch
{
    public sealed partial class CellProductTracker
    {
        public const float ConveyorPitchMetres = .14f;
        public const float ConveyorSpeedMetresPerSecond = .35f;
        private sealed class OutfeedRun
        {
            public string Id;
            public ProductDestination Destination;
            public Vector3 Start, Exit, Expected;
            public bool ReleasedForTravel, Dispatched;
            public DateTime? DispatchedUtc;
            public float ExitError;
        }
        private readonly Dictionary<string, OutfeedRun> outfeeds = new Dictionary<string, OutfeedRun>();
        public bool HasPendingOutfeed => outfeeds.Values.Any(r => IsOutfeedRecord(r.Id));
        public bool WasDispatched(string id) => outfeeds.TryGetValue(id, out var r) && r.Dispatched;
        public sealed class OutfeedReceipt
        {
            public string Id; public ProductDestination Destination; public bool Dispatched;
            public DateTime? DispatchedUtc; public float ExitErrorMetres;
        }
        public OutfeedReceipt[] OutfeedSnapshot() => outfeeds.Values.Select(r => new OutfeedReceipt {
            Id = r.Id, Destination = r.Destination, Dispatched = r.Dispatched, DispatchedUtc = r.DispatchedUtc, ExitErrorMetres = r.ExitError }).ToArray();
        private bool IsOutfeedRecord(string id) => flow.TryGet(id, out var r) && (r.Location == ProductLocation.OutfeedA || r.Location == ProductLocation.OutfeedB);
        internal ProductLocation FanucDropLocation(ProductDestination destination) => layout.HasConveyors
            ? destination == ProductDestination.A ? ProductLocation.OutfeedA : ProductLocation.OutfeedB
            : destination == ProductDestination.A ? ProductLocation.OutputA : ProductLocation.OutputB;

        internal bool CanAcceptOutfeed(ProductDestination destination, out string error)
        {
            error = null;
            if (!layout.HasConveyors) return true;
            if (layout.OutputAExit == null || layout.OutputBExit == null) { error = "두 출구 레일 끝점을 연결하세요."; return false; }
            foreach (var r in outfeeds.Values.Where(r => r.Destination == destination && IsOutfeedRecord(r.Id)))
                if (Vector3.Distance(r.Expected, r.Start) < ConveyorPitchMetres)
                { error = "출구 투입부가 비워질 때까지 기다립니다."; return false; }
            return true;
        }
        private void RegisterOutfeed(GrippableItem item, ProductDestination destination)
        {
            outfeeds.Add(item.ProductId, new OutfeedRun { Id = item.ProductId, Destination = destination,
                Start = item.Body.position, Expected = item.Body.position,
                Exit = (destination == ProductDestination.A ? layout.OutputAExit : layout.OutputBExit).position });
        }
        private bool CheckOutfeedEvidence(ProductRecord record, GrippableItem item, out string error)
        {
            error = null;
            if (record.Location != ProductLocation.OutfeedA && record.Location != ProductLocation.OutfeedB) return true;
            if (!outfeeds.TryGetValue(record.Id, out var run) || item == null || !item.IsReady || item.Owner != null ||
                item.ProductTracker != this || item.ProductId != record.Id || Vector3.Distance(item.Body.position, run.Expected) > RobotGripper.PositionToleranceMetres)
            { error = "출구 이송 상품 " + record.Id + "의 원래 실물/보유/실제 위치가 확인되지 않습니다."; return false; }
            return true;
        }
        internal bool TryReleaseOutfeedFromCell(CellRunController owner, string id, out string error)
        {
            error = null;
            if (!layout.HasConveyors || WasDispatched(id)) return true;
            if (!cellGate.IsManagedBy(owner) || !owner.IsFinishingFanuc(id) || !Ready(out error))
            { error = error ?? "FANUC 놓기·퇴피 완료 후 출구 이송을 허가합니다."; return false; }
            if (!outfeeds.TryGetValue(id, out var run) || !TryGetItem(id, out var item) || item.Owner != null)
            { error = "출구 상품의 실물과 인계 기록을 확인하세요."; return false; }
            run.ReleasedForTravel = true; return true;
        }
        internal bool TryAdvanceConveyorsFromCell(CellRunController owner, float seconds, out string error)
        {
            error = null;
            if (!cellGate.IsManagedBy(owner) || !owner.AllowsConveyorTransport || !Ready(out error))
            { error = error ?? "정상 Running 셀만 벨트를 운전합니다."; return false; }
            if (layout.OutputAExit == null || layout.OutputBExit == null) { error = "출구 끝점 연결이 필요합니다."; return false; }
            foreach (var run in outfeeds.Values)
            {
                if (!IsOutfeedRecord(run.Id) || !run.ReleasedForTravel) continue;
                if (!TryGetItem(run.Id, out var item) || !flow.TryGet(run.Id, out var record) || !CheckOutfeedEvidence(record, item, out error))
                { error = error ?? "출구 상품이 사라졌습니다."; return false; }
                if (Vector3.Distance(item.Body.position, run.Exit) <= RobotGripper.PositionToleranceMetres)
                {
                    var output = run.Destination == ProductDestination.A ? ProductLocation.OutputA : ProductLocation.OutputB;
                    if (!flow.TryTransfer(run.Id, record.Location, output, out _, out error)) return false;
                    run.ExitError = Vector3.Distance(item.Body.position, run.Exit);
                    run.Dispatched = true; run.DispatchedUtc = DateTime.UtcNow;
                    // The physical exit was observed before retirement. Preserve ID/completion/receipt.
                    Destroy(item.gameObject);
                    continue;
                }
                float step = ConveyorSpeedMetresPerSecond * seconds;
                float progress = Vector3.Distance(run.Start, item.Body.position);
                foreach (var ahead in outfeeds.Values.Where(r => r != run && r.Destination == run.Destination && IsOutfeedRecord(r.Id)))
                {
                    float aheadProgress = Vector3.Distance(ahead.Start, ahead.Expected);
                    if (aheadProgress > progress) step = Mathf.Min(step, Mathf.Max(0, aheadProgress - progress - ConveyorPitchMetres));
                }
                run.Expected = Vector3.MoveTowards(item.Body.position, run.Exit, step);
                item.Body.MovePosition(run.Expected);
            }
            if (!owner.IsAutomaticContinuous) return true;
            var waiting = flow.WaitingSnapshot();
            bool prefeed = owner.AllowsConveyorPrefeed && flow.InputProductId == null;
            for (int i = 0; i < waiting.Count; i++)
            {
                if (!TryGetItem(waiting[i], out var item) || !item.IsReady || item.Owner != null)
                { error = "대기 벨트의 원래 상품이 유효하지 않습니다: " + waiting[i]; return false; }
                float offset = (i + (prefeed ? 0 : 1)) * ConveyorPitchMetres;
                Vector3 target = layout.InputStop.position + Vector3.right * offset;
                item.Body.MovePosition(Vector3.MoveTowards(item.Body.position, target, ConveyorSpeedMetresPerSecond * seconds));
                item.Body.MoveRotation(Quaternion.RotateTowards(item.Body.rotation, layout.InputStop.rotation, 90 * seconds));
            }
            if (prefeed && waiting.Count > 0 && IsNextWaitingAligned()) return FeedNext(out _, out error);
            return true;
        }
    }
}
