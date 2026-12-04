using System;
using System.Linq;
using UnityEngine;

namespace LineWatch
{
    public sealed partial class FactoryProcessController
    {
        private bool startingMaterial;
        internal bool IsStartingMaterialOperation=>startingMaterial;
        public bool CanRequestShipment(ProductDestination destination,out string error)
            =>MaterialReady(false,out error,false) && tracker.CanShipFactory(destination,out error);
        public bool CanRequestRefill(FactoryProductKind kind,out string error)
            =>MaterialReady(true,out error,false) && tracker.CanRefillFactory(kind,out error);
        public bool TryRequestShipment(ProductDestination destination,out string error)
        {
            if(!MaterialReady(false,out error) || !tracker.CanShipFactory(destination,out error))return false;
            bool wasCompleted=completed;completed=false;State=CellRunState.Running;startingMaterial=true;
            try
            {
                if(tracker.TryBeginFactoryShipment(this,destination,out error)){LastError=null;RecordFactoryEvent("출하 요청",destination.ToString());NotifyOperatorCommand();return true;}
                State=CellRunState.Stopped;completed=wasCompleted;return false;
            }
            finally{startingMaterial=false;}
        }
        public bool TryRequestRefill(FactoryProductKind kind,out string error)
        {
            if(!MaterialReady(true,out error) || !tracker.CanRefillFactory(kind,out error))return false;
            var prefab=layout.ProductPrefabs.First(p=>p.Kind==kind);var branch=layout.GetBranch(kind);
            if(!Preview(layout.SupplyRobot.GetComponent<RobotGripper>(),prefab.Item,new[]{PoseOf(layout.SupplySlots[0]),PoseOf(layout.MainEntry)},out error) ||
                !Preview(layout.Classifier.GetComponent<RobotGripper>(),prefab.Item,new[]{PoseOf(layout.ClassifierPickup),PoseOf(branch.SortDrop)},out error) ||
                !Preview(branch.Robot.GetComponent<RobotGripper>(),prefab.Item,new[]{PoseOf(branch.Pickup),PoseOf(branch.StorageSlots[0])},out error))return false;
            bool wasCompleted=completed;completed=false;State=CellRunState.Running;startingMaterial=true;
            try
            {
                if(!tracker.TryBeginFactoryRefill(this,kind,out error)){State=CellRunState.Stopped;completed=wasCompleted;return false;}
                plannedCount=tracker.Count;LastError=null;RecordFactoryEvent("입고 요청",kind.ToString());NotifyOperatorCommand();return true;
            }
            finally{startingMaterial=false;}
        }
        private bool MaterialReady(bool requireCompleted,out string error,bool latchPhysicalFault=true)
        {
            error=null;
            if(!Application.isPlaying || !isActiveAndEnabled || !Started || State!=CellRunState.Stopped || IsFaulted || tracker.IsFaulted ||
                tracker.FactoryMaterialActive || ActiveJobCount!=0 || Time.timeScale<=0 || requireCompleted && !completed && tracker.CurrentScenarioSnapshot().Length!=0)
            {error="작업/물류를 마치고 정상 정지한 상태에서 요청하세요. 보충은 이번 생산이 끝난 뒤 가능합니다.";return false;}
            var grippers=new[]{layout.SupplyRobot.GetComponent<RobotGripper>(),layout.Classifier.GetComponent<RobotGripper>()}.Concat(layout.Branches.Select(b=>b.Robot.GetComponent<RobotGripper>()));
            if(grippers.Any(g=>!g.IsReady || !g.IsStopped || g.HeldItem!=null)){error="5대가 정지하고 집게가 비어 있어야 합니다.";return false;}
            if(!tracker.TryCheckPhysicalState(out error,out _)){if(latchPhysicalFault)LatchFault(error);return false;}
            return true;
        }
    }
}
