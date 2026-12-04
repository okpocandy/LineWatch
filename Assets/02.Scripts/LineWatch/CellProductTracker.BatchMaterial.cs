using System.Linq;
using UnityEngine;

namespace LineWatch
{
    public sealed partial class CellProductTracker
    {
        internal bool CanRefillFactoryBatch(out string error)
        {
            error=null;int count=processLayout.SupplySlots.Count;
            if(count==0 || count%3!=0 || materialRun!=null || FactoryRawStockCount!=0 || processLayout.ReceivingGate==null)
            {error="빈 매거진과 물류 종료 상태를 확인하세요.";return false;}
            foreach(var kind in new[]{FactoryProductKind.Carton,FactoryProductKind.PlasticBox,FactoryProductKind.Can})
            {
                if(!CanRefillFactory(kind,out error))return false;
                if(FactoryBranch(FactoryProduct.DestinationFor(kind)).StorageSlots.Count(s=>!factoryRuns.Values.Any(r=>r.StorageSlot==s))<count/3)
                {error="완료품을 출하해 품목별 적재 슬롯을 확보하세요.";return false;}
            }
            var bodies=processLayout.GetComponentsInChildren<GrippableItem>(true);
            if(processLayout.SupplySlots.Any(s=>s==null || bodies.Any(p=>p!=null && p.IsReady && Vector3.Distance(p.Body.position,s.position)<.065f)))
            {error="묶음 입고할 매거진 슬롯에 실물이 남아 있습니다.";return false;}
            return true;
        }
        internal bool TryBeginFactoryBatchRefill(FactoryProcessController owner,out string error)
        {
            if(!FactoryAuthority(owner,out error) || !owner.IsStartingMaterialOperation || !CanRefillFactoryBatch(out error))return false;
            int count=processLayout.SupplySlots.Count;var stations=processLayout.SupplySlots.ToArray();var targets=stations.Select(s=>s.position).ToArray();
            var center=targets.Aggregate(Vector3.zero,(sum,p)=>sum+p)/count;var delta=processLayout.ReceivingGate.position-center;
            var starts=targets.Select(p=>p+delta).ToArray();var ids=new string[count];
            for(int i=0;i<count;i++)
            {
                var kind=(FactoryProductKind)(i%3);var product=Instantiate(processLayout.ProductPrefabs.First(p=>p.Kind==kind),processLayout.transform);var item=product.Item;
                item.Body.position=starts[i];item.Body.rotation=stations[i].rotation;string id=product.Destination+"-"+(flow.Count+1).ToString("000000");
                if(!flow.TryEnqueue(id,product.Destination,out _,out error))return false;
                products.Add(id,new ProductBinding(item));item.BindProduct(this,id);product.name="Incoming_"+id;factoryRuns.Add(id,new FactoryRun{Expected=new Pose(item.Body.position,item.Body.rotation)});
                if(!flow.TryBeginReceiving(id,out error))return false;Receipt(id,ProductLocation.Receiving,null);ids[i]=id;
            }
            materialRun=new MaterialRun{Inbound=true,Ids=ids,Starts=starts,Targets=targets,Length=delta.magnitude,ReceivingStation=stations[0],ReceivingStations=stations,AnchorTarget=targets[0]};
            materialRun.Cart=CreateFactoryCarrier(processLayout.ReceivingGate.position);return true;
        }
    }
}
