using System;
using UnityEngine.UIElements;

namespace LineWatch
{
    public sealed partial class FactoryPreparationHud
    {
        private readonly Button[] equipmentRows=new Button[13];
        private ScrollView equipmentWindow;
        private VisualElement maintenanceHost;
        private Label equipmentTitle,equipmentStatus,equipmentResult;
        private Button equipmentResume,openAlarmEquipment;
        private string selectedEquipment;

        private void BuildEquipmentWindow()
        {
            selectedEquipment=null;boundRoot.RemoveFromClassList("equipment-window-open");
            equipmentWindow=ScrollPanel(boundRoot,"factory-equipment-window","equipment-window");
            equipmentWindow.style.display=DisplayStyle.None;
            var header=Panel(equipmentWindow,"factory-section-row");
            Text(header,"factory-eyebrow","EQUIPMENT / 상태·점검·수리");
            ActionButton(header,"close-equipment","닫기",()=>
            {selectedEquipment=null;equipmentWindow.style.display=DisplayStyle.None;boundRoot.RemoveFromClassList("equipment-window-open");RefreshEquipment();});
            equipmentTitle=Text(equipmentWindow,"factory-section-title","");equipmentTitle.name="equipment-title";
            equipmentStatus=Text(equipmentWindow,"factory-alarm-detail","");equipmentStatus.name="equipment-status";
            maintenanceHost=Panel(equipmentWindow,"factory-maintenance-host");
            recoveryHost=Panel(equipmentWindow,"factory-recovery-host");
            equipmentResume=ActionButton(equipmentWindow,"equipment-resume","운전 재개",()=>
            {bool ok=controller.TryExecute(CellRunCommand.Resume,out var error);ShowResult(ok,"운전 재개",error);});
            equipmentResult=Text(equipmentWindow,"factory-result","");equipmentResult.name="equipment-result";
            BuildConditionDashboard(equipmentWindow);
        }
        private void OpenEquipment(string id)
        {
            int index=Array.IndexOf(EquipmentIds,id);if(index<0)return;
            selectedEquipment=id;equipmentWindow.style.display=DisplayStyle.Flex;
            boundRoot.AddToClassList("equipment-window-open");equipmentResult.text="";
            SetCameraView(index+1);Refresh();
        }
        private string FaultEquipment()
        {
            var id=controller.ActiveAlarm?.EquipmentId;
            if(string.IsNullOrEmpty(id) || id=="PROCESS")return "MAIN";
            foreach(var robot in RobotIds)if(id.StartsWith(robot,StringComparison.Ordinal))return robot;
            return Array.IndexOf(EquipmentIds,id)>=0?id:"MAIN";
        }
        private bool SelectedFault=>controller.IsFaulted && selectedEquipment==FaultEquipment();
        private string EquipmentDetail(string id)
        {
            if(Array.IndexOf(RobotIds,id)>=0)return controller.RobotStatus(id)+" · 실제 보유 "+(controller.RobotHeldProductId(id)??"없음");
            if(id=="RECEIVING")return "입고 대기 "+tracker.WaitingSnapshot().Count+"개 · 실제 매거진 도착 후 FIFO 등록";
            if(id=="MAIN")return "주 레일 "+tracker.FactoryMainCount+" / "+CellProductTracker.FactoryMainCapacity+" · "+(controller.ClassifierWaitReason??controller.SupplyWaitReason??"이송 감시 중");
            var destination=(ProductDestination)(id[id.Length-1]-'A');
            return id.StartsWith("BRANCH")?"분기 레일 "+tracker.FactoryBranchSnapshot(destination).Length+" / "+CellProductTracker.FactoryBranchCapacity:
                "적재 슬롯 점유 "+tracker.FactoryClaimedSlots(destination)+" · 실제 출하 도착 후 슬롯 반환";
        }
        private void RefreshEquipment()
        {
            SampleConditions();
            for(int i=0;i<EquipmentIds.Length;i++)
            {
                if(equipmentRows[i]==null)continue;string id=EquipmentIds[i];
                bool affected=controller.IsFaulted && id==FaultEquipment();
                string status=affected?"고장 · 점검 필요":controller.IsFaulted?"인터록 대기":controller.State==CellRunState.Running?"운전 감시 중":"대기 / 정지";
                equipmentRows[i].text=(affected?"▲ ":controller.IsFaulted?"◆ ":"● ")+EquipmentLabels[i]+"\n"+status;
                equipmentRows[i].EnableInClassList("status-fault",affected);
                equipmentRows[i].EnableInClassList("status-running",!controller.IsFaulted && controller.State==CellRunState.Running);
                equipmentRows[i].EnableInClassList("status-wait",!affected && (controller.IsFaulted || controller.State!=CellRunState.Running));
                equipmentRows[i].EnableInClassList("equipment-selected",selectedEquipment==id);
            }
            openAlarmEquipment?.SetEnabled(controller.IsFaulted);
            if(selectedEquipment==null)return;
            equipmentTitle.text=EquipmentLabels[Array.IndexOf(EquipmentIds,selectedEquipment)];
            var alarm=controller.ActiveAlarm;
            equipmentStatus.text=(SelectedFault?"▲ 고장 · "+alarm?.Reason+"\n발생 "+(alarm!=null?LocalTime(alarm.OccurredUtc):"-"):
                controller.IsFaulted?"◆ 다른 설비 고장으로 인터록 대기":"● 현재 고장 없음")+"\n"+EquipmentDetail(selectedEquipment);
            equipmentStatus.EnableInClassList("status-fault",SelectedFault);
            RefreshConditionDashboard();
            equipmentResume.style.display=!controller.IsFaulted && controller.State==CellRunState.Paused?DisplayStyle.Flex:DisplayStyle.None;
            bool ready=controller.CanExecute(CellRunCommand.Resume,out var error);Availability(equipmentResume,ready,error);
        }
    }
}
