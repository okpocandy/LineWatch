using UnityEngine;

namespace LineWatch
{
    public sealed partial class CellProductTracker
    {
        private string handoffBeltId;
        private Vector3 handoffExpected;
        private void RegisterHandoff(GrippableItem item) { handoffBeltId = item.ProductId; handoffExpected = item.Body.position; }
        public bool IsHandoffAtPickup => !layout.HasHandoffConveyor || HandoffProductId != null && TryGetItem(HandoffProductId,out var item) && At(item,layout.FanucPickupPoint);
        private bool CheckHandoffEvidence(ProductRecord record, GrippableItem item, out string error)
        {
            error = null;
            if (record.Location != ProductLocation.Handoff || !layout.HasHandoffConveyor) return true;
            if (record.Id != handoffBeltId || item == null || !item.IsReady || item.Owner != null ||
                Vector3.Distance(item.Body.position,handoffExpected) > RobotGripper.PositionToleranceMetres)
            { error = "인계 레일 상품 " + record.Id + "의 원래 실물·보유·실제 위치를 확인하세요."; return false; }
            return true;
        }
        private bool AdvanceHandoff(CellRunController owner, float seconds, out string error)
        {
            error = null;
            if (!layout.HasHandoffConveyor || HandoffProductId == null || !owner.AllowsHandoffTransport) return true;
            if (!TryGetItem(HandoffProductId,out var item) || !TryGet(HandoffProductId,out var record) || !CheckHandoffEvidence(record,item,out error)) return false;
            handoffExpected = Vector3.MoveTowards(item.Body.position,layout.FanucPickupPoint.position,ConveyorSpeedMetresPerSecond*seconds);
            item.Body.MovePosition(handoffExpected);
            return true;
        }
    }
}
