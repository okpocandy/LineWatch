using System.Linq;

namespace LineWatch
{
    public sealed partial class CellProductTracker
    {
        internal bool CanResetFactoryScenario(out string error)
        {
            error=null;
            if(IsFaulted || factoryUncertain.Count!=0){error="미확정을 처리하고 고장을 별도 명시 해제하세요.";return false;}
            if(!TryCheckPhysicalState(out error))return false;
            if(CurrentScenarioSnapshot().Length==0){error="이번 시나리오는 이미 비어 있습니다.";return false;}
            if(materialRun!=null || recoveryReturns.Count!=0 || flow.WaitingCount!=0 || factoryMain.Count!=0 || factoryBranches.Values.Any(q=>q.Count!=0) ||
                flow.InputProductId!=null || flow.ScaraProductId!=null || flow.HandoffProductId!=null || flow.FanucProductId!=null ||
                factoryBranches.Keys.Any(d=>flow.PackingProductId(d)!=null))
            {error="남은 작업·이송·FIFO·논리 보유를 먼저 마치세요.";return false;}
            foreach(var record in Snapshot())
            {
                var run=factoryRuns[record.Id];var binding=products[record.Id];
                if(record.Location!=ProductLocation.Lost && (!ProductRegistry.IsOutput(record.Location) || !run.Shipped && !run.CompletedLost) ||
                    run.StorageSlot!=null || binding.Item!=null || binding.OriginalObject!=null)
                {error="모든 원본을 실제 출하 또는 명시 손실 처리하고 적재 슬롯을 반환하세요. 초기화로 실물을 제거하지 않습니다.";return false;}
            }
            return true;
        }
    }
}
