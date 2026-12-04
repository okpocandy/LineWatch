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

public static class VerifyFactoryScenarioReset
{
    public static object Prepare()
    {
        var scene=UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        Require(!EditorApplication.isPlaying && !scene.isDirty && scene.path=="Assets/01.Scenes/LineWatch.unity","Clean main scene required.");
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var l=c.GetComponent<FactoryProcessLayout>();var fields=new SerializedObject(c);
        Require(fields.FindProperty("runOnPlay").boolValue && fields.FindProperty("batchMode").boolValue && l.InitialStock.Count==9 && c.GetComponent<FactoryMaterialDemo>().enabled,"Defaults required.");
        fields.FindProperty("runOnPlay").boolValue=false;fields.ApplyModifiedPropertiesWithoutUndo();
        var layout=new SerializedObject(l);layout.FindProperty("initialStock").arraySize=3;layout.ApplyModifiedPropertiesWithoutUndo();
        return new {prepared=true,stock=3};
    }
    public static object Restore()
    {
        Require(!EditorApplication.isPlaying,"Stop Play first.");EditorSceneManager.OpenScene("Assets/01.Scenes/LineWatch.unity",OpenSceneMode.Single);
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var f=new SerializedObject(c);
        Require(f.FindProperty("runOnPlay").boolValue && f.FindProperty("batchMode").boolValue && c.GetComponent<FactoryMaterialDemo>().enabled && c.GetComponent<FactoryProcessLayout>().InitialStock.Count==9,"Defaults not restored.");
        return new {restored=true};
    }
    public static async Task<object> Run()
    {
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var t=c.GetComponent<CellProductTracker>();var l=c.GetComponent<FactoryProcessLayout>();
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused && Time.timeScale==1 && !c.Started && t.Count==0,"Fresh fixture required.");
        Require(c.TryExecute(CellRunCommand.Start,out var error),error);var ids=t.Snapshot().Select(r=>r.Id).ToArray();
        await Until(()=>{var job=c.GetType().GetField("supply",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(c);return job!=null && (int)job.GetType().GetProperty("Step").GetValue(job)==2;});
        Require(c.TryExecute(CellRunCommand.Pause,out error),error);await DeleteAndResolve(ids[0]);
        await Until(()=>c.Completed);await DeleteAndResolve(ids[1]);await Until(()=>c.Completed);
        Require(c.TryRequestShipment(ProductDestination.C,out error),error);await Until(()=>c.Completed);await Task.Delay(80);
        Require(t.Count==3 && t.FactoryCompletedCount==2 && t.FactoryLostCount==1 && t.FactoryCompletedLostCount==1 && t.FactoryShippedCount==1 && t.FactoryUncertainCount==0,"First scenario conservation failed.");
        var records=t.Snapshot().ToArray();var transfers=t.FactoryTransfers.ToArray();var materials=t.FactoryMaterialReceipts.ToArray();var terminations=c.FactoryJobTerminations.ToArray();
        var queueRecoveries=t.QueueRecoverySnapshot();var lastRecovery=c.LastRecoveryUtc;var lastReason=c.LastRecoveryReason;
        var transforms=l.SupplyRobot.GetComponentsInChildren<Transform>().Concat(l.Classifier.GetComponentsInChildren<Transform>()).Concat(l.Branches.SelectMany(b=>b.Robot.GetComponentsInChildren<Transform>())).ToArray();
        var positions=transforms.Select(x=>x.localPosition).ToArray();var rotations=transforms.Select(x=>x.localRotation).ToArray();
        const string reason="손실·출하 정산 완료, 누적 이력 보존 후 새 운전 준비";
        Require(c.CanResetScenario(1,reason,out error),error);Require(c.TryResetScenario(1,reason,out error),error);
        Require(t.ScenarioNumber==2 && t.CurrentScenarioSnapshot().Length==0 && c.State==CellRunState.Stopped && !c.Completed && c.Phase==FactoryProcessController.ProcessPhase.Ready &&
            c.ActiveJobCount==0 && !c.IsFaulted && !t.IsFaulted && !t.FactoryMaterialActive,"Reset did not leave empty stopped scenario.");
        var summary=t.ScenarioSnapshot().Single();
        Require(summary.Number==1 && summary.Reason==reason && summary.ObservedUtc<=DateTime.UtcNow && summary.Products.SequenceEqual(records) && summary.ShippedCount==1 && summary.CompletedInventoryLostCount==1,"Archive missing immutable products/accounting/reason/time.");
        Require(t.Snapshot().SequenceEqual(records) && t.FactoryTransfers.SequenceEqual(transfers) && t.FactoryMaterialReceipts.SequenceEqual(materials) && c.FactoryJobTerminations.SequenceEqual(terminations) &&
            t.QueueRecoverySnapshot().SequenceEqual(queueRecoveries) && c.LastRecoveryUtc==lastRecovery && c.LastRecoveryReason==lastReason &&
            transforms.Select(x=>x.localPosition).SequenceEqual(positions) && transforms.Select(x=>x.localRotation).SequenceEqual(rotations) &&
            t.FactoryCompletedCount==2 && t.FactoryLostCount==1 && t.FactoryCompletedLostCount==1 && t.FactoryShippedCount==1,"Reset changed history, robot poses or cumulative counts.");
        Require(c.TryRequestRefill(FactoryProductKind.Carton,out error),error);string next=t.CurrentScenarioSnapshot().Single().Id;
        Require(next=="A-000004" && !ids.Contains(next),"ID reused or archived products became current.");
        await Until(()=>c.Completed);var current=t.CurrentScenarioSnapshot().Single();
        Require(current.Id==next && current.Location==ProductLocation.OutputA && t.FactoryStorageSlot(next).name=="Storage_A_Slot_1" && t.FactoryTransfers.Count(r=>r.Id==next && r.Location==ProductLocation.OutputA)==1 &&
            t.Snapshot().Take(3).SequenceEqual(records) && summary.Products.SequenceEqual(records) && t.ScenarioSnapshot().Length==1 &&
            t.Count==4 && t.FactoryCompletedCount==3 && t.FactoryLostCount==1 && t.FactoryOnsiteCompletedCount==1 && t.FactoryShippedCount==1 && t.FactoryCompletedLostCount==1 && t.FactoryResidentCount==0 && t.FactoryUncertainCount==0,"New scenario completion/history conservation failed.");
        var report=new {passed=true,archivedScenario=1,currentScenario=2,archivedRegistered=3,archivedCompleted=2,archivedProcessLost=1,archivedShipped=1,archivedCompletedInventoryLost=1,
            finalRegistered=4,finalCompleted=3,finalProcessLost=1,finalOnsite=1,finalShipped=1,finalCompletedInventoryLost=1,resident=0,uncertain=0,nextId=next,
            productAndReceiptReferencesPreserved=true,robotPosesPreserved=true,separateRefill=true,normalIntegratedFlowOnly=true,negativeMatrixRun=false,uiInputInjected=false};
        Directory.CreateDirectory("Logs/SingleProcess");File.WriteAllText("Logs/SingleProcess/scenario-reset-verification.json",JsonConvert.SerializeObject(report,Formatting.Indented));return report;

        async Task DeleteAndResolve(string id)
        {
            Require(t.TryGet(id,out var record) && t.TryGetItem(id,out _),"Original record/body missing.");t.TryGetItem(id,out var item);UnityEngine.Object.Destroy(item.gameObject);await Task.Delay(160);
            Require(c.IsFaulted && t.IsFaulted,"Expected deletion fault.");Require(t.TryConfirmDestroyedLoss(record,"원본 삭제 확인·정산",out error),error);
            Require(c.TryAcknowledgeFault("원본 손실과 나머지 작업 확인",out error),error);Require(c.State==CellRunState.Paused,"Separate recovery pause missing.");Require(c.TryExecute(CellRunCommand.Resume,out error),error);
        }
        async Task Until(Func<bool> condition)
        {var start=DateTime.UtcNow;while(!condition()){Require(!c.IsFaulted && !t.IsFaulted,c.LastError??t.FaultReason);Require((DateTime.UtcNow-start).TotalSeconds<110,"Scenario checkpoint timeout.");await Task.Delay(1);}}
    }
    private static void Require(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
}
