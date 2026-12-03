using UnityEngine;

namespace LineWatch
{
    // A retained transfer program, not a product owner. Only RobotGripper claims/releases the physical item.
    internal sealed class FactoryTransferJob
    {
        public RobotGripper Gripper {get;}
        public GrippableItem Item {get;}
        public FactoryProcessController.ProcessPhase Role {get;}
        public int Step {get;private set;}
        private readonly Pose pick,drop;
        private bool issued;
        public FactoryTransferJob(RobotGripper gripper,GrippableItem item,Pose from,Pose to,FactoryProcessController.ProcessPhase role)
        {Gripper=gripper;Item=item;pick=from;drop=to;Role=role;}
        public void Rearm(){issued=false;}
        public bool CanResumeBeforeGrip(Pose currentPick,Pose currentDrop,out string error)
        {
            error=null;
            if(Step>1 || Gripper==null || !Gripper.IsReady || !Gripper.IsStopped || Item==null || !Item.IsReady || Item.Owner!=null || Gripper.HeldItem!=null)
            {error="이번 로봇 복구는 미보유 상태의 집기 전 접근/하강 단계만 지원합니다.";return false;}
            if(!SameStation(pick,currentPick) || !SameStation(drop,currentDrop))
            {error="보존된 로봇 집기/놓기 목표와 현재 작업 기준점이 다릅니다.";return false;}
            return FactoryProcessController.Preview(Gripper,Item,new[]{pick,drop},out error);
        }
        private static bool SameStation(Pose a,Pose b)=>Vector3.Distance(a.position,b.position)<=RobotGripper.PositionToleranceMetres &&
            RobotGripper.RotationError(a.rotation,b.rotation)<=RobotGripper.RotationToleranceDegrees;
        public bool CanResumeHolding(Pose currentDrop,out string error)
        {
            error=null;
            if(Step<3 || Step>5 || Gripper==null || !Gripper.IsStopped)
            {error="현재 단계는 보유 운반 복구 대상이 아닙니다.";return false;}
            if(!Gripper.TryCheckHeldItem(Item,out error))return false;
            if(!SameStation(drop,currentDrop)){error="보존된 놓기 목표와 현재 놓기 기준점이 다릅니다.";return false;}
            for(int next=Step;next<8;next++)
            {
                if(next==6)continue; // Release still runs only through RobotGripper after an explicit Resume.
                var station=next==3?pick:drop;if(next!=5)station.position+=Vector3.up*.05f;
                if(!FactoryProcessController.PreviewStation(Gripper,Item,station,out error))return false;
            }
            return true;
        }
        public bool CanResumeCommand(Pose currentDrop,out string error)
        {
            error=null;
            if((Step!=2 && Step!=6) || Gripper==null || !Gripper.IsStopped || Item==null || !Item.IsReady)
            {error="정지한 원래 로봇/상품의 집기 또는 놓기 명령 직전 단계가 필요합니다.";return false;}
            if(!SameStation(drop,currentDrop)){error="보존된 놓기 목표와 현재 놓기 기준점이 다릅니다.";return false;}
            var actual=new Pose(Item.Body.position,Item.Body.rotation);
            if(Step==2)
            {
                if(!SameStation(pick,actual)){error="원래 상품이 보존된 집기 위치에 없습니다.";return false;}
                var tcp=new Pose(Gripper.RobotFrame.InverseTransformPoint(Gripper.Tcp.position),Quaternion.Inverse(Gripper.RobotFrame.rotation)*Gripper.Tcp.rotation);
                if(!Gripper.TryCheckPlannedGrip(Item,tcp,out error))return false;
                return FactoryProcessController.Preview(Gripper,Item,new[]{pick,drop},out error);
            }
            if(!Gripper.TryCheckRecoveryRelease(Item,out error))return false;
            if(!SameStation(drop,actual)){error="보유한 원래 상품이 실제 놓기 위치/방향에 도착하지 않았습니다.";return false;}
            var retreat=drop;retreat.position+=Vector3.up*.05f;
            return FactoryProcessController.PreviewStation(Gripper,Item,retreat,out error);
        }
        public bool CanResumeRetreat(Pose currentDrop,out string error)
        {
            error=null;
            if((Step!=7 && Step!=8) || Gripper==null || !Gripper.IsStopped || Gripper.HeldItem!=null || Item==null || !Item.IsReady || Item.Owner!=null)
            {error="원래 상품을 놓고 빈 집게로 정지한 퇴피/완료 단계가 필요합니다.";return false;}
            if(!SameStation(drop,currentDrop) || !SameStation(drop,new Pose(Item.Body.position,Item.Body.rotation)))
            {error="놓은 상품 또는 현재 놓기 기준점이 보존된 놓기 포즈와 다릅니다.";return false;}
            var retreat=drop;retreat.position+=Vector3.up*.05f;
            if(!FactoryProcessController.PreviewStation(Gripper,Item,retreat,out error))return false;
            if(Step==8)
            {
                var goal=WorkPose(Gripper,Item,retreat);
                if(Vector3.Distance(Gripper.Tcp.position,Gripper.RobotFrame.TransformPoint(goal.position))>RobotGripper.PositionToleranceMetres ||
                    RobotGripper.RotationError(Gripper.Tcp.rotation,Gripper.RobotFrame.rotation*goal.rotation)>RobotGripper.RotationToleranceDegrees)
                {error="퇴피 완료 단계의 실제 TCP 도착이 확인되지 않습니다.";return false;}
            }
            return true;
        }
        public bool Advance(FactoryProcessController owner,out string error)
        {
            error=null;
            if(Gripper==null || !Gripper.IsReady || Item==null || !Item.IsReady){error="로봇/원래 상품의 활성 상태를 확인하세요.";return false;}
            if(Step==8)return true;
            if(Step==2 || Step==6)
            {if(owner.IssueGrip(this,Step==6,out error))Step++;return false;}
            var station=Step<4?pick:drop;if(Step!=1 && Step!=5)station.position+=Vector3.up*.05f;
            var goal=WorkPose(Gripper,Item,station);
            if(!issued){if(owner.IssueMove(this,goal,out error))issued=true;return false;}
            if(!Gripper.IsStopped)return false;
            if(Vector3.Distance(Gripper.Tcp.position,Gripper.RobotFrame.TransformPoint(goal.position))>RobotGripper.PositionToleranceMetres ||
                RobotGripper.RotationError(Gripper.Tcp.rotation,Gripper.RobotFrame.rotation*goal.rotation)>RobotGripper.RotationToleranceDegrees)
            {error="로봇이 이번 TCP 목표 도착 전에 중단됐습니다.";return false;}
            issued=false;Step++;return false;
        }
        internal static Pose WorkPose(RobotGripper g,GrippableItem item,Pose station)
        {
            var point=item.GetGripPoint(g.Scara!=null?RobotWaypointSet.RobotType.Scara:RobotWaypointSet.RobotType.Fanuc);
            var offset=item.transform.InverseTransformPoint(point.position);
            var rotation=station.rotation*(Quaternion.Inverse(item.transform.rotation)*point.rotation)*Quaternion.Inverse(Quaternion.Inverse(g.Tcp.rotation)*g.Contact.rotation);
            var position=station.position+station.rotation*offset-rotation*g.Tcp.InverseTransformPoint(g.Contact.position);
            return new Pose(g.RobotFrame.InverseTransformPoint(position),Quaternion.Inverse(g.RobotFrame.rotation)*rotation);
        }
    }
}
