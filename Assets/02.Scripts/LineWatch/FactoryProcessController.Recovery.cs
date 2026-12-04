using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace LineWatch
{
    public sealed partial class FactoryProcessController
    {
        private bool acknowledgingFactoryFault;
        internal bool IsAcknowledgingFactoryFault=>acknowledgingFactoryFault;
        public string LastAcknowledgedFaultReason {get;private set;}
        public string LastRecoveryReason {get;private set;}
        public DateTime? LastRecoveryUtc {get;private set;}
        public sealed class FactoryJobTermination
        {
            public string ProductId {get;}
            public string RobotId {get;}
            public int Step {get;}
            public string Reason {get;}
            public DateTime ObservedUtc {get;}
            public string Operation {get;}
            internal FactoryJobTermination(FactoryTransferJob job,ProductRecord record,string reason,string operation)
            {ProductId=record.Id;RobotId=job.Gripper.name;Step=job.Step;Reason=reason??record.LossReason;Operation=operation;ObservedUtc=DateTime.UtcNow;}
        }
        private readonly List<FactoryJobTermination> jobTerminations=new List<FactoryJobTermination>();
        public IReadOnlyList<FactoryJobTermination> FactoryJobTerminations=>jobTerminations.AsReadOnly();

        // Readiness never acknowledges faults or changes retained robot/product/transport progress.
        private bool CheckFactoryFaultStopped(out RobotGripper[] grippers,out string error)
        {
            error=null;grippers=null;
            if(!Application.isPlaying || !isActiveAndEnabled || tracker==null || !tracker.isActiveAndEnabled ||
                !Started || !IsFaulted || Time.timeScale<=0)
            {error="활성 Play의 고장 정지 공정에서만 명시 복구할 수 있습니다.";return false;}
#if UNITY_EDITOR
            if(UnityEditor.EditorApplication.isPaused){error="에디터 일시정지를 해제하세요.";return false;}
#endif
            if(layout==null || layout.SupplyRobot==null || layout.Classifier==null || layout.Branches.Any(b=>b.Robot==null))
            {error="원래 5대 로봇의 연결을 확인하세요.";return false;}
            grippers=new[]{layout.SupplyRobot.GetComponent<RobotGripper>(),layout.Classifier.GetComponent<RobotGripper>()}
                .Concat(layout.Branches.Select(b=>b.Robot.GetComponent<RobotGripper>())).ToArray();
            if(grippers.Any(g=>g==null || !g.IsReady || !g.IsStopped))
            {error="5대 로봇이 준비·정지 상태여야 합니다.";return false;}
            return true;
        }
        internal bool CanConfirmFactoryProductLoss(CellProductTracker requester,GrippableItem original,ProductRecord record,out string error)
        {
            error=null;
            if(requester!=tracker){error="같은 공장 추적기의 명시 손실 확정만 허용합니다.";return false;}
            if(!CheckFactoryFaultStopped(out _,out error))return false;
            if(record.Location==ProductLocation.Scara && (supply==null || !ReferenceEquals(supply.Item,original)))
            {error="원래 S01 보유 작업이 남아 있어야 삭제 손실로 종료할 수 있습니다.";return false;}
            if(record.Location==ProductLocation.Fanuc && (sorter==null || !ReferenceEquals(sorter.Item,original)))
            {error="원래 F01 보유 작업이 남아 있어야 삭제 손실로 종료할 수 있습니다.";return false;}
            if(ProductRegistry.IsPacking(record.Location) && (packers[(int)record.Destination]==null || !ReferenceEquals(packers[(int)record.Destination].Item,original)))
            {error="원래 후단 보유 작업이 남아 있어야 삭제 손실로 종료할 수 있습니다.";return false;}
            foreach(var job in new[]{supply,sorter}.Concat(packers).Where(j=>j!=null && ReferenceEquals(j.Item,original)))
            {
                if(IsRetreatJob(job,record) && ReferenceEquals(job.Gripper.HeldItem,null))continue;
                if(record.Location==ProductLocation.Input && job==supply && job.Role==ProcessPhase.Supply && job.Step<=2 &&
                    job.Gripper==layout.SupplyRobot.GetComponent<RobotGripper>() && job.Gripper.HeldItem==null)continue;
                if(record.Location==ProductLocation.Scara && job==supply && job.Role==ProcessPhase.Supply && job.Step>=3 && job.Step<=6 &&
                    job.Gripper==layout.SupplyRobot.GetComponent<RobotGripper>() && ReferenceEquals(job.Gripper.HeldItem,null))continue;
                if(record.Location==ProductLocation.Handoff && job==sorter && job.Role==ProcessPhase.Sorting && job.Step<=2 &&
                    job.Gripper==layout.Classifier.GetComponent<RobotGripper>() && job.Gripper.HeldItem==null && tracker.FactoryStorageSlot(record.Id)!=null)continue;
                if(record.Location==ProductLocation.Fanuc && job==sorter && job.Role==ProcessPhase.Sorting && job.Step>=3 && job.Step<=6 &&
                    job.Gripper==layout.Classifier.GetComponent<RobotGripper>() && ReferenceEquals(job.Gripper.HeldItem,null))continue;
                if(ProductRegistry.IsOutfeed(record.Location) && job==packers[(int)record.Destination] && job.Role==ProcessPhase.Packing && job.Step<=2 &&
                    job.Gripper==layout.Branches.First(b=>FactoryProduct.DestinationFor(b.Kind)==record.Destination).Robot.GetComponent<RobotGripper>() &&
                    job.Gripper.HeldItem==null && tracker.FactoryBranchSnapshot(record.Destination).FirstOrDefault()==record.Id)continue;
                if(ProductRegistry.IsPacking(record.Location) && job==packers[(int)record.Destination] && job.Role==ProcessPhase.Packing && job.Step>=3 && job.Step<=6 &&
                    job.Gripper==layout.Branches.First(b=>FactoryProduct.DestinationFor(b.Kind)==record.Destination).Robot.GetComponent<RobotGripper>() && ReferenceEquals(job.Gripper.HeldItem,null))continue;
                error="원래 상품의 지원하지 않는 단계/보유 상태가 남아 있습니다.";return false;
            }
            return true;
        }
        // Called by the tracker only after the checked loss transition commits, without yielding.
        private bool IsRetreatJob(FactoryTransferJob job,ProductRecord record)=>job.Step>=7 && job.Step<=8 &&
            (job==supply && job.Role==ProcessPhase.Supply && record.Location==ProductLocation.MainConveyor ||
             job==sorter && job.Role==ProcessPhase.Sorting && ProductRegistry.IsOutfeed(record.Location) ||
             job==packers[(int)record.Destination] && job.Role==ProcessPhase.Packing && ProductRegistry.IsOutput(record.Location));
        internal bool IsRetreatingProduct(GrippableItem original,ProductRecord record)=>new[]{supply,sorter}.Concat(packers).Any(j=>j!=null && ReferenceEquals(j.Item,original) && IsRetreatJob(j,record));
        internal void CommitFactoryDestroyedLoss(GrippableItem original,ProductRecord loss,string reason=null,string operation="DestroyedLoss")
        {
            if(supply!=null && ReferenceEquals(supply.Item,original))
            {jobTerminations.Add(new FactoryJobTermination(supply,loss,reason,operation));supply=null;}
            if(sorter!=null && ReferenceEquals(sorter.Item,original))
            {jobTerminations.Add(new FactoryJobTermination(sorter,loss,reason,operation));sorter=null;}
            for(int i=0;i<packers.Length;i++)
                if(packers[i]!=null && ReferenceEquals(packers[i].Item,original))
                {jobTerminations.Add(new FactoryJobTermination(packers[i],loss,reason,operation));packers[i]=null;}
            RecordFactoryEvent(operation=="ReturnToQueue"?"원본 재입고 요청":"명시 손실 처리",loss.Id+" · "+(reason??loss.LossReason));
            NotifyOperatorCommand();
        }
        public bool CanAcknowledgeFault(out string error)
        {
            if(!CheckFactoryFaultStopped(out var grippers,out error))return false;
            if(CurrentTraining!=null && CurrentTraining.CausePresent)
            {error="설비 수리와 복귀 시험을 먼저 마치세요: "+CurrentTraining.Remedy;return false;}
            if(!tracker.FactoryMaterialActive && ActiveJobCount==0 && tracker.FactoryLostCount==0 && tracker.FactoryCompletedLostCount==0 && CurrentTraining==null)
            {error="보존된 물류/로봇 작업 또는 명시 손실 확정 이력이 필요합니다.";return false;}
            if(tracker.FactoryMaterialActive)
            {
                if(!tracker.CheckFactoryMaterialRecovery(out error))return false;
                if(!tracker.FactoryMaterialRecoveryReturn)
                {
                    if(ActiveJobCount!=0){error="물류 이송과 로봇 작업이 동시에 남아 있습니다.";return false;}
                    if(grippers.Any(g=>g.HeldItem!=null)){error="물류 복구는 모든 실제 집게가 비어 있어야 합니다.";return false;}
                    return true;
                }
            }
            var jobs=new[]{supply,sorter}.Concat(packers).Where(j=>j!=null).ToArray();
            if(!tracker.TryCheckPhysicalState(out error))return false;
            if(jobs.Select(j=>j.Item).Distinct().Count()!=jobs.Length || jobs.Select(j=>j.Gripper).Distinct().Count()!=jobs.Length ||
                jobs.Any(j=>!grippers.Contains(j.Gripper)))
            {error="보존된 각 로봇 작업은 서로 다른 원래 상품/집게와 연결돼야 합니다.";return false;}
            if(grippers.Any(g=>g.HeldItem!=null && !jobs.Any(j=>j.Gripper==g && j.Item==g.HeldItem)))
            {error="남은 로봇 작업과 연결되지 않은 실제 보유가 있습니다.";return false;}
            // All jobs are read-only checks. A later failure must not acknowledge an earlier job.
            foreach(var job in jobs)
                if(!CanResumeFactoryJob(job,out error)){error=job.Gripper.name+": "+error;return false;}
            return true;
        }
        private bool CanResumeFactoryJob(FactoryTransferJob job,out string error)
        {
            error=null;
            var product=job.Item.GetComponent<FactoryProduct>();var branch=product!=null?layout.GetBranch(product.Kind):null;
            if(branch==null || !tracker.TryGet(job.Item.ProductId,out var record) || product.Destination!=record.Destination)
            {error="원래 상품의 품목/목적지/작업 구역을 확인하세요.";return false;}
            bool classifier=job==sorter,packing=job.Role==ProcessPhase.Packing;
            var target=packing?tracker.FactoryStorageSlot(job.Item.ProductId):classifier?branch.SortDrop:layout.MainEntry;
            var expectedRobot=packing?branch.Robot.GetComponent<RobotGripper>():classifier?layout.Classifier.GetComponent<RobotGripper>():layout.SupplyRobot.GetComponent<RobotGripper>();
            if(target==null || job.Gripper!=expectedRobot || packing && packers[(int)record.Destination]!=job)
            {error="보존된 로봇/놓기 기준점 연결이 바뀌었습니다.";return false;}
            if(classifier && !tracker.CheckFactoryClassifierRecovery(job.Item.ProductId,job.Step,out error))return false;
            if(packing && !tracker.CheckFactoryPackingRecovery(job.Item.ProductId,job.Step,out error))return false;
            if(job.Step<=1)
            {
                if(classifier && layout.ClassifierPickup==null){error="분류 집기 기준점이 없습니다.";return false;}
                var pick=packing?PoseOf(branch.Pickup):classifier?PoseOf(layout.ClassifierPickup):new Pose(job.Item.Body.position,job.Item.Body.rotation);
                return job.CanResumeBeforeGrip(pick,PoseOf(target),out error);
            }
            if(job.Step==2 || job.Step==6)
            {
                if(job.Step==6 && !packing)
                {
                    bool space=classifier?tracker.CanReserveFactoryDestination(job.Item.ProductId,out error):tracker.CanAcceptFactoryMain(out error);
                    if(!space)return false;
                }
                return job.CanResumeCommand(PoseOf(target),out error);
            }
            if(job.Step==7 || job.Step==8)
            {
                if(!classifier && !packing && !tracker.CheckFactorySupplyRetreat(job.Item.ProductId,out error))return false;
                return job.CanResumeRetreat(PoseOf(target),out error);
            }
            return job.CanResumeHolding(PoseOf(target),out error);
        }

        public bool CanAcknowledgeFault(string reason,out string error)
        {
            error=null;
            if(string.IsNullOrWhiteSpace(reason)){error="원인 조치와 실물 확인 내용을 입력하세요.";return false;}
            return CanAcknowledgeFault(out error);
        }
        public bool TryAcknowledgeFault(string reason,out string error)
        {
            if(!CanAcknowledgeFault(reason,out error))return false;
            return AcknowledgeFault(reason,out error);
        }
        // Preserve the older material-only API contract for callers already using it.
        public bool CanAcknowledgeMaterialFault(out string error)
        {
            if(!CanAcknowledgeFault(out error))return false;
            if(!tracker.FactoryMaterialActive || ActiveJobCount!=0)
            {error="이 API는 로봇 작업이 없는 입고/출하 이송 고장만 지원합니다.";return false;}
            return true;
        }
        public bool CanAcknowledgeMaterialFault(string reason,out string error)
        {
            error=null;
            if(string.IsNullOrWhiteSpace(reason)){error="원인 조치와 실물 확인 내용을 입력하세요.";return false;}
            return CanAcknowledgeMaterialFault(out error);
        }
        public bool TryAcknowledgeMaterialFault(string reason,out string error)
        {
            if(!CanAcknowledgeMaterialFault(reason,out error))return false;
            return AcknowledgeFault(reason,out error);
        }
        private bool AcknowledgeFault(string reason,out string error)
        {
            string fault=LastError;
            acknowledgingFactoryFault=true;
            try{if(!tracker.TryAcknowledgeFactoryFault(this,out error))return false;}
            finally{acknowledgingFactoryFault=false;}
            LastAcknowledgedFaultReason=fault;LastRecoveryReason=reason.Trim();LastRecoveryUtc=DateTime.UtcNow;
            ActiveAlarm?.Acknowledge(LastRecoveryReason,LastRecoveryUtc.Value);ActiveAlarm=null;
            CompleteTrainingRecovery(LastRecoveryReason,LastRecoveryUtc.Value);
            RecordFactoryEvent("고장 명시 해제",LastRecoveryReason);
            LastError=null;State=CellRunState.Paused;NotifyOperatorCommand();return true;
        }
    }
}
