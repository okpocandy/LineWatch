using System;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;

namespace LineWatch
{
    public sealed partial class CellProductTracker
    {
        public const int FactoryMainCapacity=6, FactoryBranchCapacity=4;
        public const float FactoryPitchMetres=.14f;
        private FactoryProcessLayout processLayout;
        private FactoryProcessController processController;
        private sealed class FactoryRun
        {
            public Pose Expected;
            public Transform StorageSlot;
            public Vector3[] Path;
            public float Distance,Length;
            public bool Released;
            public bool Shipped;
            public bool CompletedLost;
            public int ReceiptStart;
        }
        private readonly Dictionary<string,FactoryRun> factoryRuns=new Dictionary<string,FactoryRun>();
        private readonly HashSet<string> factoryUncertain=new HashSet<string>();
        private readonly Queue<string> factoryMain=new Queue<string>();
        private readonly Dictionary<ProductDestination,Queue<string>> factoryBranches=new Dictionary<ProductDestination,Queue<string>>
        { {ProductDestination.A,new Queue<string>()},{ProductDestination.B,new Queue<string>()},{ProductDestination.C,new Queue<string>()} };
        public sealed class FactoryTransferReceipt
        {
            public string Id {get;}
            public ProductLocation Location {get;}
            public string RobotId {get;}
            internal FactoryTransferReceipt(string id,ProductLocation location,string robotId){Id=id;Location=location;RobotId=robotId;}
        }
        private readonly List<FactoryTransferReceipt> factoryTransfers=new List<FactoryTransferReceipt>();
        public IReadOnlyList<FactoryTransferReceipt> FactoryTransfers=>factoryTransfers.AsReadOnly();
        public int FactoryUncertainCount=>factoryUncertain.Count;
        public bool IsFactoryProductUncertain(string id)=>id!=null && factoryUncertain.Contains(id);
        public int FactoryLostCount=>Snapshot().Count(r=>r.Location==ProductLocation.Lost && !factoryUncertain.Contains(r.Id));
        public int FactoryCompletedCount=>Snapshot().Count(r=>ProductRegistry.IsOutput(r.Location) && !factoryUncertain.Contains(r.Id));
        public int FactoryResidentCount=>Snapshot().Count(r=>!Terminal(r.Location) && !factoryUncertain.Contains(r.Id));
        public int FactoryRawStockCount=>Snapshot().Count(r=>r.Location==ProductLocation.Waiting || r.Location==ProductLocation.Input);
        public int FactoryMainCount=>factoryMain.Count;
        public string[] FactoryMainSnapshot()=>factoryMain.ToArray();
        public string[] FactoryBranchSnapshot(ProductDestination d)=>factoryBranches[d].ToArray();
        internal string FactoryPackingProductId(ProductDestination d)=>flow.PackingProductId(d);
        internal string[] FactoryShippedIds()=>factoryRuns.Where(r=>r.Value.Shipped).Select(r=>r.Key).ToArray();
        internal string[] FactoryCompletedLostIds()=>factoryRuns.Where(r=>r.Value.CompletedLost).Select(r=>r.Key).ToArray();
        public Transform FactoryStorageSlot(string id)=>factoryRuns.TryGetValue(id,out var r)?r.StorageSlot:null;
        public int FactoryClaimedSlots(ProductDestination d)=>Snapshot().Count(r=>r.Destination==d && factoryRuns[r.Id].StorageSlot!=null);
        private FactoryProcessLayout.Branch FactoryBranch(ProductDestination d)=>processLayout.Branches.First(b=>FactoryProduct.DestinationFor(b.Kind)==d);
        private RobotGripper PackingGripper(ProductDestination d)=>FactoryBranch(d).Robot.GetComponent<RobotGripper>();

