using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LineWatch;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.UIElements;

public static class VerifyFactoryEquipment
{
    public static async Task<object> Run()
    {
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();
        var h=c.GetComponent<FactoryPreparationHud>();var t=c.GetComponent<CellProductTracker>();
        var root=h.GetComponent<UIDocument>().rootVisualElement;var camera=Camera.main;
        Require(c.State==CellRunState.Stopped,"Start from prepared stopped Play.");
        var selector=root.Q<DropdownField>("camera-selection");
        Require(selector.choices.Count==14 && root.Query<Button>(className:"factory-equipment-row").ToList().Count==13,"Equipment/camera choices missing.");
        var initialWindow=root.Q("equipment-window").resolvedStyle.display;
        string initialSelection=selector.value;
        Require(root.Q("training-actions").GetFirstAncestorOfType<ScrollView>()==root.Q<ScrollView>("equipment-window") && root.Q("material-recovery").GetFirstAncestorOfType<ScrollView>()==root.Q<ScrollView>("equipment-window"),"Repair controls are outside equipment window.");
        var shots=Enumerable.Range(0,14).Select(view=>
        {
            Require(h.TryGetCameraShot(view,camera.aspect,out var p,out var r,out var s),"Missing camera shot.");
            Require(s>0 && !float.IsNaN(s) && !float.IsInfinity(s) && p.sqrMagnitude<10000,"Invalid camera frame.");
            return new {view,label=selector.choices[view],position=new[]{p.x,p.y,p.z},size=s,rotation=new[]{r.eulerAngles.x,r.eulerAngles.y,r.eulerAngles.z}};
        }).ToArray();
        Require(shots.Select(s=>string.Join(",",s.position)).Distinct().Count()==14,"Camera focus points are duplicated.");
        Require(h.TryGetCameraShot(0,camera.aspect,out var overviewPosition,out var overviewRotation,out var overviewSize),"Missing overview.");
        var layout=c.GetComponent<FactoryProcessLayout>();
        var stations=layout.SupplySlots.Concat(new[]{layout.ReceivingGate,layout.MainEntry,layout.ClassifierPickup}).Concat(layout.Branches.SelectMany(b=>b.StorageSlots.Concat(b.ConveyorPoints).Concat(new[]{b.ShippingExit})));
        foreach(var station in stations){var v=Quaternion.Inverse(overviewRotation)*(station.position-overviewPosition);Require(Mathf.Abs(v.x)<overviewSize*camera.aspect && Mathf.Abs(v.y)<overviewSize,"Overview cuts an operation point: "+station.name);}
        Require(c.TryExecute(CellRunCommand.Start,out var error),error);await Task.Delay(650);
        Require(c.State==CellRunState.Running && t.Count==18,"Normal start did not register stock.");
        ScreenCapture.CaptureScreenshot("Logs/SingleProcess/equipment-running.png");
        Require(c.TryTriggerTrainingIncident(FactoryProcessController.TrainingIncidentKind.PhotoeyeObstructed,"MAIN",out error),error);
        await Task.Delay(200);
        Require(root.Q<Button>("equipment-MAIN").ClassListContains("status-fault") && root.Q<Button>("equipment-S01").ClassListContains("status-wait"),"Fault target/interlock indicator missing.");
        Require(root.Q("equipment-window").resolvedStyle.display==initialWindow && selector.value==initialSelection,"Fault unexpectedly changed the selected view/window.");
        int number=c.CurrentTraining.Number;
        Require(c.TryInspectEquipment(number,"MAIN",out _,out error),error);
        Require(c.TryMaintenanceAction(number,"MAIN",FactoryProcessController.MaintenanceAction.CleanLens,out error),error);
        Require(c.TryAdjustSensorAlignment(number,"MAIN",.7f,out error),error);
        Require(c.TryMaintenanceAction(number,"MAIN",FactoryProcessController.MaintenanceAction.TestEquipment,out error),error);
        Require(c.TryAcknowledgeFault("센서 세척·광축 조정·복귀 시험 후 보존 상태 확인",out error),error);
        Require(c.State==CellRunState.Paused,"Acknowledgement must keep separate resume.");
        Require(c.TryExecute(CellRunCommand.Resume,out error),error);await Task.Delay(450);
        Require(c.State==CellRunState.Running && t.FactoryUncertainCount==0 && t.Count==18,"Resume did not preserve current stock.");
        Require(c.TryExecute(CellRunCommand.Stop,out error),error);
        var report=new {passed=true,cameraChoices=14,equipmentRows=13,shots,overviewAllOperationPointsVisible=true,repairControlsInEquipmentWindow=true,
            normalStartSensorRepairResumeStopOnce=true,registered=t.Count,uncertain=t.FactoryUncertainCount,uiInputInjected=false,popupUserOpeningTested=false,cameraSelectionClickTested=false};
        File.WriteAllText("Logs/SingleProcess/equipment-verification.json",JsonConvert.SerializeObject(report,Formatting.Indented));
        return new {report.passed,report.cameraChoices,report.equipmentRows,report.registered,report.uncertain,report.uiInputInjected};
    }
    private static void Require(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
}
