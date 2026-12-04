using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using LineWatch;
using Newtonsoft.Json;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class VerifyFactoryMaintenance
{
    private const BindingFlags Private=BindingFlags.Instance|BindingFlags.NonPublic;
    public static object Prepare()
    {
        var scene=UnityEngine.SceneManagement.SceneManager.GetActiveScene();Require(!EditorApplication.isPlaying && !scene.isDirty,"Clean stopped main scene required.");var c=Controller();var l=c.GetComponent<FactoryProcessLayout>();
        var f=new SerializedObject(c);Require(l.InitialStock.Count==18 && l.SupplySlots.Count==18 && f.FindProperty("runOnPlay").boolValue && f.FindProperty("trainingEnabled").boolValue && c.GetComponent<FactoryMaterialDemo>().ContinuousOperation,"New defaults required.");
        f.FindProperty("runOnPlay").boolValue=false;f.ApplyModifiedPropertiesWithoutUndo();return new {prepared=true,stock=18};
    }
    public static async Task<object> Run()
    {
        var c=Controller();var t=c.GetComponent<CellProductTracker>();var l=c.GetComponent<FactoryProcessLayout>();var demo=c.GetComponent<FactoryMaterialDemo>();var results=new List<object>();var intervals=new List<double>();
        Require(EditorApplication.isPlaying && !c.Started && t.Count==0,"Fresh Play required.");
        double Deadline()=>(double)c.GetType().GetField("trainingDeadline",Private).GetValue(c);
        intervals.Add(Deadline());Require(intervals[0]>=30 && intervals[0]<=120,"Initial random interval invalid.");Require(c.TryExecute(CellRunCommand.Start,out var error),error);
        await Until(()=>c.RobotStep==4 && c.RobotHeldProductId("S01")!=null);Require(c.TryExecute(CellRunCommand.Pause,out error),error);
        c.GetType().GetField("trainingElapsed",Private).SetValue(c,Deadline()-.000001);double remaining=c.TrainingSecondsToNext;await Task.Delay(150);
        Require(c.TrainingSecondsToNext==remaining && c.CurrentTraining==null,"Pause advanced random interval.");Require(c.TryExecute(CellRunCommand.Resume,out error),error);
        await Until(()=>c.IsFaulted,true);var firstKind=c.CurrentTraining.Kind;await Repair();
        // New repair branches are each exercised once in this same production run.
        foreach(var kind in Enum.GetValues(typeof(FactoryProcessController.TrainingIncidentKind)).Cast<FactoryProcessController.TrainingIncidentKind>().Where(k=>k!=firstKind))
        {
            await Task.Delay(200);string equipment=kind==FactoryProcessController.TrainingIncidentKind.PhotoeyeObstructed?"MAIN":kind==FactoryProcessController.TrainingIncidentKind.OutfeedBlocked?"BRANCH-B":"F01";
            Require(c.TryTriggerTrainingIncident(kind,equipment,out error),error);await Repair();
        }
        // Remaining transport verification does not wait for unrelated additional random faults.
        var settings=new SerializedObject(c);settings.FindProperty("trainingEnabled").boolValue=false;settings.ApplyModifiedPropertiesWithoutUndo();
        int peakMain=0,peakBranches=0;
        await Until(()=>{peakMain=Math.Max(peakMain,t.FactoryMainCount);peakBranches=Math.Max(peakBranches,Enum.GetValues(typeof(ProductDestination)).Cast<ProductDestination>().Sum(d=>t.FactoryBranchSnapshot(d).Length));return t.Count>=36;},false,180);
        Require(t.FactoryCompletedCount==18 && t.FactoryShippedCount==18 && t.FactoryReceivingCount==18 && t.WaitingSnapshot().Count==0,"First batch shipping/real inbound admission failed.");
        await Until(()=>t.FactoryReceivingCount==0,false,25);Require(c.TryExecute(CellRunCommand.Stop,out error),error);await Task.Delay(120);
        int count=t.Count;var records=t.Snapshot().ToArray();var waiting=t.WaitingSnapshot().ToArray();var joints=Joints();await Task.Delay(200);
        Require(t.Count==count && t.Snapshot().SequenceEqual(records) && t.WaitingSnapshot().SequenceEqual(waiting) && Joints().SequenceEqual(joints) && !demo.IsAutomatic,"Stop did not freeze products/automatic generation.");
        Require(t.Count==36 && t.FactoryCompletedCount==18 && t.FactoryShippedCount==18 && t.FactoryResidentCount==18 && t.FactoryUncertainCount==0 && t.FactoryLostCount==0 &&
            t.FactoryCompletedLostCount==0 && c.TrainingHistory.Count==3 && c.TrainingHistory.All(i=>i.TestPassed && i.ResolvedUtc.HasValue && i.Repairs.Count>=3),"Final conservation/repair audit failed.");
        foreach(var output in new[]{ProductLocation.OutputA,ProductLocation.OutputB,ProductLocation.OutputC})Require(t.FactoryTransfers.Count(r=>r.Location==output)==6,"Completion repeated or missing.");
        var report=new {passed=true,randomRangeSeconds=new[]{30,120},sampledIntervals=intervals,automaticBoundarySeeded=true,fullWallIntervalWaitRun=false,repairBranches=results,
            initialStock=18,registered=36,completed=18,shipped=18,resident=18,uncertain=0,lost=0,receivingAdmittedOnlyOnArrival=true,stoppedGenerationFrozen=true,
            mainCapacity=CellProductTracker.FactoryMainCapacity,branchCapacity=CellProductTracker.FactoryBranchCapacity,pitch=CellProductTracker.FactoryPitchMetres,peakMain,peakBranches,
            oneIntegratedFlow=true,uiInputInjected=false};Directory.CreateDirectory("Logs/SingleProcess");File.WriteAllText("Logs/SingleProcess/maintenance-verification.json",JsonConvert.SerializeObject(report,Formatting.Indented));return report;

        async Task Repair()
        {
            await Task.Delay(150);var i=c.CurrentTraining;Require(i!=null && i.CausePresent && !i.DiagnosisCompleted,"Unexpected cause state.");
            var before=t.Snapshot().ToArray();var fifo=t.WaitingSnapshot().ToArray();var main=t.FactoryMainSnapshot();var slots=before.Select(r=>t.FactoryStorageSlot(r.Id)).ToArray();var joint=Joints();int jobs=c.ActiveJobCount;double clock=c.TotalRunningSeconds;
            var bodies=before.Select(r=>{t.TryGetItem(r.Id,out var item);return item;}).ToArray();var poses=bodies.Select(b=>new Pose(b.Body.position,b.Body.rotation)).ToArray();var owners=bodies.Select(b=>b.Owner).ToArray();
            Require(!c.TryApplyTrainingRemedy(i.Number,"사유만 입력",out _),"Generic remedy bypassed repair.");Require(!c.CanAcknowledgeFault(out _),"Unrepaired cause acknowledged.");
            Require(c.TryInspectEquipment(i.Number,i.EquipmentId,out var reading,out error),error);Require(i.DiagnosisCompleted && !string.IsNullOrWhiteSpace(reading),"Inspection did not expose diagnostic readings.");
            void Act(FactoryProcessController.MaintenanceAction action){Require(c.TryMaintenanceAction(i.Number,i.EquipmentId,action,out error),error);}
            if(i.Kind==FactoryProcessController.TrainingIncidentKind.PhotoeyeObstructed)
            {
                Require(!c.CanMaintenanceAction(i.Number,i.EquipmentId,FactoryProcessController.MaintenanceAction.TestEquipment,out _),"Low-signal sensor passed test.");
                Act(FactoryProcessController.MaintenanceAction.CleanLens);Require(c.TryAdjustSensorAlignment(i.Number,i.EquipmentId,.7f,out error),error);Require(i.SensorSignal>=80,"Alignment did not restore signal.");
            }
            else if(i.Kind==FactoryProcessController.TrainingIncidentKind.OutfeedBlocked)
            {
                Require(!c.CanMaintenanceAction(i.Number,i.EquipmentId,FactoryProcessController.MaintenanceAction.RemoveJam,out _),"Jam removal allowed with drive/guard unsafe.");
                Act(FactoryProcessController.MaintenanceAction.IsolateDrive);Act(FactoryProcessController.MaintenanceAction.OpenGuide);Act(FactoryProcessController.MaintenanceAction.RemoveJam);Act(FactoryProcessController.MaintenanceAction.CloseGuide);
            }
            else
            {
                Act(FactoryProcessController.MaintenanceAction.EnableCooling);await Until(()=>i.Temperature<=60,true,8);
            }
            ScreenCapture.CaptureScreenshot("Logs/SingleProcess/maintenance-"+i.Kind+".png");await Task.Delay(120);
            Act(FactoryProcessController.MaintenanceAction.TestEquipment);Require(c.IsFaulted && !i.CausePresent && i.TestPassed && !i.ResolvedUtc.HasValue,"Test auto-acknowledged or did not clear actual cause conditions.");
            Require(t.Snapshot().SequenceEqual(before) && t.WaitingSnapshot().SequenceEqual(fifo) && t.FactoryMainSnapshot().SequenceEqual(main) && before.Select(r=>t.FactoryStorageSlot(r.Id)).SequenceEqual(slots) &&
                Joints().SequenceEqual(joint) && c.ActiveJobCount==jobs && c.TotalRunningSeconds==clock,"Repair changed retained work/clock.");
            for(int n=0;n<bodies.Length;n++)Require(bodies[n].Owner==owners[n] && Vector3.Distance(bodies[n].Body.position,poses[n].position)<.00001f && RobotGripper.RotationError(bodies[n].Body.rotation,poses[n].rotation)<.01f,"Repair changed original ownership/pose.");
            Require(c.TryAcknowledgeFault(i.RemedyReason+" · 모든 원본/보유 확인",out error),error);Require(c.State==CellRunState.Paused && i.ResolvedUtc.HasValue,"Separate acknowledgement/Paused missing.");
            intervals.Add(Deadline());Require(Deadline()>=30 && Deadline()<=120,"Rescheduled interval invalid.");results.Add(new{kind=i.Kind.ToString(),equipment=i.EquipmentId,operations=i.Repairs.Count,temperature=i.Temperature,signal=i.SensorSignal,retainedStatePreserved=true});
            Require(c.TryExecute(CellRunCommand.Resume,out error),error);
        }
        float[] Joints()=>new[]{l.SupplyRobot.Axis1.CurrentPosition,l.SupplyRobot.Axis2.CurrentPosition,l.SupplyRobot.Axis3.CurrentPosition,l.SupplyRobot.Axis4.CurrentPosition}
            .Concat(l.Classifier.Joints.Select(j=>j.CurrentPosition)).Concat(l.Branches.SelectMany(b=>new[]{b.Robot.Axis1.CurrentPosition,b.Robot.Axis2.CurrentPosition,b.Robot.Axis3.CurrentPosition,b.Robot.Axis4.CurrentPosition})).ToArray();
        async Task Until(Func<bool> condition,bool allowFault=false,double timeout=30)
        {var start=DateTime.UtcNow;while(!condition()){Require(allowFault || !c.IsFaulted,c.LastError);Require(string.IsNullOrEmpty(demo.LastError),demo.LastError);Require((DateTime.UtcNow-start).TotalSeconds<timeout,"Maintenance/continuous flow timeout.");await Task.Delay(1);}}
    }
    public static object Restore()
    {
        Require(!EditorApplication.isPlaying,"Stop first.");EditorSceneManager.OpenScene("Assets/01.Scenes/LineWatch.unity",OpenSceneMode.Single);var c=Controller();var f=new SerializedObject(c);
        Require(c.GetComponent<FactoryProcessLayout>().InitialStock.Count==18 && f.FindProperty("runOnPlay").boolValue && f.FindProperty("trainingEnabled").boolValue && c.GetComponent<FactoryMaterialDemo>().ContinuousOperation,"New defaults not restored.");return new {restored=true};
    }
    public static async Task<object> PreviewPanel()
    {
        var c=Controller();Require(c.State==CellRunState.Stopped,"Use the stopped end of the completed verification flow.");
        Require(c.TryExecute(CellRunCommand.Start,out var error),error);Require(c.TryTriggerTrainingIncident(FactoryProcessController.TrainingIncidentKind.ServoTemperature,"F01",out error),error);
        Require(c.TryInspectEquipment(c.CurrentTraining.Number,"F01",out _,out error),error);await Task.Delay(250);
        var root=c.GetComponent<UnityEngine.UIElements.UIDocument>().rootVisualElement;
        var button=UnityEngine.UIElements.UQueryExtensions.Q<UnityEngine.UIElements.Button>(root,"inspect-equipment");
        var layoutStart=DateTime.UtcNow;while(button.worldBound.height<20){Require((DateTime.UtcNow-layoutStart).TotalSeconds<3,"Inspection control layout did not settle.");await Task.Delay(15);}
        Require(button.worldBound.height<60,"Inspection button grew beyond a normal control row.");
        Require(UnityEngine.UIElements.UQueryExtensions.Q<UnityEngine.UIElements.DropdownField>(root,"maintenance-equipment").value=="F01","Inspection selection did not reflect the domain result.");
        return new {panelCorrected=true,buttonHeight=button.worldBound.height,selection="F01",uiInputInjected=false};
    }
    public static object PanelLayout()
    {
        var root=Controller().GetComponent<UnityEngine.UIElements.UIDocument>().rootVisualElement;
        return new[]{"training-actions","inspect-equipment","maintenance-reading","maintenance-meter","repair-EnableCooling","repair-TestEquipment"}.Select(name=>{
            var e=UnityEngine.UIElements.UQueryExtensions.Q(root,name);return new{name,bounds=e.worldBound.ToString(),display=e.resolvedStyle.display.ToString(),height=e.resolvedStyle.height,minHeight=e.resolvedStyle.minHeight.ToString()};
        }).ToArray();
    }
    public static object PrepareRestart()
    {
        Prepare();var c=Controller();foreach(var p in c.GetComponent<FactoryProcessLayout>().InitialStock.Skip(1))p.gameObject.SetActive(false);
        var fields=new SerializedObject(c.GetComponent<FactoryProcessLayout>());fields.FindProperty("initialStock").arraySize=1;fields.ApplyModifiedPropertiesWithoutUndo();
        var demo=new SerializedObject(c.GetComponent<FactoryMaterialDemo>());demo.FindProperty("continuousOperation").boolValue=false;demo.ApplyModifiedPropertiesWithoutUndo();
        var controller=new SerializedObject(c);controller.FindProperty("trainingEnabled").boolValue=false;controller.ApplyModifiedPropertiesWithoutUndo();return new {prepared=true,stock=1,continuous=false};
    }
    public static async Task<object> Restart()
    {
        var c=Controller();var t=c.GetComponent<CellProductTracker>();Require(c.TryExecute(CellRunCommand.Start,out var error),error);
        var start=DateTime.UtcNow;while(!c.Completed){Require(!c.IsFaulted,c.LastError);Require((DateTime.UtcNow-start).TotalSeconds<40,"Single product completion timeout.");await Task.Delay(1);}
        Require(!c.CanExecute(CellRunCommand.Start,out _),"Bounded completed mode unexpectedly restarted.");
        var demo=new SerializedObject(c.GetComponent<FactoryMaterialDemo>());demo.FindProperty("continuousOperation").boolValue=true;demo.ApplyModifiedPropertiesWithoutUndo();
        Require(c.CanExecute(CellRunCommand.Start,out error),error);Require(c.TryExecute(CellRunCommand.Start,out error),error);
        start=DateTime.UtcNow;while(t.Count<19){Require(!c.IsFaulted,c.LastError);Require((DateTime.UtcNow-start).TotalSeconds<25,"Continuous restart did not refill.");await Task.Delay(1);}
        Require(c.TryExecute(CellRunCommand.Stop,out error),error);Require(t.Count==19 && t.FactoryCompletedCount==1 && t.FactoryShippedCount==1 && t.FactoryReceivingCount==18,"Restart duplicated original or failed real batch intake.");
        var report=new {passed=true,completedBeforeRestart=1,registeredAfterRestart=19,shipped=1,receiving=18,originalNotReregistered=true};File.WriteAllText("Logs/SingleProcess/continuous-restart-verification.json",JsonConvert.SerializeObject(report,Formatting.Indented));return report;
    }
    public static object InspectRestart()
    {
        var c=Controller();var t=c.GetComponent<CellProductTracker>();var d=c.GetComponent<FactoryMaterialDemo>();return new{state=c.State.ToString(),c.Completed,t.Count,t.FactoryCompletedCount,t.FactoryShippedCount,t.FactoryReceivingCount,t.FactoryMaterialStatus,d.LastError,d.ManualControl,d.IsAutomatic};
    }
    public static async Task<object> FinishRestart()
    {
        var c=Controller();var t=c.GetComponent<CellProductTracker>();Require(t.Count==1 && t.FactoryShippedCount==1,"Continue only the unmodified failed fixture.");
        foreach(var p in c.GetComponent<FactoryProcessLayout>().GetComponentsInChildren<FactoryProduct>(true).Where(p=>!p.Item.IsTracked))p.gameObject.SetActive(false);
        Require(c.TryExecute(CellRunCommand.Start,out var error),error);var start=DateTime.UtcNow;
        while(t.Count<19){Require(!c.IsFaulted,c.LastError);Require(string.IsNullOrEmpty(c.GetComponent<FactoryMaterialDemo>().LastError),c.GetComponent<FactoryMaterialDemo>().LastError);Require((DateTime.UtcNow-start).TotalSeconds<25,"Restart refill timeout.");await Task.Delay(1);}
        Require(c.TryExecute(CellRunCommand.Stop,out error),error);Require(t.Count==19 && t.FactoryShippedCount==1 && t.FactoryReceivingCount==18,"Restart count mismatch.");
        var report=new{passed=true,completedBeforeRestart=1,registeredAfterRestart=19,shipped=1,receiving=18,originalNotReregistered=true,continuedAfterUntrackedFixtureStockWasDisabled=true};File.WriteAllText("Logs/SingleProcess/continuous-restart-verification.json",JsonConvert.SerializeObject(report,Formatting.Indented));return report;
    }
    private static FactoryProcessController Controller()=>UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();
    private static void Require(bool value,string message){if(!value)throw new InvalidOperationException(message);}
}
