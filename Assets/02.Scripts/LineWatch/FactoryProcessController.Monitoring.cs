using System;
using System.Collections.Generic;
using UnityEngine;

namespace LineWatch
{
    public sealed partial class FactoryProcessController
    {
        public sealed class FactoryAlarmRecord
        {
            public int Number {get;}
            public int Scenario {get;}
            public string EquipmentId {get;}
            public string ProductId {get;}
            public string Reason {get;}
            public bool IsTraining {get;}
            public DateTime OccurredUtc {get;}
            public DateTime? AcknowledgedUtc {get;private set;}
            public string RecoveryReason {get;private set;}
            internal FactoryAlarmRecord(int number,int scenario,string equipment,string product,string reason,bool training)
            {Number=number;Scenario=scenario;EquipmentId=equipment;ProductId=product;Reason=reason;IsTraining=training;OccurredUtc=DateTime.UtcNow;}
            internal void Acknowledge(string reason,DateTime utc){RecoveryReason=reason;AcknowledgedUtc=utc;}
        }
        public sealed class FactoryEventRecord
        {
            public int Number {get;}
            public int Scenario {get;}
            public string Action {get;}
            public string Detail {get;}
            public DateTime ObservedUtc {get;}
            internal FactoryEventRecord(int number,int scenario,string action,string detail)
            {Number=number;Scenario=scenario;Action=action;Detail=detail;ObservedUtc=DateTime.UtcNow;}
        }
        private readonly List<FactoryAlarmRecord> factoryAlarms=new List<FactoryAlarmRecord>();
        private readonly List<FactoryEventRecord> factoryEvents=new List<FactoryEventRecord>();
        public IReadOnlyList<FactoryAlarmRecord> FactoryAlarms=>factoryAlarms.AsReadOnly();
        public IReadOnlyList<FactoryEventRecord> FactoryEvents=>factoryEvents.AsReadOnly();
        public FactoryAlarmRecord ActiveAlarm {get;private set;}
        public double TotalRunningSeconds {get;private set;}
        public double ScenarioRunningSeconds {get;private set;}
        public double CompletedPerRunningMinute=>TotalRunningSeconds>0?tracker.FactoryCompletedCount*60/TotalRunningSeconds:0;

        private void RecordFactoryEvent(string action,string detail=null,int? scenario=null)
            =>factoryEvents.Add(new FactoryEventRecord(factoryEvents.Count+1,scenario??tracker.ScenarioNumber,action,detail));
        private void RaiseFactoryAlarm(string reason,string equipment,string product)
        {
            ActiveAlarm=new FactoryAlarmRecord(factoryAlarms.Count+1,tracker.ScenarioNumber,equipment??FactoryFaultEquipment(product),product,reason,CurrentTraining!=null);
            factoryAlarms.Add(ActiveAlarm);RecordFactoryEvent("고장 발생",ActiveAlarm.EquipmentId+" · "+product+" · "+reason);
        }
        private string FactoryFaultEquipment(string product)
        {
            if(product==null || !tracker.TryGet(product,out var record))return "PROCESS";
            if(tracker.FactoryMaterialEquipmentFor(product)!=null)return tracker.FactoryMaterialEquipmentFor(product);
            switch(record.Location)
            {
                case ProductLocation.Waiting:case ProductLocation.Receiving:return "RECEIVING";
                case ProductLocation.Input:case ProductLocation.Scara:return "S01";
                case ProductLocation.MainConveyor:case ProductLocation.Handoff:return "MAIN";
                case ProductLocation.Fanuc:return "F01";
            }
            if(ProductRegistry.IsOutfeed(record.Location))return "BRANCH-"+record.Destination;
            if(ProductRegistry.IsPacking(record.Location))return new[]{"S02","S03","S04"}[(int)record.Destination];
            if(ProductRegistry.IsOutput(record.Location))return "STORAGE-"+record.Destination;
            return "PROCESS";
        }
        // Read the sole physical owner; this is a display query, never a second ownership record.
        public string RobotHeldProductId(string robotId)
        {
            var g=robotId=="S01"?layout.SupplyRobot.GetComponent<RobotGripper>():robotId=="F01"?layout.Classifier.GetComponent<RobotGripper>():
                robotId=="S02"?layout.GetBranch(FactoryProductKind.Carton).Robot.GetComponent<RobotGripper>():
                robotId=="S03"?layout.GetBranch(FactoryProductKind.PlasticBox).Robot.GetComponent<RobotGripper>():
                robotId=="S04"?layout.GetBranch(FactoryProductKind.Can).Robot.GetComponent<RobotGripper>():null;
            return g!=null && g.HeldItem!=null && g.HeldItem.Owner==g?g.HeldItem.ProductId:null;
        }
    }
}
