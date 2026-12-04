using System;
using System.IO;
using System.Collections;
using System.Reflection;
using System.Threading.Tasks;
using LineWatch;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.UIElements;

public static class VerifyEquipmentCondition
{
    public static async Task<object> Run()
    {
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var h=c.GetComponent<FactoryPreparationHud>();
        var t=c.GetComponent<CellProductTracker>();var root=h.GetComponent<UIDocument>().rootVisualElement;
        Require(root.Q<Label>("equipment-condition")!=null,"Always-visible condition label missing.");
        var reason=root.Q<TextField>("recovery-reason");var reasonInput=reason.Q(className:"unity-base-text-field__input");
        Require(reason.multiline && reason.focusable && !string.IsNullOrEmpty(reason.textEdition.placeholder) && reason.resolvedStyle.minHeight.value>=92 && reasonInput.resolvedStyle.minHeight.value>=64,"Recovery input is clipped or lacks guidance.");
        Require(root.Query(className:"factory-condition-card").ToList().Count==3 && root.Q("condition-plot")!=null,"Numeric cards/chart missing.");
        Require(c.TryGetEquipmentCondition("MAIN",out var healthySensor) && healthySensor.Signal>=98 && !healthySensor.HasIncident,"Healthy numeric snapshot invalid.");
        Require(c.TryGetEquipmentCondition("S01",out var healthyServo) && healthyServo.Temperature==38 && !healthyServo.CoolingOn,"Servo numeric snapshot invalid.");
        Require(c.TryGetEquipmentCondition("BRANCH-A",out var healthyBranch) && !healthyBranch.JamPresent && !healthyBranch.GuideOpen && !healthyBranch.DriveIsolated,"Branch numeric snapshot invalid.");
        Require(c.EquipmentConditionReading("MAIN").Contains("98%") && c.EquipmentConditionReading("S01").Contains("38.0°C") && c.EquipmentConditionReading("BRANCH-A").Contains("통로 확보"),"Healthy condition values missing.");
        int inspections=c.InspectionCount;Require(c.TryExecute(CellRunCommand.Start,out var error),error);
        Require(c.TryTriggerTrainingIncident(FactoryProcessController.TrainingIncidentKind.PhotoeyeObstructed,"MAIN",out error),error);
        string sensorFault=c.EquipmentConditionReading("MAIN");
        Require(sensorFault.Contains("70%") && sensorFault.Contains("9%") && !c.CurrentTraining.DiagnosisCompleted && c.InspectionCount==inspections,"Condition read diagnosed or hid live fault values.");
        Inspect();Act(FactoryProcessController.MaintenanceAction.CleanLens);
        Require(c.TryAdjustSensorAlignment(c.CurrentTraining.Number,"MAIN",.7f,out error),error);
        Act(FactoryProcessController.MaintenanceAction.TestEquipment);Acknowledge();
        string sensorRepaired=c.EquipmentConditionReading("MAIN");Require(sensorRepaired.Contains("98%") && sensorRepaired.Contains("최근 보전값"),"Repaired readings did not survive acknowledgement.");
        Require(c.TryTriggerTrainingIncident(FactoryProcessController.TrainingIncidentKind.ServoTemperature,"S01",out error),error);
        string servoFault=c.EquipmentConditionReading("S01");Require(servoFault.Contains("94.0°C") && !c.CurrentTraining.DiagnosisCompleted,"Servo live values missing.");
        Inspect();Act(FactoryProcessController.MaintenanceAction.EnableCooling);
        var started=DateTime.UtcNow;
        while(c.CurrentTraining.Temperature>60){Require((DateTime.UtcNow-started).TotalSeconds<8,"Cooling timeout.");await Task.Delay(20);}
        Require(reason.enabledInHierarchy && !reason.isReadOnly,"Fault recovery input is not editable.");
        float cooled=c.CurrentTraining.Temperature;
        Require(c.EquipmentConditionReading("S01").Contains(cooled.ToString("F1")+"°C"),"Temperature monitor did not follow cooling.");
        Act(FactoryProcessController.MaintenanceAction.TestEquipment);Acknowledge();
        Require(c.EquipmentConditionReading("S01").Contains("최근 보전값"),"Servo repair value lost.");
        Require(c.TryTriggerTrainingIncident(FactoryProcessController.TrainingIncidentKind.OutfeedBlocked,"BRANCH-A",out error),error);
        string jamFault=c.EquipmentConditionReading("BRANCH-A");Require(jamFault.Contains("걸림 감지"),"Jam live condition missing.");
        Inspect();Act(FactoryProcessController.MaintenanceAction.IsolateDrive);Act(FactoryProcessController.MaintenanceAction.OpenGuide);
        Require(c.EquipmentConditionReading("BRANCH-A").Contains("가이드 열림"),"Guide state not shown.");
        Act(FactoryProcessController.MaintenanceAction.RemoveJam);Act(FactoryProcessController.MaintenanceAction.CloseGuide);Act(FactoryProcessController.MaintenanceAction.TestEquipment);Acknowledge();
        Require(c.EquipmentConditionReading("BRANCH-A").Contains("통로 확보") && c.EquipmentConditionReading("BRANCH-B").Contains("정상 기준값"),"Jam repair affected another equipment reading.");
        Require(c.TryExecute(CellRunCommand.Stop,out error),error);
        Require(t.Count==18 && t.FactoryUncertainCount==0,"Monitoring changed retained stock.");
        var histories=(IDictionary)typeof(FactoryPreparationHud).GetField("conditionHistory",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(h);
        var samples=(IList)histories["S01"];Require(histories.Count==9 && samples.Count>=3 && samples.Count<=61,"Chart sampling missing or unbounded.");
        float low=120,high=0;
        foreach(var sample in samples){var values=(float[])sample.GetType().GetField("Values").GetValue(sample);low=Mathf.Min(low,values[0]);high=Mathf.Max(high,values[0]);}
        Require(high-low>20,"Chart history did not retain cooling change.");
        var report=new {passed=true,
            sensorFault,sensorRepaired,servoFault,cooled,jamFault,threeConditionTransitionsOnce=true,conditionReadDoesNotDiagnose=true,repairedValuesRetained=true,
            registered=t.Count,uncertain=t.FactoryUncertainCount,charts=new{equipment=histories.Count,samples=samples.Count,temperatureLow=low,temperatureHigh=high},
            input=new{fieldMinimum=reason.resolvedStyle.minHeight.value,inputMinimum=reasonInput.resolvedStyle.minHeight.value,placeholder=reason.textEdition.placeholder,editableDuringFault=true},uiInputInjected=false,userPopupInteractionTested=false};
        File.WriteAllText("Logs/SingleProcess/condition-chart-verification.json",JsonConvert.SerializeObject(report,Formatting.Indented));
        return new {report.passed,report.threeConditionTransitionsOnce,report.registered,report.uncertain,report.charts,report.input,report.uiInputInjected};
        void Inspect(){Require(c.TryInspectEquipment(c.CurrentTraining.Number,c.CurrentTraining.EquipmentId,out _,out error),error);}
        void Act(FactoryProcessController.MaintenanceAction action){Require(c.TryMaintenanceAction(c.CurrentTraining.Number,c.CurrentTraining.EquipmentId,action,out error),error);}
        void Acknowledge(){Require(c.TryAcknowledgeFault("상시 상태값과 복귀 시험 확인",out error),error);Require(c.State==CellRunState.Paused,"Auto resume after acknowledgement.");Require(c.TryExecute(CellRunCommand.Resume,out error),error);}
    }
    private static void Require(bool condition,string error){if(!condition)throw new InvalidOperationException(error);}
}
