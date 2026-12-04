using System.Linq;
using UnityEngine;

namespace LineWatch
{
    public sealed partial class CellProductTracker
    {
        private bool CanConfirmFactoryDestroyedLoss(string id,ProductLocation expected,string reason,out string error)
        {
            error=null;
            if(!Application.isPlaying || !isActiveAndEnabled || !IsFaulted || processController==null)
            {error="활성 추적기가 고장을 유지하는 Play에서만 손실을 확정합니다.";return false;}
            if(string.IsNullOrWhiteSpace(reason)){error="손실 확정 사유가 필요합니다.";return false;}
            if(!flow.TryGet(id,out var record) || record.Location!=expected ||
                record.Location!=ProductLocation.Waiting && record.Location!=ProductLocation.Input && record.Location!=ProductLocation.Scara && record.Location!=ProductLocation.Fanuc && record.Location!=ProductLocation.MainConveyor && record.Location!=ProductLocation.Handoff && record.Location!=ProductLocation.Receiving && !ProductRegistry.IsOutfeed(record.Location) && !ProductRegistry.IsPacking(record.Location) && !ProductRegistry.IsOutput(record.Location))
            {error="현재 등록된 비종료 또는 현장 완료품 기록이 필요합니다.";return false;}
            if(!products.TryGetValue(id,out var binding))
            {error="등록된 원래 상품 연결이 없습니다.";return false;}
            if(!processController.CanConfirmFactoryProductLoss(this,binding.Item,record,out error))return false;
            if(binding.Item!=null || binding.OriginalObject!=null || !factoryUncertain.Contains(id))
            {error="미확정인 원래 GameObject의 실제 삭제가 필요합니다. 컴포넌트 소실·비활성·위치 불일치는 확정하지 않습니다.";return false;}
            var run=factoryRuns[id];
            if(ProductRegistry.IsOutput(record.Location))return CanConfirmFactoryCompletedLoss(id,record,out error);
            if(record.Location==ProductLocation.Receiving)
            {
                if(!FactoryCargoContains(id) || run.Shipped || run.StorageSlot!=null)
                {error="원래 입고/재입고 화물의 미완료 기록을 확인하세요.";return false;}
                return true;
            }
            if(ProductRegistry.IsPacking(record.Location))
            {
                var heldBranch=FactoryBranch(record.Destination);
                if(record.Location!=ProductRegistry.PackingFor(record.Destination) || flow.PackingProductId(record.Destination)!=id || run.Shipped ||
                    factoryMain.Contains(id) || factoryBranches.Values.Any(queue=>queue.Contains(id)) || run.StorageSlot==null ||
                    !heldBranch.StorageSlots.Contains(run.StorageSlot) || factoryRuns.Values.Count(r=>r.StorageSlot==run.StorageSlot)!=1 ||
                    FactoryAttemptTransfers(id).Count(r=>r.Location==ProductRegistry.PackingFor(record.Destination))!=1 || FactoryAttemptTransfers(id).Any(r=>r.Location==ProductRegistry.OutputFor(record.Destination)))
                {error="후단 논리 보유·집기1회/미완료·FIFO 제거·원래 예약 슬롯을 확인하세요.";return false;}
                return true;
            }
            if(record.Location==ProductLocation.Fanuc)
            {
                var heldBranch=FactoryBranch(record.Destination);
                if(flow.FanucProductId!=id || flow.HandoffProductId==id || run.Shipped || factoryMain.Contains(id) || factoryBranches.Values.Any(queue=>queue.Contains(id)) ||
                    run.StorageSlot==null || !heldBranch.StorageSlots.Contains(run.StorageSlot) || factoryRuns.Values.Count(r=>r.StorageSlot==run.StorageSlot)!=1 ||
                    FactoryAttemptTransfers(id).Count(r=>r.Location==ProductLocation.Fanuc)!=1 || FactoryAttemptTransfers(id).Any(r=>r.Location==ProductRegistry.OutfeedFor(record.Destination)))
                {error="F01 논리 보유·집기1회/미놓기·FIFO 제거·원래 예약 슬롯을 확인하세요.";return false;}
                return true;
            }
            if(record.Location==ProductLocation.Scara)
            {
                if(flow.ScaraProductId!=id || flow.InputProductId==id || run.Released || run.Shipped || run.StorageSlot!=null ||
                    flow.WaitingSnapshot().Contains(id) || factoryMain.Contains(id) || factoryBranches.Values.Any(queue=>queue.Contains(id)) ||
                    FactoryAttemptTransfers(id).Count(r=>r.Location==ProductLocation.Input)!=1 || FactoryAttemptTransfers(id).Count(r=>r.Location==ProductLocation.Scara)!=1 ||
                    FactoryAttemptTransfers(id).Any(r=>r.Location==ProductLocation.MainConveyor))
                {error="S01 논리 보유·투입/집기1회·미놓기·FIFO/미예약 기록을 확인하세요.";return false;}
                return true;
            }
            if(record.Location==ProductLocation.Input)
            {
                if(flow.InputProductId!=id || run.Released || run.Shipped || run.StorageSlot!=null || flow.WaitingSnapshot().Contains(id) || factoryMain.Contains(id) ||
                    factoryBranches.Values.Any(queue=>queue.Contains(id)) || FactoryAttemptTransfers(id).Count(r=>r.Location==ProductLocation.Input)!=1 ||
                    FactoryAttemptTransfers(id).Any(r=>r.Location==ProductLocation.Scara))
                {error="Input 점유·투입1회/미집기·FIFO 제거·미예약 기록을 확인하세요.";return false;}
                return true;
            }
            if(record.Location==ProductLocation.Waiting || record.Location==ProductLocation.MainConveyor)
            {
                bool waiting=record.Location==ProductLocation.Waiting;
                var queue=waiting?flow.WaitingSnapshot():factoryMain.ToArray();
                if(run.Shipped || run.StorageSlot!=null || !waiting && !run.Released && !processController.IsRetreatingProduct(binding.Item,record) || queue.Count(queued=>queued==id)!=1)
                {error="원래 대기/주 레일 FIFO·미예약 상태·이송 허용 기록을 확인하세요.";return false;}
                return true;
            }
            var branch=FactoryBranch(record.Destination);
            if(record.Location==ProductLocation.Handoff)
            {
                if(!run.Released || run.Shipped || flow.HandoffProductId!=id || factoryMain.Count(queued=>queued==id)!=1 || factoryMain.Peek()!=id ||
                    FactoryAttemptTransfers(id).Any(r=>r.Location==ProductLocation.Fanuc) ||
                    run.StorageSlot!=null && (!branch.StorageSlots.Contains(run.StorageSlot) || factoryRuns.Values.Count(r=>r.StorageSlot==run.StorageSlot)!=1))
                {error="Handoff 선두/점유·미집기·원래 예약 슬롯 기록을 확인하세요.";return false;}
                return true;
            }
            if(record.Location!=ProductRegistry.OutfeedFor(record.Destination) || !run.Released && !processController.IsRetreatingProduct(binding.Item,record) || run.Shipped || factoryBranches[record.Destination].Count(queued=>queued==id)!=1 ||
                FactoryAttemptTransfers(id).Any(r=>(r.Location==ProductRegistry.PackingFor(record.Destination) || r.Location==ProductRegistry.OutputFor(record.Destination))) ||
                run.StorageSlot==null || !branch.StorageSlots.Contains(run.StorageSlot) || factoryRuns.Values.Count(r=>r.StorageSlot==run.StorageSlot)!=1)
            {error="분기 이송 허용·FIFO·원래 고유 예약 슬롯을 확인하세요.";return false;}
            return true;
        }
        private bool ConfirmFactoryDestroyedLoss(string id,ProductLocation expected,string reason,out string error)
        {
            if(ProductRegistry.IsOutput(expected)){flow.TryGet(id,out var completed);return ConfirmFactoryCompletedLoss(id,completed,reason,out error);}
            if(!flow.TryConfirmLoss(id,expected,reason,out var record,out error))return false;
            // ProductFlow already removed waiting/robot occupancy. Rail FIFOs remain tracker-owned.
            if(expected!=ProductLocation.Waiting && expected!=ProductLocation.Input && expected!=ProductLocation.Scara && expected!=ProductLocation.Fanuc && expected!=ProductLocation.Receiving && !ProductRegistry.IsPacking(expected))
            {
                var queue=expected==ProductLocation.MainConveyor || expected==ProductLocation.Handoff?factoryMain:factoryBranches[record.Destination];int count=queue.Count;
                for(int i=0;i<count;i++){var queued=queue.Dequeue();if(queued!=id)queue.Enqueue(queued);}
            }
            factoryRuns[id].StorageSlot=null;factoryUncertain.Remove(id);
            RemoveFactoryCargo(id,reason.Trim(),expected);
            processController.CommitFactoryDestroyedLoss(products[id].Item,record);
            // Keep original ID, physical receipts, LostFrom/reason and latched fault. Never edit Owner/joints.
            return true;
        }
        internal bool CheckFactoryPackingRecovery(string id,int step,out string error)
        {
            error=null;
            if(!flow.TryGet(id,out var record) || !factoryRuns.TryGetValue(id,out var run))
            {error="원래 적재 상품 기록이 없습니다.";return false;}
            var branch=FactoryBranch(record.Destination);var queue=factoryBranches[record.Destination];
            if(run.StorageSlot==null || !branch.StorageSlots.Contains(run.StorageSlot) || run.Shipped ||
                factoryRuns.Values.Count(r=>r.StorageSlot==run.StorageSlot)!=1 || factoryMain.Contains(id))
            {error="원래 품목의 고유한 적재 슬롯 예약/현장 연결이 유지되지 않았습니다.";return false;}
            var packing=ProductRegistry.PackingFor(record.Destination);var output=ProductRegistry.OutputFor(record.Destination);
            int grips=FactoryAttemptTransfers(id).Count(r=>r.Location==packing),releases=FactoryAttemptTransfers(id).Count(r=>r.Location==output);
            if(step<=2)
            {
                if(record.Location!=ProductRegistry.OutfeedFor(record.Destination) || queue.Count(queued=>queued==id)!=1 || queue.Peek()!=id ||
                    !TryFactoryPackingHead(record.Destination,out var head,out var slot) || head.ProductId!=id || slot!=run.StorageSlot || grips!=0 || releases!=0)
                {error="적재 집기 전 분기 FIFO 선두/집기점/예약 기록이 다릅니다.";return false;}
            }
            else if(step<=6)
            {
                if(record.Location!=packing || queue.Contains(id) || grips!=1 || releases!=0)
                {error="후단 보유 기록과 분기 FIFO에서 제거된 상품이 일치하지 않습니다.";return false;}
            }
            else
            {
                // Final release already counted completion. Recovery only checks it; no belt handoff or slot return.
                if(record.Location!=output || queue.Contains(id) || run.Released || grips!=1 || releases!=1)
                {error="최종 놓기1회/완료 기록·적재 유지 상태가 일치하지 않습니다.";return false;}
            }
            return true;
        }
        internal bool CheckFactoryClassifierRecovery(string id,int step,out string error)
        {
            error=null;
            if(!flow.TryGet(id,out var record) || !factoryRuns.TryGetValue(id,out var run))
            {error="원래 분류 상품 기록이 없습니다.";return false;}
            var branch=FactoryBranch(record.Destination);var queue=factoryBranches[record.Destination];
            if(run.StorageSlot==null || !branch.StorageSlots.Contains(run.StorageSlot) || factoryRuns.Values.Count(r=>r.StorageSlot==run.StorageSlot)!=1)
            {error="원래 품목의 고유한 예약 슬롯 연결이 유지되지 않았습니다.";return false;}
            if(step<=2)
            {
                if(record.Location!=ProductLocation.Handoff || flow.HandoffProductId!=id || factoryMain.Count(queued=>queued==id)!=1 || factoryMain.Peek()!=id || queue.Contains(id) ||
                    processLayout.ClassifierPickup==null || !TryFactoryClassifierHead(out var head) || head.ProductId!=id)
                {error="분류 집기 전 주 레일 FIFO 선두/집기점 기록이 다릅니다.";return false;}
            }
            else if(step<=6)
            {
                if(record.Location!=ProductLocation.Fanuc || flow.FanucProductId!=id || factoryMain.Contains(id) || queue.Contains(id) ||
                    FactoryAttemptTransfers(id).Count(r=>r.Location==ProductLocation.Fanuc)!=1)
                {error="F01 보유 기록과 FIFO에서 제거된 상품이 일치하지 않습니다.";return false;}
            }
            else
            {
                if(record.Location!=ProductRegistry.OutfeedFor(record.Destination) || flow.FanucProductId!=null || factoryMain.Contains(id) || run.Released ||
                    queue.Count(queued=>queued==id)!=1 || queue.Last()!=id || FactoryAttemptTransfers(id).Count(r=>r.Location==record.Location)!=1)
                {error="분류 놓기 기록·분기 FIFO·퇴피 대기 이송 잠금이 일치하지 않습니다.";return false;}
            }
            return true;
        }
        internal bool CheckFactorySupplyRetreat(string id,out string error)
        {
            error=null;
            if(!TryGetItem(id,out var item) || !item.IsReady || item.Owner!=null || !flow.TryGet(id,out var record) || record.Location!=ProductLocation.MainConveyor ||
                !factoryRuns.TryGetValue(id,out var run) || run.Released || factoryMain.Count(queued=>queued==id)!=1 || factoryMain.Last()!=id ||
                FactoryAttemptTransfers(id).Count(r=>r.Location==ProductLocation.MainConveyor)!=1)
            {error="원래 놓기 기록·주 레일 FIFO·퇴피 대기 이송 잠금이 일치하지 않습니다.";return false;}
            return true;
        }
        internal bool CheckFactoryMaterialRecovery(out string error)
        {
            error=null;
            if(!isActiveAndEnabled || processLayout==null || materialRun==null)
            {error="보존된 물류 작업과 활성 추적기가 필요합니다.";return false;}
            if(!CheckFactoryPhysicalState(out error,out _))return false;
            foreach(var job in new[]{materialRun}.Concat(recoveryReturns))
            {
                if(job.Inbound && job.ReceivingStations!=null)
                {
                    if(job.ReceivingStations.Length!=job.Ids.Length || job.ReceivingStations.Where((station,index)=>station==null || !processLayout.SupplySlots.Contains(station) || Vector3.Distance(station.position,job.Targets[index])>.00001f).Any())
                    {error="묶음 입고의 원래 매거진 도착점 연결을 확인하세요.";return false;}
                    continue;
                }
                var station=job.Inbound?job.ReceivingStation:FactoryBranch(job.Destination).ShippingExit;
                if(station==null || Vector3.Distance(job.AnchorTarget,station.position)>.00001f || job.Inbound && !processLayout.SupplySlots.Contains(station) ||
                    job.Returning && RobotGripper.RotationError(job.TargetRotation,station.rotation)>RobotGripper.RotationToleranceDegrees)
                {error="보존된 물류 도착점과 현재 입고/출하 기준점이 다릅니다.";return false;}
            }
            return true;
        }

        internal bool TryAcknowledgeFactoryFault(FactoryProcessController requester,out string error)
        {
            error=null;
            if(requester==null || requester!=processController || !requester.IsAcknowledgingFactoryFault || !requester.CanAcknowledgeFault(out error))
            {error=error??"같은 공장 관리자의 명시 복구 경로만 허용합니다.";return false;}
            if(IsFaulted)
            {
                LastAcknowledgedFaultReason=FaultReason;LastAcknowledgedFaultProductId=FaultProductId;
                FaultReason=null;FaultProductId=null;IsFaulted=false;
            }
            // Every original body/ID/expected pose was checked again above. No flow/slot/FIFO edits.
            factoryUncertain.Clear();return true;
        }
    }
}
