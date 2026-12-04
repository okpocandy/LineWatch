using System;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;

namespace LineWatch
{
    // Batch pipeline: independent robot transfers, shared FIFO belts and persistent terminal-slot claims.
    [DefaultExecutionOrder(500)]
    [RequireComponent(typeof(FactoryProcessLayout),typeof(CellProductTracker))]
    public sealed partial class FactoryProcessController : MonoBehaviour
    {
        public enum ProcessPhase { Ready, Supply, MainConveyor, Sorting, BranchConveyor, Packing, Completed }
        [SerializeField] private bool runOnPlay=true;
        [SerializeField] private bool batchMode=true;
        [SerializeField] private FactoryProductKind sampleKind=FactoryProductKind.Carton;
        private FactoryProcessLayout layout;
        private CellProductTracker tracker;
        private FactoryTransferJob supply,sorter,issuing,finishing;
        private readonly FactoryTransferJob[] packers=new FactoryTransferJob[3];
        private int plannedCount;
        private bool completed;
        private bool automaticStart;
        public CellRunState State {get;private set;}=CellRunState.Stopped;
        public bool Started {get;private set;}
        public bool IsFaulted=>State==CellRunState.Faulted;
        public string LastError {get;private set;}
        public bool Completed=>completed && !IsFaulted && State==CellRunState.Stopped;
        public bool IsBatch=>batchMode;
        private FactoryTransferJob Focus=>supply??sorter??packers.FirstOrDefault(j=>j!=null);
        public string ProductId=>Focus?.Item.ProductId??tracker?.Snapshot().LastOrDefault()?.Id;
        public FactoryProductKind SampleKind=>batchMode && Focus!=null?Focus.Item.GetComponent<FactoryProduct>().Kind:sampleKind;
        public ProductDestination Destination=>FactoryProduct.DestinationFor(SampleKind);
        public FactoryProcessLayout.Branch SelectedBranch=>layout.GetBranch(SampleKind);
        public string ActiveRobot=>Focus?.Gripper.name;
        public int RobotStep=>Focus?.Step??0;
        public ProcessPhase Phase=>completed?ProcessPhase.Completed:Focus!=null?Focus.Role:Started && tracker.CurrentScenarioSnapshot().Length>0?ProcessPhase.MainConveyor:ProcessPhase.Ready;
        public int ActiveJobCount=>(supply!=null?1:0)+(sorter!=null?1:0)+packers.Count(j=>j!=null);
        public string SupplyWaitReason {get;private set;}
        public string ClassifierWaitReason {get;private set;}
        public double MainBackpressureSeconds {get;private set;}
        public double DestinationBackpressureSeconds {get;private set;}
        internal bool AllowsTrackerMutation=>Application.isPlaying && isActiveAndEnabled && State==CellRunState.Running && Time.timeScale>0;
        internal bool MainPickupClear=>sorter==null || sorter.Step>=4;
        internal bool BranchPickupClear(ProductDestination d)=>packers[(int)d]==null || packers[(int)d].Step>=4;
        private void Awake(){layout=GetComponent<FactoryProcessLayout>();tracker=GetComponent<CellProductTracker>();ScheduleNextIncident();}
        private void Start()
        {
            if(!runOnPlay)return;
            automaticStart=true;
            try{if(!TryExecute(CellRunCommand.Start,out var error))LastError=error;}
            finally{automaticStart=false;}
        }

