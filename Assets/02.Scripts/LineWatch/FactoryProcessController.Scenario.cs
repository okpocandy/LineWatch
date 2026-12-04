using System.Linq;
namespace LineWatch
{
    public sealed partial class FactoryProcessController
    {
        public bool CanResetScenario(string reason,out string error)
            =>CanResetScenario(tracker!=null?tracker.ScenarioNumber:0,reason,out error);

        public bool CanResetScenario(int expectedScenario,string reason,out string error)
        {
            error=null;
            if(tracker==null || expectedScenario!=tracker.ScenarioNumber)
            {error="시나리오가 바뀌었습니다. 새 사유로 대상을 다시 확인하세요.";return false;}
            if(string.IsNullOrWhiteSpace(reason)){error="시나리오 초기화 사유가 필요합니다.";return false;}
#if UNITY_EDITOR
            if(UnityEditor.EditorApplication.isPaused){error="에디터 일시정지를 해제하세요.";return false;}
#endif
            if(!MaterialReady(false,out error,false))return false;
            var grippers=new[]{layout.SupplyRobot.GetComponent<RobotGripper>(),layout.Classifier.GetComponent<RobotGripper>()}
                .Concat(layout.Branches.Select(b=>b.Robot.GetComponent<RobotGripper>()));
            if(grippers.Any(g=>!ReferenceEquals(g.HeldItem,null)))
            {error="5대 집게의 실제 보유가 비어 있어야 합니다. 초기화로 보유를 해제하지 않습니다.";return false;}
            return tracker.CanResetFactoryScenario(out error);
        }

        public bool TryResetScenario(string reason,out string error)
            =>TryResetScenario(tracker!=null?tracker.ScenarioNumber:0,reason,out error);

        public bool TryResetScenario(int expectedScenario,string reason,out string error)
        {
            if(!CanResetScenario(expectedScenario,reason,out error))return false;
            tracker.ResetScenarioFromCell(reason.Trim());
            // Products, ownership, robot poses and all receipts remain unchanged.
            plannedCount=tracker.Count;completed=false;
            SupplyWaitReason=null;ClassifierWaitReason=null;
            MainBackpressureSeconds=0;DestinationBackpressureSeconds=0;
            ScenarioRunningSeconds=0;RecordFactoryEvent("시나리오 종료",reason.Trim(),expectedScenario);
            NotifyOperatorCommand();return true;
        }
    }
}
