using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace LineWatch
{
    public sealed partial class CellProductTracker
    {
        private sealed class MaterialRun
        {
            public bool Inbound;
            public ProductDestination Destination;
            public string[] Ids;
            public Vector3[] Starts,Targets;
            public float Progress,Length;
            public GameObject Cart;
            public bool Returning;
            public Transform ReceivingStation;
            public Transform[] ReceivingStations;
            public Vector3 AnchorTarget;
            public Quaternion StartRotation,TargetRotation;
            public string Reason;
        }
        public sealed class MaterialReceipt
        {
            public string Id {get;}
            public string Operation {get;}
            public string Endpoint {get;}
            public string ReleasedSlot {get;}
            public float PositionErrorMetres {get;}
            public DateTime ObservedUtc {get;}
            public string Reason {get;}
            public ProductLocation? Source {get;}
            internal MaterialReceipt(string id,string operation,string endpoint,string slot,float error,string reason=null,ProductLocation? source=null)
            {Id=id;Operation=operation;Endpoint=endpoint;ReleasedSlot=slot;PositionErrorMetres=error;Reason=reason;Source=source;ObservedUtc=DateTime.UtcNow;}
        }
        private MaterialRun materialRun;
        private readonly Queue<MaterialRun> recoveryReturns=new Queue<MaterialRun>();
        private readonly List<MaterialReceipt> materialReceipts=new List<MaterialReceipt>();
        public IReadOnlyList<MaterialReceipt> FactoryMaterialReceipts=>materialReceipts.AsReadOnly();
        public bool FactoryMaterialActive=>materialRun!=null;
        internal bool FactoryMaterialRecoveryReturn=>materialRun!=null && materialRun.Returning;
        internal string FactoryMaterialEquipmentFor(string id)=>materialRun!=null && materialRun.Ids.Contains(id)?
            materialRun.Inbound?"RECEIVING":"SHIPPING-"+materialRun.Destination:null;
        public int FactoryShippedCount=>Snapshot().Count(r=>ProductRegistry.IsOutput(r.Location) && factoryRuns[r.Id].Shipped && !factoryUncertain.Contains(r.Id));
        public int FactoryCompletedLostCount=>Snapshot().Count(r=>ProductRegistry.IsOutput(r.Location) && factoryRuns[r.Id].CompletedLost && !factoryUncertain.Contains(r.Id));
        public int FactoryOnsiteCompletedCount=>FactoryCompletedCount-FactoryShippedCount-FactoryCompletedLostCount;
        public int FactoryReceivingCount=>Snapshot().Count(r=>r.Location==ProductLocation.Receiving);
        public string FactoryMaterialStatus=>materialRun==null?null:materialRun.Returning?"보유 불일치 원본 → 매거진 재입고 중":materialRun.Inbound?"외곽 입고구 → 매거진 보충 중":materialRun.Destination+" 완료품 "+materialRun.Ids.Length+"개 출하 지점으로 이동 중";

        internal bool CanRefillFactory(FactoryProductKind kind,out string error)
        {
            error=null;
            if(!Enum.IsDefined(typeof(FactoryProductKind),kind) || processLayout.ReceivingGate==null || processLayout.SupplySlots==null || processLayout.SupplySlots.Count==0)
            {error="연결된 품목과 입고구/매거진 슬롯을 확인하세요.";return false;}
            if(materialRun!=null || FactoryRawStockCount!=0){error="진행 중인 물류 작업과 남은 입고 재고를 먼저 처리하세요.";return false;}
            var destination=FactoryProduct.DestinationFor(kind);var branch=FactoryBranch(destination);
            if(!branch.StorageSlots.Any(slot=>!factoryRuns.Values.Any(run=>run.StorageSlot==slot)))
            {error="목적지 적재 공간이 가득 찼습니다. 먼저 완료품을 반출하세요.";return false;}
            var physical=processLayout.InitialStock.Where(p=>p!=null).Select(p=>p.Item).Concat(products.Keys.Select(id=>products[id].Item));
            if(physical.Any(item=>item!=null && item.gameObject.activeInHierarchy && Vector3.Distance(item.transform.position,processLayout.SupplySlots[0].position)<.12f))
            {error="이번 보충에 사용하는 매거진 첫 슬롯이 비어 있지 않습니다.";return false;}
            return true;
        }
        internal bool TryBeginFactoryRefill(FactoryProcessController owner,FactoryProductKind kind,out string error)
        {
            if(!FactoryAuthority(owner,out error) || !owner.IsStartingMaterialOperation || !CanRefillFactory(kind,out error))return false;
            var prefab=processLayout.ProductPrefabs.First(p=>p.Kind==kind);
            var product=Instantiate(prefab,processLayout.transform);var item=product.Item;
            item.Body.position=processLayout.ReceivingGate.position;item.Body.rotation=processLayout.SupplySlots[0].rotation;
            if(!item.IsReady || item.Owner!=null || item.IsTracked){Destroy(product.gameObject);error="보충 프리팹의 물리/그립 준비가 필요합니다.";return false;}
            string id=product.Destination+"-"+(flow.Count+1).ToString("000000");
            if(!flow.TryEnqueue(id,product.Destination,out _,out error)){Destroy(product.gameObject);return false;}
            products.Add(id,new ProductBinding(item));item.BindProduct(this,id);product.name="Incoming_"+id;
            factoryRuns.Add(id,new FactoryRun{Expected=new Pose(item.Body.position,item.Body.rotation)});
            if(!flow.TryBeginReceiving(id,out error))return false;
            Receipt(id,ProductLocation.Receiving,null);
            var start=item.Body.position;var target=processLayout.SupplySlots[0].position;
            materialRun=new MaterialRun{Inbound=true,Destination=product.Destination,Ids=new[]{id},Starts=new[]{start},Targets=new[]{target},Length=Vector3.Distance(start,target),ReceivingStation=processLayout.SupplySlots[0],AnchorTarget=target};
            materialRun.Cart=CreateFactoryCarrier(start);return true;
        }
        internal bool CanShipFactory(ProductDestination destination,out string error)
        {
            error=null;
            if(!Enum.IsDefined(typeof(ProductDestination),destination) || FactoryBranch(destination).ShippingExit==null)
            {error="연결된 목적지와 출하 지점을 확인하세요.";return false;}
            if(materialRun!=null){error="현재 물류 작업이 진행 중입니다.";return false;}
            if(!Snapshot().Any(r=>r.Destination==destination && ProductRegistry.IsOutput(r.Location) && !factoryRuns[r.Id].Shipped && !factoryRuns[r.Id].CompletedLost))
            {error="반출할 실제 완료품이 없습니다.";return false;}
            return true;
        }
        internal bool TryBeginFactoryShipment(FactoryProcessController owner,ProductDestination destination,out string error)
        {
            if(!FactoryAuthority(owner,out error) || !owner.IsStartingMaterialOperation || !CanShipFactory(destination,out error))return false;
            var cargo=Snapshot().Where(r=>r.Destination==destination && ProductRegistry.IsOutput(r.Location) && !factoryRuns[r.Id].Shipped && !factoryRuns[r.Id].CompletedLost).ToArray();
            var starts=new List<Vector3>();
            foreach(var r in cargo)
            {
                if(!TryGetItem(r.Id,out var item) || item.Owner!=null || !item.IsReady || !AtFactory(item,factoryRuns[r.Id].Expected))
                {error="원래 완료품의 실물·보유·적재 위치를 확인하세요.";return false;}
                starts.Add(item.Body.position);
            }
            var center=starts.Aggregate(Vector3.zero,(sum,p)=>sum+p)/starts.Count;
            var delta=FactoryBranch(destination).ShippingExit.position-center;
            materialRun=new MaterialRun{Destination=destination,Ids=cargo.Select(r=>r.Id).ToArray(),Starts=starts.ToArray(),Targets=starts.Select(p=>p+delta).ToArray(),Length=delta.magnitude,AnchorTarget=FactoryBranch(destination).ShippingExit.position};
            materialRun.Cart=CreateFactoryCarrier(center);return true;
        }
        internal bool TryAdvanceFactoryMaterial(FactoryProcessController owner,float seconds,out string error)
        {
            error=null;if(materialRun==null)return true;
            if(!FactoryAuthority(owner,out error))return false;
            var job=materialRun;bool arrived=true;
            for(int i=0;i<job.Ids.Length;i++)
            {
                string id=job.Ids[i];
                if(!TryGetItem(id,out var item) || !item.IsReady || item.Owner!=null || !AtFactory(item,factoryRuns[id].Expected))
                {error="물류 상품 "+id+"의 원래 실물·현재 위치가 확인되지 않습니다.";return false;}
                if(Vector3.Distance(item.Body.position,job.Targets[i])>.00001f)arrived=false;
                if(job.Returning && RobotGripper.RotationError(item.Body.rotation,job.TargetRotation)>RobotGripper.RotationToleranceDegrees)arrived=false;
            }
            if(arrived)
            {
                for(int i=0;i<job.Ids.Length;i++)
                {
                    string id=job.Ids[i];TryGetItem(id,out var item);var run=factoryRuns[id];float distance=Vector3.Distance(item.Body.position,job.Targets[i]);
                    if(job.Inbound)
                    {
                        if(!flow.TryAdmitReceived(id,out error))return false;
                        Receipt(id,ProductLocation.Waiting,null);
                        materialReceipts.Add(new MaterialReceipt(id,job.Returning?"Returned":"Received",(job.ReceivingStations!=null?job.ReceivingStations[i]:job.ReceivingStation).name,null,distance,job.Reason));
                    }
                    else
                    {
                        materialReceipts.Add(new MaterialReceipt(id,"Shipped",FactoryBranch(job.Destination).ShippingExit.name,run.StorageSlot.name,distance));
                        run.Shipped=true;run.StorageSlot=null;Destroy(item.gameObject);
                    }
                }
                Destroy(job.Cart);materialRun=recoveryReturns.Count>0?recoveryReturns.Dequeue():null;return true;
            }
            job.Progress=Mathf.Min(job.Length,job.Progress+ConveyorSpeedMetresPerSecond*seconds);
            float fraction=job.Length>.000001f?job.Progress/job.Length:1;Vector3 centerNow=Vector3.zero;
            for(int i=0;i<job.Ids.Length;i++)
            {
                string id=job.Ids[i];TryGetItem(id,out var item);var run=factoryRuns[id];
                run.Expected.position=Vector3.Lerp(job.Starts[i],job.Targets[i],fraction);item.Body.MovePosition(run.Expected.position);centerNow+=run.Expected.position;
                if(job.Returning){run.Expected.rotation=Quaternion.Slerp(job.StartRotation,job.TargetRotation,fraction);item.Body.MoveRotation(run.Expected.rotation);}
            }
            if(job.Cart!=null)job.Cart.transform.position=centerNow/job.Ids.Length+Vector3.down*.09f;
            return true;
        }
        private GameObject CreateFactoryCarrier(Vector3 center)
        {
            var root=new GameObject("Material_Carrier_ModelOnly");root.transform.SetParent(processLayout.transform,false);root.transform.position=center+Vector3.down*.09f;
            CarrierPart(root.transform,PrimitiveType.Cube,Vector3.zero,new Vector3(.48f,.02f,.48f),Quaternion.identity);
            foreach(float x in new[]{-.18f,.18f})foreach(float z in new[]{-.18f,.18f})
                CarrierPart(root.transform,PrimitiveType.Cylinder,new Vector3(x,-.045f,z),new Vector3(.07f,.015f,.07f),Quaternion.Euler(90,0,0));
            return root;
        }
        private void CarrierPart(Transform parent,PrimitiveType type,Vector3 position,Vector3 scale,Quaternion rotation)
        {
            var g=GameObject.CreatePrimitive(type);g.transform.SetParent(parent,false);g.transform.localPosition=position;g.transform.localScale=scale;g.transform.localRotation=rotation;
            var collider=g.GetComponent<Collider>();collider.enabled=false;Destroy(collider);g.GetComponent<MeshRenderer>().sharedMaterial=processLayout.CarrierMaterial;
        }
    }
}
