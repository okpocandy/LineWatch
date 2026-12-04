using System.Linq;

namespace LineWatch
{
    public sealed partial class FactoryProcessController
    {
        public bool TryRequestBatchRefill(out string error)
        {
            if(!MaterialReady(true,out error) || !tracker.CanRefillFactoryBatch(out error))return false;
            for(int i=0;i<layout.SupplySlots.Count;i++)
            {
                var kind=(FactoryProductKind)(i%3);var prefab=layout.ProductPrefabs.First(p=>p.Kind==kind);
                if(!Preview(layout.SupplyRobot.GetComponent<RobotGripper>(),prefab.Item,new[]{PoseOf(layout.SupplySlots[i]),PoseOf(layout.MainEntry)},out error))return false;
                var branch=layout.GetBranch(kind);
                if(!Preview(branch.Robot.GetComponent<RobotGripper>(),prefab.Item,new[]{PoseOf(branch.StorageSlots[i/3])},out error))return false;
            }
            bool wasCompleted=completed;completed=false;State=CellRunState.Running;startingMaterial=true;
            try
            {
                if(!tracker.TryBeginFactoryBatchRefill(this,out error)){State=CellRunState.Stopped;completed=wasCompleted;return false;}
                plannedCount=tracker.Count;RecordFactoryEvent("묶음 입고",layout.SupplySlots.Count+"개");NotifyOperatorCommand();return true;
            }
            finally{startingMaterial=false;}
        }
    }
}
