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
