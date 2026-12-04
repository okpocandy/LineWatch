using System.Linq;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace LineWatch
{
    public sealed partial class FactoryPreparationHud
    {
        private Label trainingStatus,trainingRecord,maintenanceReading;
        private VisualElement trainingActions,trainingHistoryPanel;
        private Slider sensorAlignment;
        private ProgressBar maintenanceMeter;
        private Button inspectEquipment;
        private readonly Dictionary<FactoryProcessController.MaintenanceAction,Button> maintenanceButtons=new Dictionary<FactoryProcessController.MaintenanceAction,Button>();
        private int observedTraining;
        private void BindTrainingUi(VisualElement host)
        {
            trainingStatus=Text(host,"factory-monitor-row", "");trainingStatus.name="training-status";
            trainingActions=Panel(host,"factory-recovery");trainingActions.name="training-actions";
            inspectEquipment=ActionButton(trainingActions,"inspect-equipment","선택 설비 진단",()=>
            {bool ok=controller.TryInspectEquipment(observedTraining,selectedEquipment,out _,out var error);ShowResult(ok,"설비 진단",error);});
            maintenanceReading=Text(trainingActions,"factory-monitor-row", "");maintenanceReading.name="maintenance-reading";
            maintenanceMeter=new ProgressBar{lowValue=0,highValue=100,name="maintenance-meter"};trainingActions.Add(maintenanceMeter);
            sensorAlignment=new Slider("광축 조정",0,100){name="sensor-alignment",showInputField=true};
            sensorAlignment.RegisterValueChangedCallback(e=>{bool ok=controller.TryAdjustSensorAlignment(observedTraining,selectedEquipment,e.newValue/100,out var error);ShowResult(ok,"광축 조정",error);});trainingActions.Add(sensorAlignment);
            maintenanceButtons.Clear();
            foreach(var action in System.Enum.GetValues(typeof(FactoryProcessController.MaintenanceAction)).Cast<FactoryProcessController.MaintenanceAction>())
            {var captured=action;maintenanceButtons[action]=ActionButton(trainingActions,"repair-"+action,FactoryProcessController.MaintenanceActionName(action),()=>
                {bool ok=controller.TryMaintenanceAction(observedTraining,selectedEquipment,captured,out var error);ShowResult(ok,FactoryProcessController.MaintenanceActionName(captured),error);});}
            var history=new Foldout{text="이 설비의 최근 점검·보전 이력",value=false,name="training-history-panel"};history.AddToClassList("factory-foldout");host.Add(history);trainingHistoryPanel=history;
            trainingRecord=Text(history,"factory-recovery-record", "");trainingRecord.name="training-record";
        }
        private void RefreshTraining()
        {
            if(inspectEquipment==null)return;var incident=controller.CurrentTraining;int number=incident?.Number??0;
            observedTraining=number;
            bool target=SelectedFault && incident!=null && selectedEquipment==incident.EquipmentId;
            trainingStatus.text=!SelectedFault?"선택 설비의 상태를 감시합니다. 왼쪽에서 다른 설비를 선택할 수 있습니다.":!target?"상품·보유·작업점 확인 후 아래 복구 준비 상태를 확인하세요.":!incident.CausePresent?"복귀 시험 통과 · 조치 사유를 기록하고 명시 해제한 뒤 별도로 재개하세요.":
                !incident.DiagnosisCompleted?"다음: 선택 설비 진단 버튼을 누르세요.":NextMaintenanceStep(incident);
            trainingActions.style.display=target && incident.CausePresent?DisplayStyle.Flex:DisplayStyle.None;
            inspectEquipment.SetEnabled(target && incident.CausePresent);
            bool diagnosed=target && incident.DiagnosisCompleted && controller.LastInspectionEquipment==selectedEquipment;
            maintenanceReading.text=diagnosed?selectedEquipment+" · "+controller.MaintenanceReading():"설비 진단 대기";
            maintenanceMeter.style.display=diagnosed?DisplayStyle.Flex:DisplayStyle.None;
            if(diagnosed)
            {
                maintenanceMeter.value=incident.Kind==FactoryProcessController.TrainingIncidentKind.PhotoeyeObstructed?incident.SensorSignal:incident.Kind==FactoryProcessController.TrainingIncidentKind.ServoTemperature?incident.Temperature:incident.JamPresent?100:0;
                maintenanceMeter.title=incident.Kind==FactoryProcessController.TrainingIncidentKind.PhotoeyeObstructed?"수신 신호 %":incident.Kind==FactoryProcessController.TrainingIncidentKind.ServoTemperature?"서보 온도 °C":"걸림 상태";
                sensorAlignment.SetValueWithoutNotify(incident.SensorAlignment*100);
            }
            sensorAlignment.style.display=diagnosed && incident.Kind==FactoryProcessController.TrainingIncidentKind.PhotoeyeObstructed?DisplayStyle.Flex:DisplayStyle.None;
            foreach(var pair in maintenanceButtons)
            {
                bool relevant=diagnosed && (pair.Key==FactoryProcessController.MaintenanceAction.TestEquipment ||
                    incident.Kind==FactoryProcessController.TrainingIncidentKind.PhotoeyeObstructed && pair.Key==FactoryProcessController.MaintenanceAction.CleanLens ||
                    incident.Kind==FactoryProcessController.TrainingIncidentKind.ServoTemperature && pair.Key==FactoryProcessController.MaintenanceAction.EnableCooling ||
                    incident.Kind==FactoryProcessController.TrainingIncidentKind.OutfeedBlocked && pair.Key!=FactoryProcessController.MaintenanceAction.CleanLens && pair.Key!=FactoryProcessController.MaintenanceAction.EnableCooling);
                pair.Value.style.display=relevant?DisplayStyle.Flex:DisplayStyle.None;
                bool ready=controller.CanMaintenanceAction(number,selectedEquipment,pair.Key,out var error);Availability(pair.Value,ready,error);
            }
            var last=controller.TrainingHistory.LastOrDefault(h=>h.EquipmentId==selectedEquipment);trainingHistoryPanel.style.display=last!=null?DisplayStyle.Flex:DisplayStyle.None;
            trainingRecord.text=last==null?"":last.EquipmentId+" · "+last.Title+"\n점검/수리 "+last.Repairs.Count+"회\n"+string.Join("\n",last.Repairs.Reverse().Take(6))+
                (last.ResolvedUtc.HasValue?"\n명시 해제 "+LocalTime(last.ResolvedUtc.Value)+" · "+last.RecoveryReason:"");
        }
        private static string NextMaintenanceStep(FactoryProcessController.FactoryTrainingIncident i)
        {
            if(i.Kind==FactoryProcessController.TrainingIncidentKind.PhotoeyeObstructed)
                return i.Contamination>.05f?"다음: 렌즈 세척을 수행하세요.":i.SensorSignal<80?"다음: 광축을 조정해 수신 신호를 80% 이상으로 만드세요.":"다음: 복귀 시험을 수행하세요.";
            if(i.Kind==FactoryProcessController.TrainingIncidentKind.ServoTemperature)
                return !i.CoolingOn?"다음: 냉각 팬을 가동하세요.":i.Temperature>60?"냉각 중 · 서보 온도가 60°C 이하가 되면 복귀 시험을 수행하세요.":"다음: 복귀 시험을 수행하세요.";
            return !i.DriveIsolated?"다음: 분기 구동을 차단하세요.":!i.GuideOpen && i.JamPresent?"다음: 가이드를 개방하세요.":i.JamPresent?"다음: 걸림을 제거하세요.":i.GuideOpen?"다음: 가이드를 닫으세요.":"다음: 복귀 시험을 수행하세요.";
        }
    }
}
