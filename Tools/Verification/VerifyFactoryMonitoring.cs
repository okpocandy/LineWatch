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

public static class VerifyFactoryMonitoring
{
    public static object ConsoleEvidence()
    {
        var assembly=typeof(Editor).Assembly;var entries=assembly.GetType("UnityEditor.LogEntries");var entry=assembly.GetType("UnityEditor.LogEntry");
        const BindingFlags flags=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
        entries.GetMethod("StartGettingEntries",flags).Invoke(null,null);
        try
        {
            int count=(int)entries.GetMethod("GetCount",flags).Invoke(null,null);
            return Enumerable.Range(Math.Max(0,count-8),Math.Min(8,count)).Select(i=>{
                var value=Activator.CreateInstance(entry);entries.GetMethod("GetEntryInternal",flags).Invoke(null,new[]{(object)i,value});
                return entry.GetField("message",BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic).GetValue(value)?.ToString();
            }).ToArray();
        }
        finally{entries.GetMethod("EndGettingEntries",flags).Invoke(null,null);}
    }
    public static object Prepare()
    {
        var scene=UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        Require(!EditorApplication.isPlaying && !scene.isDirty && scene.path=="Assets/01.Scenes/LineWatch.unity","Clean main scene required.");
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var l=c.GetComponent<FactoryProcessLayout>();var fields=new SerializedObject(c);
        Require(fields.FindProperty("runOnPlay").boolValue && fields.FindProperty("batchMode").boolValue && l.InitialStock.Count==9 && c.GetComponent<FactoryMaterialDemo>().enabled,"Defaults required.");
        fields.FindProperty("runOnPlay").boolValue=false;fields.ApplyModifiedPropertiesWithoutUndo();var layout=new SerializedObject(l);
        layout.FindProperty("initialStock").arraySize=3;layout.ApplyModifiedPropertiesWithoutUndo();return new {prepared=true,stock=3};
    }
    public static object Restore()
    {
        Require(!EditorApplication.isPlaying,"Stop Play first.");EditorSceneManager.OpenScene("Assets/01.Scenes/LineWatch.unity",OpenSceneMode.Single);
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var f=new SerializedObject(c);
        Require(f.FindProperty("runOnPlay").boolValue && f.FindProperty("batchMode").boolValue && c.GetComponent<FactoryMaterialDemo>().enabled && c.GetComponent<FactoryProcessLayout>().InitialStock.Count==9,"Defaults not restored.");return new {restored=true};
    }
    public static async Task<object> Run()
    {
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var t=c.GetComponent<CellProductTracker>();
        var root=c.GetComponent<UIDocument>().rootVisualElement;
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused && Time.timeScale==1 && !c.Started && t.Count==0,"Fresh fixture required.");
        Require(c.TryExecute(CellRunCommand.Start,out var error),error);string id=t.Snapshot().First().Id;
        await Until(()=>SupplyStep()==1);Require(c.TryExecute(CellRunCommand.Pause,out error),error);
        Require(t.TryGetItem(id,out var item),"Original missing.");var originalPose=new Pose(item.Body.position,item.Body.rotation);
        double pausedTime=c.TotalRunningSeconds;item.Body.position+=Vector3.up*.15f;await Task.Delay(230);
        Require(c.IsFaulted && t.IsFaulted && t.IsFactoryProductUncertain(id) && c.ActiveAlarm!=null && c.FactoryAlarms.Count==1,"Actual mismatch alarm missing.");
        var alarm=c.ActiveAlarm;
        Require(alarm.Number==1 && alarm.Scenario==1 && alarm.EquipmentId=="S01" && alarm.ProductId==id && alarm.Reason==c.LastError && !alarm.AcknowledgedUtc.HasValue && c.TotalRunningSeconds==pausedTime,"Alarm identity/reason/time or fault clock invalid.");
        Require(root.Q<Label>("alarm-status").text.Contains(id) && root.Q<Label>("monitoring-products").text.Contains("미확정"),"Fault/product text did not reflect live state.");
        item.Body.position=originalPose.position;item.Body.rotation=originalPose.rotation;await Task.Delay(230);
        Require(c.IsFaulted && ReferenceEquals(c.ActiveAlarm,alarm) && c.FactoryAlarms.Count==1 && !alarm.AcknowledgedUtc.HasValue,"Restoration auto-cleared or duplicated alarm.");
        Require(c.TryAcknowledgeFault("원래 실물 위치 복원·ID/미보유 확인",out error),error);await Task.Delay(200);
        Require(c.State==CellRunState.Paused && c.ActiveAlarm==null && alarm.AcknowledgedUtc==c.LastRecoveryUtc && alarm.RecoveryReason==c.LastRecoveryReason && c.TotalRunningSeconds==pausedTime && root.Q<Label>("alarm-history").text.Contains("명시 해제"),"Explicit alarm recovery/paused clock/history failed.");
        Require(c.TryExecute(CellRunCommand.Resume,out error),error);
        await Until(()=>SupplyStep()==4);Require(c.TryExecute(CellRunCommand.Pause,out error),error);await Task.Delay(200);
        Require(c.RobotHeldProductId("S01")==id && item.Owner!=null && item.Owner.HeldItem==item && root.Q<Label>("equipment-S01").text.Contains("실제 보유: "+id),"Held display disagreed with sole physical owner.");
        foreach(var robot in new[]{"S01","F01","S02","S03","S04"})Require(root.Q<Label>("equipment-"+robot)!=null,"Five robot row missing.");
        Require(c.TryExecute(CellRunCommand.Resume,out error),error);await Until(()=>c.Completed);await Task.Delay(200);
        Require(t.Count==3 && t.FactoryCompletedCount==3 && t.FactoryResidentCount==0 && t.FactoryUncertainCount==0 && c.TotalRunningSeconds>0 && c.ScenarioRunningSeconds==c.TotalRunningSeconds && c.CompletedPerRunningMinute>0,"Normal completion/KPI failed.");
        foreach(var destination in new[]{ProductDestination.A,ProductDestination.B,ProductDestination.C})
        {
            var output=new[]{ProductLocation.OutputA,ProductLocation.OutputB,ProductLocation.OutputC}[(int)destination];
            Require(t.FactoryTransfers.Count(r=>r.Location==output)==1 && root.Q<Label>("stock-"+destination).text.Contains("완료 1"),"Destination accounting/label failed.");
            Require(c.TryRequestShipment(destination,out error),error);await Until(()=>c.Completed);
        }
        await Task.Delay(100);double total=c.TotalRunningSeconds;var alarms=c.FactoryAlarms.ToArray();var events=c.FactoryEvents.ToArray();
        Require(c.TryResetScenario(1,"정산 후 관제 이력 보존 확인",out error),error);await Task.Delay(200);
        Require(t.ScenarioNumber==2 && c.TotalRunningSeconds==total && c.ScenarioRunningSeconds==0 && c.ActiveAlarm==null && c.FactoryAlarms.SequenceEqual(alarms) &&
            c.FactoryEvents.Take(events.Length).SequenceEqual(events) && c.FactoryEvents.Last().Action=="시나리오 종료" && c.FactoryEvents.Last().Scenario==1 && root.Q<Label>("alarm-history").text.Contains(id),"Scenario reset erased alarm/event history or cumulative time.");
        Require(c.FactoryEvents.Count(e=>e.Action=="고장 발생")==1 && c.FactoryEvents.Count(e=>e.Action=="고장 명시 해제")==1 &&
            t.FactoryShippedCount==3 && t.FactoryLostCount==0 && t.FactoryCompletedLostCount==0,"Alarm events duplicated or monitoring changed products.");
        var report=new {passed=true,registered=3,completed=3,shipped=3,resident=0,uncertain=0,alarmCount=1,acknowledgedCount=1,alarmProduct=id,alarmEquipment=alarm.EquipmentId,
            alarmSurvivedRestoration=true,explicitRecoveryOnly=true,heldDisplayMatchesOwner=true,fiveRobotRows=true,threeKindCounts=true,pausedClockFrozen=true,
            cumulativeRunningSeconds=c.TotalRunningSeconds,scenarioRunningSeconds=c.ScenarioRunningSeconds,currentScenario=2,alarmHistorySurvivedScenarioReset=true,eventCount=c.FactoryEvents.Count,
            normalIntegratedFlowOnly=true,negativeMatrixRun=false,uiStateReadOnly=true,uiInputInjected=false};
        Directory.CreateDirectory("Logs/SingleProcess");File.WriteAllText("Logs/SingleProcess/monitoring-verification.json",JsonConvert.SerializeObject(report,Formatting.Indented));return report;

        int SupplyStep(){var job=c.GetType().GetField("supply",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(c);return job==null?-1:(int)job.GetType().GetProperty("Step").GetValue(job);}
        async Task Until(Func<bool> condition)
        {var start=DateTime.UtcNow;while(!condition()){Require(!c.IsFaulted && !t.IsFaulted,c.LastError??t.FaultReason);Require((DateTime.UtcNow-start).TotalSeconds<110,"Monitoring checkpoint timeout.");await Task.Delay(1);}}
    }
    private static void Require(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
}