        internal bool TryRegisterFactoryStock(FactoryProcessController owner,IReadOnlyList<FactoryProduct> stock,out string error)
        {
            error=null;
            if(!FactoryAuthority(owner,out error) || flow.Count!=0 || stock.Count==0 || stock.Distinct().Count()!=stock.Count ||
                stock.Any(p=>p==null || !Enum.IsDefined(typeof(FactoryProductKind),p.Kind) || !processLayout.InitialStock.Contains(p) || !p.Item.IsReady || p.Item.Owner!=null || p.Item.IsTracked))
            {error=error??"원래 미등록/미보유 재고와 고유한 상품 참조가 필요합니다.";return false;}
            for(int i=0;i<stock.Count;i++)
            {
                var product=stock[i];string id=product.Destination+"-"+(i+1).ToString("000000");
                if(!flow.TryEnqueue(id,product.Destination,out _,out error))return false;
                var item=product.Item;products.Add(id,new ProductBinding(item));item.BindProduct(this,id);
                factoryRuns.Add(id,new FactoryRun{Expected=new Pose(item.Body.position,item.Body.rotation)});
            }
            return true;
        }
        private bool FactoryAuthority(FactoryProcessController owner,out string error)
        {
            error=null;
            if(processLayout==null || processController==null || owner!=processController || !isActiveAndEnabled || IsFaulted || !owner.AllowsTrackerMutation)
            {error="정상 Running 단일 공정만 상품을 변경할 수 있습니다.";return false;}
            return true;
        }
        internal bool CanAcceptFactoryMain(out string reason)
        {
            reason=null;
            if(factoryMain.Count>=FactoryMainCapacity){reason="주 레일 버퍼 가득 참";return false;}
            if(factoryMain.Count>0 && TryGetItem(factoryMain.Last(),out var tail) && Vector3.Distance(tail.Body.position,processLayout.MainEntry.position)<FactoryPitchMetres)
            {reason="주 레일 투입부 간격 대기";return false;}
            return true;
        }
        internal bool TryFeedFactoryStock(FactoryProcessController owner,out GrippableItem item,out string error)
        {
            item=null;
            if(!FactoryAuthority(owner,out error) || !CanAcceptFactoryMain(out error))return false;
            if(flow.InputProductId!=null || flow.WaitingCount==0){error="공급할 FIFO 재고를 확인하세요.";return false;}
            if(!flow.TryFeedNext(out var record,out error) || !TryGetItem(record.Id,out item))return false;
            Receipt(record.Id,ProductLocation.Input,null);return true;
        }
        internal bool TryFactoryClassifierHead(out GrippableItem item)
        {
            item=null;string id=flow.HandoffProductId;
            return id!=null && factoryMain.Count>0 && factoryMain.Peek()==id && TryGetItem(id,out item) && At(item,processLayout.ClassifierPickup);
        }
        internal bool CanReserveFactoryDestination(string id,out string reason)
        {
            reason=null;if(!flow.TryGet(id,out var record)){reason="상품 기록이 없습니다.";return false;}
            var queue=factoryBranches[record.Destination];var branch=FactoryBranch(record.Destination);
            if(queue.Count>=FactoryBranchCapacity){reason=record.Destination+" 분기 버퍼 가득 참";return false;}
            if(queue.Count>0 && TryGetItem(queue.Last(),out var tail) && Vector3.Distance(tail.Body.position,branch.SortDrop.position)<FactoryPitchMetres)
            {reason=record.Destination+" 분기 투입 간격 대기";return false;}
            if(factoryRuns[id].StorageSlot==null && !branch.StorageSlots.Any(slot=>!factoryRuns.Values.Any(run=>run.StorageSlot==slot)))
            {reason=record.Destination+" 적재 슬롯 가득 참";return false;}
            return true;
        }
        internal bool TryReserveFactoryDestination(FactoryProcessController owner,string id,out string error)
        {
            if(!FactoryAuthority(owner,out error) || !CanReserveFactoryDestination(id,out error))return false;
            if(!flow.TryGet(id,out var record) || record.Location!=ProductLocation.Handoff){error="분류 선두 상품이 아닙니다.";return false;}
            var run=factoryRuns[id];
            if(run.StorageSlot==null)run.StorageSlot=FactoryBranch(record.Destination).StorageSlots.First(slot=>!factoryRuns.Values.Any(r=>r.StorageSlot==slot));
            return true;
        }
        internal bool TryFactoryPackingHead(ProductDestination destination,out GrippableItem item,out Transform slot)
        {
            item=null;slot=null;var queue=factoryBranches[destination];if(queue.Count==0)return false;
            var id=queue.Peek();slot=factoryRuns[id].StorageSlot;
            return slot!=null && TryGetItem(id,out item) && factoryRuns[id].Released && Vector3.Distance(item.Body.position,FactoryBranch(destination).Pickup.position)<.00001f;
        }
        private bool CommitFactoryGrip(GrippableItem item,RobotGripper gripper,out string error)
        {
            if(!FactoryAuthority(processController,out error) || !processController.IsCommandActor(gripper,item) || !Bound(item,out error))
            {error=error??"이번 집기 권한이 없는 로봇/상품입니다.";return false;}
            if(!flow.TryGet(item.ProductId,out var record)){error="등록되지 않은 상품입니다.";return false;}
            ProductLocation from,to;Pose station;Queue<string> consumed=null;
            if(gripper==scaraGripper){from=ProductLocation.Input;to=ProductLocation.Scara;station=factoryRuns[item.ProductId].Expected;}
            else if(gripper==fanucGripper)
            {from=ProductLocation.Handoff;to=ProductLocation.Fanuc;station=PoseOf(processLayout.ClassifierPickup);consumed=factoryMain;}
            else if(gripper==PackingGripper(record.Destination))
            {from=ProductRegistry.OutfeedFor(record.Destination);to=ProductRegistry.PackingFor(record.Destination);station=PoseOf(FactoryBranch(record.Destination).Pickup);consumed=factoryBranches[record.Destination];}
            else {error="이번 품목의 로봇이 아닙니다.";return false;}
            if(!AtFactory(item,station) || consumed!=null && (consumed.Count==0 || consumed.Peek()!=item.ProductId))
            {error="FIFO 선두와 실제 집기점을 확인하세요.";return false;}
            if(!flow.TryTransfer(item.ProductId,from,to,out _,out error))return false;
            if(consumed!=null)consumed.Dequeue();Receipt(item.ProductId,to,gripper.name);return true;
        }
        private bool CommitFactoryRelease(GrippableItem item,RobotGripper gripper,out string error)
        {
            if(!FactoryAuthority(processController,out error) || !processController.IsCommandActor(gripper,item) || !Bound(item,out error) || item.Owner!=gripper || gripper.HeldItem!=item)
            {error=error??"실제 보유자와 이번 놓기 권한을 확인하세요.";return false;}
            if(!flow.TryGet(item.ProductId,out var record)){error="등록되지 않은 상품입니다.";return false;}
            var run=factoryRuns[item.ProductId];ProductLocation from,to;Transform target;
            if(gripper==scaraGripper)
            {if(!CanAcceptFactoryMain(out error))return false;from=ProductLocation.Scara;to=ProductLocation.MainConveyor;target=processLayout.MainEntry;}
            else if(gripper==fanucGripper)
            {if(!CanReserveFactoryDestination(item.ProductId,out error))return false;from=ProductLocation.Fanuc;to=ProductRegistry.OutfeedFor(record.Destination);target=FactoryBranch(record.Destination).SortDrop;}
            else if(gripper==PackingGripper(record.Destination))
            {from=ProductRegistry.PackingFor(record.Destination);to=ProductRegistry.OutputFor(record.Destination);target=run.StorageSlot;}
            else {error="이번 품목의 로봇이 아닙니다.";return false;}
            if(target==null || !At(item,target)){error="예약한 실제 놓기점에 정렬되지 않았습니다.";return false;}
            if(!flow.TryTransfer(item.ProductId,from,to,out _,out error))return false;
            run.Expected=new Pose(item.Body.position,item.Body.rotation);run.Released=false;
            if(to==ProductLocation.MainConveyor)
            {SetFactoryPath(run,new[]{item.Body.position,processLayout.ClassifierPickup.position});factoryMain.Enqueue(item.ProductId);}
            else if(ProductRegistry.IsOutfeed(to))
            {var points=FactoryBranch(record.Destination).ConveyorPoints.Select(t=>t.position).ToArray();points[0]=item.Body.position;SetFactoryPath(run,points);factoryBranches[record.Destination].Enqueue(item.ProductId);}
            Receipt(item.ProductId,to,gripper.name);return true;
        }
        internal bool TryReleaseFactoryTravel(FactoryProcessController owner,string id,out string error)
        {
            if(!FactoryAuthority(owner,out error) || !owner.IsRetreatedTransfer(id) || !TryGetItem(id,out var item) || item.Owner!=null)
            {error=error??"놓기/퇴피가 끝난 원래 상품만 레일을 운전합니다.";return false;}
            factoryRuns[id].Released=true;return true;
        }
        internal bool TryAdvanceFactoryBelts(FactoryProcessController owner,float seconds,out string error)
        {
            if(!FactoryAuthority(owner,out error))return false;
            float mainOffset=flow.HandoffProductId!=null || owner.MainPickupClear?0:FactoryPitchMetres;
            int index=0;
            foreach(var id in factoryMain)
            {
                var run=factoryRuns[id];flow.TryGet(id,out var record);
                if(record.Location==ProductLocation.MainConveyor && !AdvanceFactoryRun(id,Mathf.Max(0,run.Length-index*FactoryPitchMetres-mainOffset),seconds,out error))return false;
                if(index==0 && record.Location==ProductLocation.MainConveyor && owner.MainPickupClear && TryGetItem(id,out var item) && Vector3.Distance(item.Body.position,processLayout.ClassifierPickup.position)<.00001f && flow.HandoffProductId==null)
                {if(!flow.TryTransfer(id,ProductLocation.MainConveyor,ProductLocation.Handoff,out _,out error))return false;Receipt(id,ProductLocation.Handoff,null);}
                index++;
            }
            foreach(var pair in factoryBranches)
            {
                float offset=owner.BranchPickupClear(pair.Key)?0:FactoryPitchMetres;index=0;
                foreach(var id in pair.Value)
                {var run=factoryRuns[id];if(!AdvanceFactoryRun(id,Mathf.Max(0,run.Length-index*FactoryPitchMetres-offset),seconds,out error))return false;index++;}
            }
            return true;
        }
        private bool AdvanceFactoryRun(string id,float targetDistance,float seconds,out string error)
        {
            error=null;var run=factoryRuns[id];if(!run.Released)return true;
            if(!TryGetItem(id,out var item) || item.Owner!=null || !AtFactory(item,run.Expected))
            {error="상품 "+id+"의 원래 실물/이송 위치가 맞지 않습니다.";return false;}
            run.Distance+=Mathf.Min(ConveyorSpeedMetresPerSecond*seconds,Mathf.Max(0,targetDistance-run.Distance));
            run.Expected.position=PointOnFactoryPath(run.Path,run.Distance);
            item.Body.MovePosition(run.Expected.position);return true;
        }
        private bool CheckFactoryPhysicalState(out string error,out string id)
        {
            error=null;id=null;
            if(!isActiveAndEnabled || processLayout==null || processController==null){error="단일 공정 추적 연결이 없습니다.";return false;}
            foreach(var pair in products)
            {
                string reason=null;var item=pair.Value.Item;flow.TryGet(pair.Key,out var record);var run=factoryRuns[pair.Key];
                if(record.Location==ProductLocation.Lost)
                {
                    if(item!=null || pair.Value.OriginalObject!=null || run.StorageSlot!=null || flow.InputProductId==pair.Key || flow.ScaraProductId==pair.Key || flow.FanucProductId==pair.Key || flow.PackingProductId(record.Destination)==pair.Key || flow.HandoffProductId==pair.Key || flow.WaitingSnapshot().Contains(pair.Key) ||
                        factoryMain.Contains(pair.Key) || factoryBranches[record.Destination].Contains(pair.Key))
                    {id=pair.Key;error="손실 확정 ID의 원본 삭제/예약 반환/FIFO 제거 기록이 맞지 않습니다.";return false;}
                    continue;
                }
                if(run.CompletedLost)
                {
                    if(item!=null || pair.Value.OriginalObject!=null || run.StorageSlot!=null)
                    {id=pair.Key;error="완료품 손실 확정의 원본 삭제/슬롯 반환 기록이 맞지 않습니다.";return false;}
                    continue;
                }
                if(run.Shipped)
                {
                    if(item!=null && item.Owner!=null){id=pair.Key;error="반출 완료 상품이 보유되어 있습니다.";return false;}
                    continue;
                }
                if(item==null || !item.IsReady || item.ProductTracker!=this || item.ProductId!=pair.Key)reason="원래 실물·ID가 확인되지 않습니다.";
                else
                {
                    var expectedOwner=record.Location==ProductLocation.Scara?scaraGripper:record.Location==ProductLocation.Fanuc?fanucGripper:ProductRegistry.IsPacking(record.Location)?PackingGripper(record.Destination):null;
                    if(item.Owner!=expectedOwner || expectedOwner!=null && expectedOwner.HeldItem!=item)reason="기록과 실제 집게 보유가 다릅니다.";
                    else if(expectedOwner==null && !AtFactory(item,run.Expected))reason="실제 재고/레일/적재 위치가 기록과 다릅니다.";
                    else if((record.Location==ProductLocation.Fanuc || ProductRegistry.IsOutfeed(record.Location) || ProductRegistry.IsPacking(record.Location) || ProductRegistry.IsOutput(record.Location)) && run.StorageSlot==null)reason="최종 슬롯 예약이 없습니다.";
                }
                if(reason!=null && (id==null || factoryUncertain.Contains(id) && !factoryUncertain.Contains(pair.Key)))
                {id=pair.Key;error="상품 "+id+": "+reason;}
            }
            return error==null;
        }
        private void Receipt(string id,ProductLocation location,string actor)=>factoryTransfers.Add(new FactoryTransferReceipt(id,location,actor));
        private static void SetFactoryPath(FactoryRun run,Vector3[] points)
        {run.Path=points;run.Distance=0;run.Length=0;for(int i=1;i<points.Length;i++)run.Length+=Vector3.Distance(points[i-1],points[i]);}
        private static Vector3 PointOnFactoryPath(Vector3[] points,float distance)
        {
            for(int i=1;i<points.Length;i++){float length=Vector3.Distance(points[i-1],points[i]);if(distance<=length)return Vector3.Lerp(points[i-1],points[i],length>.000001f?distance/length:1);distance-=length;}
            return points[points.Length-1];
        }
        private static Pose PoseOf(Transform t)=>new Pose(t.position,t.rotation);
        private static bool AtFactory(GrippableItem item,Pose p)=>Vector3.Distance(item.Body.position,p.position)<=RobotGripper.PositionToleranceMetres && RobotGripper.RotationError(item.Body.rotation,p.rotation)<=RobotGripper.RotationToleranceDegrees;
    }
}
