using System;
using System.Linq;

namespace LineWatch
{
    public sealed partial class CellStatePublisher
    {
        private FactoryProcessController factory;
        private FactoryProcessLayout factoryLayout;
        private bool TryCaptureFactory(out Snapshot snapshot,out string error)
        {
            snapshot=null;error=null;
            if(!factory.isActiveAndEnabled || tracker==null || !tracker.isActiveAndEnabled || factoryLayout==null ||
                factoryLayout.SupplyRobot==null || factoryLayout.Classifier==null || factoryLayout.Branches.Count!=3 || factoryLayout.Branches.Any(b=>b.Robot==null))
            {error="단일 공정의 관리자·추적기·5대 로봇 연결이 필요합니다.";return false;}
            var records=tracker.Snapshot();
            snapshot=new Snapshot{state=factory.State.ToString(),faultReason=factory.LastError,handoffProductId=tracker.HandoffProductId,
                sessionId=commandSessionId,expectedServerInstanceId=ServerInstanceId,expectedRevision=expectedRevision,products=ReadProducts(),
                robots=new[]{ReadFactoryScara("S01",factoryLayout.SupplyRobot),
                    new RobotSnapshot{id="F01",kind="FANUC",state=FactoryRobotState("F01"),step=factory.RobotStatus("F01"),heldProductId=factory.RobotHeldProductId("F01"),kinematics=ReadFanuc(factoryLayout.Classifier)},
                    ReadFactoryScara("S02",factoryLayout.GetBranch(FactoryProductKind.Carton).Robot),
                    ReadFactoryScara("S03",factoryLayout.GetBranch(FactoryProductKind.PlasticBox).Robot),
                    ReadFactoryScara("S04",factoryLayout.GetBranch(FactoryProductKind.Can).Robot)},
                factory=new FactorySnapshot{scenarioNumber=tracker.ScenarioNumber,currentProductIds=tracker.CurrentScenarioSnapshot().Select(r=>r.Id).ToArray(),
                    completedCount=tracker.FactoryCompletedCount,residentCount=tracker.FactoryResidentCount,lostCount=tracker.FactoryLostCount,
                    uncertainIds=records.Where(r=>tracker.IsFactoryProductUncertain(r.Id)).Select(r=>r.Id).ToArray(),mainIds=tracker.FactoryMainSnapshot(),
                    branches=Enum.GetValues(typeof(ProductDestination)).Cast<ProductDestination>().Select(d=>new BranchSnapshot{destination=d.ToString(),queueIds=tracker.FactoryBranchSnapshot(d),packingProductId=tracker.FactoryPackingProductId(d)}).ToArray(),
                    storageSlots=records.Where(r=>tracker.FactoryStorageSlot(r.Id)!=null).Select(r=>new SlotSnapshot{id=r.Id,destination=r.Destination.ToString(),slot=tracker.FactoryStorageSlot(r.Id).name}).ToArray(),
                    shippedIds=tracker.FactoryShippedIds(),completedLostIds=tracker.FactoryCompletedLostIds(),materialStatus=tracker.FactoryMaterialStatus,
                    totalRunningSeconds=factory.TotalRunningSeconds,scenarioRunningSeconds=factory.ScenarioRunningSeconds,
                    alarms=factory.FactoryAlarms.ToArray(),events=factory.FactoryEvents.ToArray(),trainingEnabled=factory.TrainingEnabled,trainingSecondsToNext=factory.TrainingSecondsToNext,
                    continuousOperation=GetComponent<FactoryMaterialDemo>()!=null && GetComponent<FactoryMaterialDemo>().ContinuousOperation,
                    refillBatchSize=factoryLayout.SupplySlots.Count,mainCapacity=CellProductTracker.FactoryMainCapacity,branchCapacity=CellProductTracker.FactoryBranchCapacity,
                    trainingHistory=factory.TrainingHistory.Select(t=>new TrainingSnapshot{number=t.Number,scenario=t.Scenario,kind=t.Kind.ToString(),equipmentId=t.EquipmentId,title=t.Title,remedy=t.Remedy,causePresent=t.CausePresent,
                        maintenance=new MaintenanceSnapshot{diagnosed=t.DiagnosisCompleted,signal=t.SensorSignal,temperature=t.Temperature,driveIsolated=t.DriveIsolated,guideOpen=t.GuideOpen,jamPresent=t.JamPresent,coolingOn=t.CoolingOn,testPassed=t.TestPassed,repairs=t.Repairs.ToArray()},
                        occurredUtc=t.OccurredUtc,remediedUtc=t.RemediedUtc,remedyReason=t.RemedyReason,resolvedUtc=t.ResolvedUtc,recoveryReason=t.RecoveryReason}).ToArray()}};
            return true;
        }
        private RobotSnapshot ReadFactoryScara(string id,ScaraJointLab robot)=>new RobotSnapshot{id=id,kind="SCARA",state=FactoryRobotState(id),step=factory.RobotStatus(id),heldProductId=factory.RobotHeldProductId(id),kinematics=ReadScara(robot)};
        private string FactoryRobotState(string id)=>factory.IsFaulted?"Faulted":factory.State==CellRunState.Paused?"Paused":factory.State==CellRunState.Stopped?
            factory.Completed?"Completed":"Idle":factory.RobotStatus(id)=="대기"?"Idle":"Running";
        [Serializable]
        private sealed class FactorySnapshot
        {
            public string model="SingleProcessV1";
            public int scenarioNumber,completedCount,residentCount,lostCount;
            public string[] currentProductIds,uncertainIds,mainIds,shippedIds,completedLostIds;
            public BranchSnapshot[] branches;public SlotSnapshot[] storageSlots;
            public string materialStatus;public double totalRunningSeconds,scenarioRunningSeconds,trainingSecondsToNext;
            public bool trainingEnabled;public FactoryProcessController.FactoryAlarmRecord[] alarms;public FactoryProcessController.FactoryEventRecord[] events;
            public bool continuousOperation;public int refillBatchSize,mainCapacity,branchCapacity;
            public TrainingSnapshot[] trainingHistory;
        }
        [Serializable] private sealed class BranchSnapshot {public string destination,packingProductId;public string[] queueIds;}
        [Serializable] private sealed class SlotSnapshot {public string id,destination,slot;}
        [Serializable] private sealed class TrainingSnapshot
        {
            public int number,scenario;public string kind,equipmentId,title,remedy,remedyReason,recoveryReason;public bool causePresent;
            public DateTime occurredUtc;public DateTime? remediedUtc,resolvedUtc;
            public MaintenanceSnapshot maintenance;
        }
        [Serializable] private sealed class MaintenanceSnapshot
        {public bool diagnosed,driveIsolated,guideOpen,jamPresent,coolingOn,testPassed;public float signal,temperature;public string[] repairs;}
    }
}
