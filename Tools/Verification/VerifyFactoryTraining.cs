using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using LineWatch;
using Newtonsoft.Json;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UIElements;

public static class VerifyFactoryTraining
{
    public static object Prepare()
    {
        var scene=UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        Require(!EditorApplication.isPlaying && !scene.isDirty && scene.path=="Assets/01.Scenes/LineWatch.unity","Clean main scene required.");
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var l=c.GetComponent<FactoryProcessLayout>();var fields=new SerializedObject(c);
        Require(fields.FindProperty("runOnPlay").boolValue && fields.FindProperty("batchMode").boolValue && fields.FindProperty("trainingEnabled").boolValue && l.InitialStock.Count==9 && c.GetComponent<FactoryMaterialDemo>().enabled,"Defaults required.");
        fields.FindProperty("runOnPlay").boolValue=false;fields.ApplyModifiedPropertiesWithoutUndo();
        var layout=new SerializedObject(l);layout.FindProperty("initialStock").arraySize=3;layout.ApplyModifiedPropertiesWithoutUndo();return new {prepared=true,stock=3};
    }
    public static object Restore()
    {
        Require(!EditorApplication.isPlaying,"Stop Play first.");EditorSceneManager.OpenScene("Assets/01.Scenes/LineWatch.unity",OpenSceneMode.Single);
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var f=new SerializedObject(c);
        Require(f.FindProperty("runOnPlay").boolValue && f.FindProperty("batchMode").boolValue && f.FindProperty("trainingEnabled").boolValue && c.GetComponent<FactoryMaterialDemo>().enabled && c.GetComponent<FactoryProcessLayout>().InitialStock.Count==9,"Defaults not restored.");return new {restored=true};
    }
    public static async Task<object> Run()
    {
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var t=c.GetComponent<CellProductTracker>();var l=c.GetComponent<FactoryProcessLayout>();var root=c.GetComponent<UIDocument>().rootVisualElement;
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused && Time.timeScale==1 && !c.Started && t.Count==0 && c.TrainingEnabled && FactoryProcessController.TrainingIntervalSeconds==120,"Fresh fixture required.");
        Require(c.TryExecute(CellRunCommand.Start,out var error),error);string id=t.Snapshot().First().Id;await Until(()=>SupplyStep()==4);
        Require(c.TryExecute(CellRunCommand.Pause,out error),error);Require(t.TryGetItem(id,out var item),"Original missing.");
        var gripper=l.SupplyRobot.GetComponent<RobotGripper>();Require(item.Owner==gripper && ReferenceEquals(gripper.HeldItem,item),"Original not held.");
        var records=t.Snapshot().ToArray();var receipts=t.FactoryTransfers.ToArray();var waiting=t.WaitingSnapshot().ToArray();var main=t.FactoryMainSnapshot();
        var slots=records.Select(r=>t.FactoryStorageSlot(r.Id)).ToArray();var branches=Enum.GetValues(typeof(ProductDestination)).Cast<ProductDestination>().Select(d=>t.FactoryBranchSnapshot(d)).ToArray();
        var position=item.Body.position;var rotation=item.Body.rotation;var jointValues=Joints();var retained=SupplyJob();int jobs=c.ActiveJobCount;
        // Boundary fixture only: do not change production speed, interval, item, FK/IK or ownership.
        c.GetType().GetField("trainingElapsed",BindingFlags.Instance|BindingFlags.NonPublic).SetValue(c,119.999999d);
        double remaining=c.TrainingSecondsToNext,total=c.TotalRunningSeconds;await Task.Delay(200);
        Require(c.CurrentTraining==null && c.TrainingSecondsToNext==remaining && c.TotalRunningSeconds==total,"Pause advanced training time.");
        Require(c.TryExecute(CellRunCommand.Resume,out error),error);
        var start=DateTime.UtcNow;while(!c.IsFaulted){Require((DateTime.UtcNow-start).TotalSeconds<5,"Automatic training deadline did not fire.");await Task.Delay(1);}
        await Task.Delay(200);var incident=c.CurrentTraining;var alarm=c.ActiveAlarm;
        Require(incident!=null && incident.Number==1 && incident.Scenario==1 && incident.CausePresent && !incident.ResolvedUtc.HasValue &&
            c.TrainingHistory.Count==1 && alarm!=null && alarm.IsTraining && alarm.EquipmentId==incident.EquipmentId && !t.IsFaulted && t.FactoryUncertainCount==0,"Training cause/alarm not recorded without product fault.");
        bool targetValid=incident.Kind==FactoryProcessController.TrainingIncidentKind.PhotoeyeObstructed?incident.EquipmentId=="MAIN":
            incident.Kind==FactoryProcessController.TrainingIncidentKind.OutfeedBlocked?new[]{"BRANCH-A","BRANCH-B","BRANCH-C"}.Contains(incident.EquipmentId):new[]{"S01","F01","S02","S03","S04"}.Contains(incident.EquipmentId);
        Require(targetValid && root.Q<Label>("training-status").text.Contains("원인 남음") && root.Q<Label>("alarm-status").text.Contains("가상 훈련"),"Random target/UI state invalid.");
        CheckRetained();
        Require(!c.TryAcknowledgeFault("원인 조치 전 해제 시도",out error) && error.Contains("훈련 원인") && ReferenceEquals(c.ActiveAlarm,alarm) && incident.CausePresent,"Unremedied training acknowledged.");
        Require(c.TryApplyTrainingRemedy(incident.Number,incident.Remedy+" · 가상 원인 조치 확인",out error),error);await Task.Delay(200);
        Require(c.IsFaulted && ReferenceEquals(c.CurrentTraining,incident) && !incident.CausePresent && incident.RemediedUtc.HasValue && !incident.ResolvedUtc.HasValue && ReferenceEquals(c.ActiveAlarm,alarm),"Remedy auto-acknowledged/resumed.");CheckRetained();
        Require(c.TryAcknowledgeFault("원인 조치·원래 보유/작업/상품 대조 완료",out error),error);await Task.Delay(200);
        Require(c.State==CellRunState.Paused && c.CurrentTraining==null && c.ActiveAlarm==null && incident.ResolvedUtc==c.LastRecoveryUtc &&
            incident.RecoveryReason==c.LastRecoveryReason && alarm.AcknowledgedUtc==incident.ResolvedUtc && c.TrainingSecondsToNext==120,"Training acknowledgement did not retain Paused/restart interval.");CheckRetained();
        Require(c.TryExecute(CellRunCommand.Resume,out error),error);await Until(()=>c.Completed);
        Require(t.Count==3 && t.FactoryCompletedCount==3 && t.FactoryLostCount==0 && t.FactoryCompletedLostCount==0 && t.FactoryResidentCount==0 && t.FactoryUncertainCount==0 &&
            c.ActiveJobCount==0 && c.TrainingHistory.Count==1 && c.FactoryAlarms.Count==1 && c.FactoryAlarms.Single().AcknowledgedUtc.HasValue && c.FactoryJobTerminations.Count==0 &&
            c.FactoryEvents.Count(e=>e.Action=="훈련 원인 조치")==1 && c.TrainingSecondsToNext>0 && c.TrainingSecondsToNext<120,"Final conservation/history/next interval failed.");
        foreach(var output in new[]{ProductLocation.OutputA,ProductLocation.OutputB,ProductLocation.OutputC})Require(t.FactoryTransfers.Count(r=>r.Location==output)==1,"Completion repeated or absent.");
        var report=new {passed=true,intervalSeconds=120,clockBoundarySeededToSeconds=119.999999,full120SecondWallWaitRun=false,automaticallyTriggered=true,randomKind=incident.Kind.ToString(),randomEquipment=incident.EquipmentId,
            trainingCount=1,unremediedAcknowledgementRejected=true,remedyKeptFaulted=true,acknowledgementKeptPaused=true,originalJobStepOwnerPoseFifoSlotsKept=true,pausedClockFrozen=true,
            registered=3,completed=3,resident=0,uncertain=0,lost=0,jobTerminations=0,nextTrainingSeconds=c.TrainingSecondsToNext,normalIntegratedFlowOnly=true,negativeMatrixRun=false,uiStateReadOnly=true,uiInputInjected=false};
        Directory.CreateDirectory("Logs/SingleProcess");File.WriteAllText("Logs/SingleProcess/training-verification.json",JsonConvert.SerializeObject(report,Formatting.Indented));return report;

