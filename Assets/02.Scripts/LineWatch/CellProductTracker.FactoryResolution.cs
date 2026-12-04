using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace LineWatch
{
    public sealed partial class CellProductTracker
    {
        private IEnumerable<FactoryTransferReceipt> FactoryAttemptTransfers(string id)=>factoryTransfers.Skip(factoryRuns[id].ReceiptStart).Where(r=>r.Id==id);
        private IEnumerable<MaterialRun> FactoryReturnJobs()=>new[]{materialRun}.Concat(recoveryReturns).Where(j=>j!=null && j.Returning);
        private bool FactoryCargoContains(string id)=>new[]{materialRun}.Concat(recoveryReturns).Any(j=>j!=null && j.Ids.Contains(id));
        private static void RemoveFactoryQueuedId(Queue<string> queue,string id)
        {int count=queue.Count;for(int i=0;i<count;i++){var queued=queue.Dequeue();if(queued!=id)queue.Enqueue(queued);}}

        private void RemoveFactoryCargo(string id,string reason,ProductLocation source)
        {
            var job=new[]{materialRun}.Concat(recoveryReturns).FirstOrDefault(j=>j!=null && j.Ids.Contains(id));if(job==null)return;
            int index=Array.IndexOf(job.Ids,id);
            string endpoint=job.Inbound?(job.ReceivingStations!=null?job.ReceivingStations[index]:job.ReceivingStation).name:FactoryBranch(job.Destination).ShippingExit.name;
            job.Ids=job.Ids.Where((_,i)=>i!=index).ToArray();job.Starts=job.Starts.Where((_,i)=>i!=index).ToArray();job.Targets=job.Targets.Where((_,i)=>i!=index).ToArray();
            if(job.ReceivingStations!=null)job.ReceivingStations=job.ReceivingStations.Where((_,i)=>i!=index).ToArray();
            materialReceipts.Add(new MaterialReceipt(id,"CargoLost",endpoint,null,0,reason,source));
            // Remaining absolute targets, progress and expected poses stay unchanged.
            if(job.Ids.Length!=0)return;
            Destroy(job.Cart);
            if(ReferenceEquals(job,materialRun))materialRun=recoveryReturns.Count>0?recoveryReturns.Dequeue():null;
            else {var retained=recoveryReturns.Where(j=>!ReferenceEquals(j,job)).ToArray();recoveryReturns.Clear();foreach(var pending in retained)recoveryReturns.Enqueue(pending);}
        }
        private bool CanConfirmFactoryCompletedLoss(string id,ProductRecord record,out string error)
        {
            error=null;var run=factoryRuns[id];var branch=FactoryBranch(record.Destination);
            if(run.Shipped || run.CompletedLost || run.StorageSlot==null || !branch.StorageSlots.Contains(run.StorageSlot) ||
                factoryRuns.Values.Count(r=>r.StorageSlot==run.StorageSlot)!=1 || FactoryAttemptTransfers(id).Count(r=>r.Location==record.Location)!=1)
            {error="원래 완료 기록1회·미반출·고유한 현장 예약이 필요합니다.";return false;}
            return true;
        }
        private bool ConfirmFactoryCompletedLoss(string id,ProductRecord record,string reason,out string error)
        {
            error=null;var run=factoryRuns[id];string slot=run.StorageSlot.name;
            RemoveFactoryCargo(id,reason,record.Location);
            run.CompletedLost=true;run.StorageSlot=null;factoryUncertain.Remove(id);
            materialReceipts.Add(new MaterialReceipt(id,"CompletedLost",slot,slot,0,reason.Trim(),record.Location));
            processController.CommitFactoryDestroyedLoss(products[id].Item,record,reason.Trim());
            // Output record and original completion receipts remain intact; this is an inventory loss.
            return true;
        }

        private bool CanReturnFactoryToQueue(ProductRecord expected,string reason,out Transform station,out string error)
        {
            station=null;error=null;
            if(!Application.isPlaying || !isActiveAndEnabled || !IsFaulted || string.IsNullOrWhiteSpace(reason))
            {error="고장 상태와 재입고 조치 사유가 필요합니다.";return false;}
            if(expected==null || !flow.TryGet(expected.Id,out var record) || !ReferenceEquals(expected,record) ||
                record.Location!=ProductLocation.Scara && record.Location!=ProductLocation.Fanuc && !ProductRegistry.IsPacking(record.Location))
            {error="현재 보유 불일치 기록을 다시 선택하세요.";return false;}
            if(materialRun!=null && !materialRun.Returning){error="현재 입고/출하 이송부터 복구하세요.";return false;}
            var binding=products[record.Id];var item=binding.Item;
            if(item==null || !item.IsReady || binding.OriginalObject==null || item.gameObject!=binding.OriginalObject || item.Owner!=null ||
                item.ProductTracker!=this || item.ProductId!=record.Id || !factoryUncertain.Contains(record.Id))
            {error="원래 실물·ID·준비 상태와 실제 미보유를 확인하세요. 강제 보유 해제/대체품은 허용하지 않습니다.";return false;}
            if(!processController.CanConfirmFactoryProductLoss(this,item,record,out error))return false;
            var run=factoryRuns[record.Id];
            if(run.Shipped || run.CompletedLost){error="완료/반출 이력은 재입고 복구하지 않습니다.";return false;}
            if(run.StorageSlot!=null && (!FactoryBranch(record.Destination).StorageSlots.Contains(run.StorageSlot) || factoryRuns.Values.Count(r=>r.StorageSlot==run.StorageSlot)!=1))
            {error="원래 고유 예약 연결을 확인하세요.";return false;}
            var physical=processLayout.GetComponentsInChildren<GrippableItem>(true);
            station=processLayout.SupplySlots.FirstOrDefault(s=>s!=null && !FactoryReturnJobs().Any(j=>j.ReceivingStation==s) &&
                !physical.Any(p=>p!=item && p!=null && p.IsReady && Vector3.Distance(p.Body.position,s.position)<.12f));
            if(station==null){error="재입고할 빈 매거진 슬롯이 필요합니다.";return false;}
            return FactoryProcessController.Preview(processLayout.SupplyRobot.GetComponent<RobotGripper>(),item,new[]{new Pose(station.position,station.rotation),PoseOf(processLayout.MainEntry)},out error);
        }
        private bool TryReturnFactoryToQueue(ProductRecord expected,string reason,out string error)
        {
            if(!CanReturnFactoryToQueue(expected,reason,out var station,out error))return false;
            string id=expected.Id;var item=products[id].Item;var run=factoryRuns[id];string released=run.StorageSlot!=null?run.StorageSlot.name:null;
            if(!flow.TryBeginRecoveryReceiving(id,expected.Location,out var receiving,out error))return false;
            RemoveFactoryQueuedId(factoryMain,id);foreach(var queue in factoryBranches.Values)RemoveFactoryQueuedId(queue,id);
            run.StorageSlot=null;run.Released=false;run.Path=null;run.Distance=0;run.Length=0;run.Expected=new Pose(item.Body.position,item.Body.rotation);
            run.ReceiptStart=factoryTransfers.Count;Receipt(id,ProductLocation.Receiving,null);factoryUncertain.Remove(id);
            var start=item.Body.position;var target=station.position;
            var job=new MaterialRun{Inbound=true,Returning=true,Destination=expected.Destination,Ids=new[]{id},Starts=new[]{start},Targets=new[]{target},
                Length=Mathf.Max(.1f,Vector3.Distance(start,target)),ReceivingStation=station,AnchorTarget=target,
                StartRotation=item.Body.rotation,TargetRotation=station.rotation,Reason=reason.Trim()};
            job.Cart=CreateFactoryCarrier(start);
            if(materialRun==null)materialRun=job;else recoveryReturns.Enqueue(job);
            queueRecoveries.Add(new QueueRecovery(expected,receiving,reason.Trim()));
            materialReceipts.Add(new MaterialReceipt(id,"ReturnRequested",station.name,released,0,reason.Trim(),expected.Location));
            processController.CommitFactoryDestroyedLoss(item,receiving,reason.Trim(),"ReturnToQueue");
            return true;
        }
    }
}