        public bool TrySelectSampleKind(FactoryProductKind kind,out string error)
        {
            error=null;
            if(!Application.isPlaying || !isActiveAndEnabled || State!=CellRunState.Stopped || Started || tracker.Count!=0 || tracker.IsFaulted)
            {error="등록 전 정상 정지 상태에서만 단품 모드를 선택할 수 있습니다.";return false;}
            if(!Enum.IsDefined(typeof(FactoryProductKind),kind) || layout.GetBranch(kind)==null){error="연결된 품목을 선택하세요.";return false;}
            sampleKind=kind;batchMode=false;return true;
        }
        // Availability queries never move equipment, register products, or acknowledge faults.
        public bool CanExecute(CellRunCommand command,out string error)
        {
            error=null;
            if(!Application.isPlaying || !isActiveAndEnabled || Time.timeScale<=0){error="활성 Play와 정상 시간 배율이 필요합니다.";return false;}
            if(IsFaulted || tracker.IsFaulted){error="고장 원인/보유를 확인하세요. 재활성화로 해제하지 않습니다.";return false;}
            if(command==CellRunCommand.Reset){error="사유와 대상 시나리오가 필요한 TryResetScenario를 사용하세요. 고장 해제는 별도입니다.";return false;}
            switch(command)
            {
                case CellRunCommand.Start:
                    var material=GetComponent<FactoryMaterialDemo>();bool continuous=batchMode && material!=null && material.isActiveAndEnabled && material.ContinuousOperation;
                    if(Started && tracker.CurrentScenarioSnapshot().Length==0 && !continuous){error="새 시나리오는 입고 +1로 실제 재고를 보충하세요.";return false;}
                    if(State==CellRunState.Stopped && (!completed || continuous))return true;
                    error="정지 상태에서 시작하세요. 생산 완료 뒤에는 입고/출하를 선택하세요.";return false;
                case CellRunCommand.Resume:
                    if(State==CellRunState.Paused)return true;
                    error="일시정지 상태에서 재개하세요.";return false;
                case CellRunCommand.Pause:
                    if(Started && !completed && State==CellRunState.Running)return true;
                    error="운전 중에만 일시정지할 수 있습니다.";return false;
                case CellRunCommand.Stop:
                    if(Started && !completed && (State==CellRunState.Running || State==CellRunState.Paused))return true;
                    error="진행 중인 공정에서 정지하세요.";return false;
                default:error="지원하지 않는 명령입니다.";return false;
            }
        }
        public bool TryExecute(CellRunCommand command,out string error)
        {
            if(!CanExecute(command,out error))return false;
            if(command==CellRunCommand.Start || command==CellRunCommand.Resume)
            {
                if(!Started)
                {
                    var stock=batchMode?layout.InitialStock.ToArray():layout.InitialStock.Where(p=>p!=null && p.Kind==sampleKind).Take(1).ToArray();
                    if(!Preflight(stock,out error))return false;
                    State=CellRunState.Running;
                    if(!tracker.TryRegisterFactoryStock(this,stock,out error)){LatchFault(error);return false;}
                    plannedCount=stock.Length;Started=true;
                }
                else {completed=false;State=CellRunState.Running;}
                LastError=null;RecordFactoryEvent(command==CellRunCommand.Start?"시작":"재개");NotifyOperatorCommand(command);return true;
            }
            if(command==CellRunCommand.Pause || command==CellRunCommand.Stop)
            {
                State=command==CellRunCommand.Pause?CellRunState.Paused:CellRunState.Stopped;StopRobots();RecordFactoryEvent(command==CellRunCommand.Pause?"일시정지":"정지");NotifyOperatorCommand(command);return true;
            }
            error="지원하지 않는 명령입니다.";return false;
        }
        internal void NotifyOperatorCommand(CellRunCommand? command=null)
        {if(!automaticStart)GetComponent<FactoryMaterialDemo>()?.OperatorCommandAccepted(command);}
        internal bool CanIssueRobotCommand(Component target,RobotWaypointSequence requester,out string error)
        {
            error=null;
            if(!AllowsTrackerMutation || issuing==null || requester!=null || !target.transform.IsChildOf(issuing.Gripper.transform))
            {error="이번 공정 작업의 로봇 명령만 허용합니다. 외부 수동/순차 명령은 차단합니다.";return false;}
            return true;
        }
        internal bool IsCommandActor(RobotGripper g,GrippableItem item)=>AllowsTrackerMutation && issuing!=null && issuing.Gripper==g && issuing.Item==item;
        internal bool IsRetreatedTransfer(string id)=>finishing!=null && finishing.Item.ProductId==id && finishing.Step==8 && finishing.Gripper.IsStopped;
        internal bool IssueMove(FactoryTransferJob job,Pose goal,out string error)
        {
            issuing=job;
            try
            {
                if(job.Gripper.Scara!=null)return job.Gripper.Scara.TryMoveTcp(goal.position,Yaw(goal.rotation),ScaraJointLab.IkSelection.Nearest,out _,out error);
                return job.Gripper.Fanuc.TryMoveTcp(goal.position,goal.rotation,FanucJointLab.IkSeedPolicy.CurrentThenFixed,out _,out error);
            }
            finally{issuing=null;}
        }
        internal bool IssueGrip(FactoryTransferJob job,bool release,out string error)
        {issuing=job;try{return release?job.Gripper.TryRelease(out error):job.Gripper.TryGrip(job.Item,out error);}finally{issuing=null;}}
        private void Update()
        {
            UpdateMaintenance(Time.deltaTime);
            if(tracker.IsFaulted){LatchFault(tracker.FaultReason,productId:tracker.FaultProductId);return;}
            if(!AllowsTrackerMutation || !Started)return;
            if(!tracker.TryCheckPhysicalState(out var physicalError,out var physicalId)){LatchFault(physicalError,productId:physicalId);return;}
            TotalRunningSeconds+=Time.deltaTime;ScenarioRunningSeconds+=Time.deltaTime;
            if(AdvanceFactoryTraining(Time.deltaTime))return;
            if(tracker.FactoryMaterialActive)return;
            if(!Tick(ref supply) || !Tick(ref sorter))return;
            for(int i=0;i<packers.Length;i++)if(!Tick(ref packers[i]))return;
            SupplyWaitReason=null;ClassifierWaitReason=null;
            if(sorter==null && tracker.TryFactoryClassifierHead(out var head))
            {
                if(tracker.CanReserveFactoryDestination(head.ProductId,out var reason))
                {
                    if(!tracker.TryReserveFactoryDestination(this,head.ProductId,out var error)){LatchFault(error);return;}
                    var branch=layout.GetBranch(head.GetComponent<FactoryProduct>().Kind);
                    sorter=new FactoryTransferJob(layout.Classifier.GetComponent<RobotGripper>(),head,PoseOf(layout.ClassifierPickup),PoseOf(branch.SortDrop),ProcessPhase.Sorting);
                }
                else {ClassifierWaitReason=reason;DestinationBackpressureSeconds+=Time.deltaTime;}
            }
            foreach(var branch in layout.Branches)
            {
                var d=FactoryProduct.DestinationFor(branch.Kind);int index=(int)d;
                if(packers[index]==null && tracker.TryFactoryPackingHead(d,out var item,out var slot))
                    packers[index]=new FactoryTransferJob(branch.Robot.GetComponent<RobotGripper>(),item,PoseOf(branch.Pickup),PoseOf(slot),ProcessPhase.Packing);
            }
            if(supply==null && tracker.WaitingSnapshot().Count>0)
            {
                if(tracker.CanAcceptFactoryMain(out var reason))
                {
                    if(!tracker.TryFeedFactoryStock(this,out var item,out var error)){LatchFault(error);return;}
                    supply=new FactoryTransferJob(layout.SupplyRobot.GetComponent<RobotGripper>(),item,new Pose(item.Body.position,item.Body.rotation),PoseOf(layout.MainEntry),ProcessPhase.Supply);
                }
                else {SupplyWaitReason=reason;MainBackpressureSeconds+=Time.deltaTime;}
            }
            if(!tracker.FactoryMaterialActive && tracker.FactoryCompletedCount+tracker.FactoryLostCount==plannedCount && ActiveJobCount==0 && tracker.FactoryResidentCount==0 && tracker.FactoryUncertainCount==0)
            {completed=true;State=CellRunState.Stopped;RecordFactoryEvent("공정 종료","현재 등록 "+tracker.CurrentScenarioSnapshot().Length);}
        }
        private bool Tick(ref FactoryTransferJob job)
        {
            if(job==null)return true;
            bool done=job.Advance(this,out var error);
            if(error!=null){LatchFault(error,job.Gripper.name,job.Item.ProductId);return false;}
            if(!done)return true;
            if(job.Role!=ProcessPhase.Packing)
            {
                finishing=job;
                try{if(!tracker.TryReleaseFactoryTravel(this,job.Item.ProductId,out error)){LatchFault(error,job.Gripper.name,job.Item.ProductId);return false;}}
                finally{finishing=null;}
            }
            job=null;return true;
        }
        private void FixedUpdate()
        {
            if(!AllowsTrackerMutation || !Started)return;
            bool ok=tracker.FactoryMaterialActive?tracker.TryAdvanceFactoryMaterial(this,Time.fixedDeltaTime,out var error):tracker.TryAdvanceFactoryBelts(this,Time.fixedDeltaTime,out error);
            if(!ok)LatchFault(error);
        }
        public string RobotStatus(string id)
        {
            var job=id=="S01"?supply:id=="F01"?sorter:id=="S02"?packers[0]:id=="S03"?packers[1]:packers[2];
            if(IsFaulted)return "인터록 정지";
            if(State==CellRunState.Paused)return "일시정지";
            if(State==CellRunState.Stopped)return completed?"완료":"정지";
            if(job!=null)return new[]{"접근","하강","집기","들기","목표 접근","하강","놓기","퇴피","퇴피 완료"}[job.Step];
            if(id=="S01" && SupplyWaitReason!=null || id=="F01" && ClassifierWaitReason!=null)return "정체 대기";
            return "대기";
        }
        private bool Preflight(IReadOnlyList<FactoryProduct> stock,out string error)
        {
            error=null;if(stock.Count==0 || stock.Any(p=>p==null || !p.Item.IsReady || p.Item.Owner!=null || p.Item.IsTracked))
            {error="미등록/미보유인 원래 재고를 확인하세요.";return false;}
            var grippers=new[]{layout.SupplyRobot.GetComponent<RobotGripper>(),layout.Classifier.GetComponent<RobotGripper>()}.Concat(layout.Branches.Select(b=>b.Robot.GetComponent<RobotGripper>()));
            if(grippers.Any(g=>!g.IsReady || !g.IsStopped || g.HeldItem!=null)){error="5대 로봇의 연결·정지·보유를 확인하세요.";return false;}
            foreach(var product in stock)
                if(!Preview(layout.SupplyRobot.GetComponent<RobotGripper>(),product.Item,new[]{new Pose(product.Item.Body.position,product.Item.Body.rotation),PoseOf(layout.MainEntry)},out error))return false;
            foreach(var group in stock.GroupBy(p=>p.Kind))
            {
                var product=group.First();var b=layout.GetBranch(group.Key);
                if(b==null || !Preview(layout.Classifier.GetComponent<RobotGripper>(),product.Item,new[]{PoseOf(layout.ClassifierPickup),PoseOf(b.SortDrop)},out error))return false;
                var targets=new[]{PoseOf(b.Pickup)}.Concat(b.StorageSlots.Take(group.Count()).Select(PoseOf)).ToArray();
                if(!Preview(b.Robot.GetComponent<RobotGripper>(),product.Item,targets,out error))return false;
            }
            return true;
        }
        internal static bool Preview(RobotGripper g,GrippableItem item,IReadOnlyList<Pose> stations,out string error)
        {
            error=null;
            foreach(var station in stations)for(int lift=0;lift<2;lift++)
            {
                var goal=station;goal.position+=Vector3.up*(lift*.05f);
                if(!PreviewStation(g,item,goal,out error))return false;
            }
            return true;
        }
        internal static bool PreviewStation(RobotGripper g,GrippableItem item,Pose station,out string error)
        {
            var p=FactoryTransferJob.WorkPose(g,item,station);
            bool ok=g.Scara!=null?g.Scara.TrySelectTcpSolution(p.position,Yaw(p.rotation),ScaraJointLab.IkSelection.Nearest,out _,out _,out error):g.Fanuc.TryPreviewTcp(p.position,p.rotation,FanucJointLab.IkSeedPolicy.CurrentThenFixed,out _,out error);
            if(!ok)error=g.name+" 작업점: "+error;return ok;
        }
        internal void LatchFault(string error,string equipmentId=null,string productId=null)
        {if(IsFaulted)return;State=CellRunState.Faulted;LastError=error;RaiseFactoryAlarm(error,equipmentId,productId);StopRobots();}
        private void StopRobots()
        {
            if(layout==null)return;
            if(layout.SupplyRobot!=null)layout.SupplyRobot.StopAll();if(layout.Classifier!=null)layout.Classifier.StopAll();
            foreach(var b in layout.Branches)if(b.Robot!=null)b.Robot.StopAll();
            supply?.Rearm();sorter?.Rearm();foreach(var job in packers)job?.Rearm();
        }
        private void OnDisable(){if(Application.isPlaying && Started && !Completed)LatchFault("단일 공정 관리자가 비활성화되었습니다.");}
        private static Pose PoseOf(Transform t)=>new Pose(t.position,t.rotation);
        private static float Yaw(Quaternion q)=>Vector3.SignedAngle(Vector3.forward,q*Vector3.forward,Vector3.up);
    }
}