        void CheckRetained()
        {
            Require(ReferenceEquals(retained,SupplyJob()) && SupplyStep()==4 && c.ActiveJobCount==jobs && item.Owner==gripper && ReferenceEquals(gripper.HeldItem,item) && item.Body.position==position &&
                RobotGripper.RotationError(item.Body.rotation,rotation)<.001f && Joints().SequenceEqual(jointValues) && t.Snapshot().SequenceEqual(records) && t.FactoryTransfers.SequenceEqual(receipts) &&
                t.WaitingSnapshot().SequenceEqual(waiting) && t.FactoryMainSnapshot().SequenceEqual(main) && records.Select(r=>t.FactoryStorageSlot(r.Id)).SequenceEqual(slots),"Training changed retained job/product/ownership/pose/FIFO/slot.");
            foreach(var d in Enum.GetValues(typeof(ProductDestination)).Cast<ProductDestination>())Require(t.FactoryBranchSnapshot(d).SequenceEqual(branches[(int)d]),"Training changed branch FIFO.");
        }
        float[] Joints()=>new[]{l.SupplyRobot.Axis1.CurrentPosition,l.SupplyRobot.Axis2.CurrentPosition,l.SupplyRobot.Axis3.CurrentPosition,l.SupplyRobot.Axis4.CurrentPosition};
        object SupplyJob()=>c.GetType().GetField("supply",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(c);
        int SupplyStep(){var job=SupplyJob();return job==null?-1:(int)job.GetType().GetProperty("Step").GetValue(job);}
        async Task Until(Func<bool> condition)
        {var began=DateTime.UtcNow;while(!condition()){Require(!c.IsFaulted && !t.IsFaulted,c.LastError??t.FaultReason);Require((DateTime.UtcNow-began).TotalSeconds<110,"Training flow checkpoint timeout.");await Task.Delay(1);}}
    }
    private static void Require(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
}
