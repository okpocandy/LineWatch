using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using LineWatch;
using Newtonsoft.Json;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class VerifyFactoryResolutionBoundaries
{
    public static object Prepare()
    {
        var scene=UnityEngine.SceneManagement.SceneManager.GetActiveScene();Require(!EditorApplication.isPlaying && scene.path=="Assets/01.Scenes/LineWatch.unity" && !scene.isDirty,"Clean main scene required.");
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var l=c.GetComponent<FactoryProcessLayout>();var fields=new SerializedObject(c);
        Require(fields.FindProperty("runOnPlay").boolValue && fields.FindProperty("batchMode").boolValue && l.InitialStock.Count==9 && c.GetComponent<FactoryMaterialDemo>().enabled,"Preserve defaults.");
        fields.FindProperty("runOnPlay").boolValue=false;fields.ApplyModifiedPropertiesWithoutUndo();var stock=l.InitialStock.ToArray();var chosen=new[]{stock[0],stock[1],stock[2],stock[3],stock[5],stock[6]};
        var layout=new SerializedObject(l);var array=layout.FindProperty("initialStock");array.arraySize=chosen.Length;for(int i=0;i<chosen.Length;i++)array.GetArrayElementAtIndex(i).objectReferenceValue=chosen[i];layout.ApplyModifiedPropertiesWithoutUndo();return new {prepared=true,stock=6};
    }
    public static object Restore()
    {
        Require(!EditorApplication.isPlaying,"Stop fixture first.");EditorSceneManager.OpenScene("Assets/01.Scenes/LineWatch.unity",OpenSceneMode.Single);var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var f=new SerializedObject(c);
        Require(f.FindProperty("runOnPlay").boolValue && f.FindProperty("batchMode").boolValue && c.GetComponent<FactoryMaterialDemo>().enabled && c.GetComponent<FactoryProcessLayout>().InitialStock.Count==9,"Defaults not restored.");return new {restored=true};
    }
    public static async Task<object> Run()
    {
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var t=c.GetComponent<CellProductTracker>();var l=c.GetComponent<FactoryProcessLayout>();var events=new List<object>();
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused && Time.timeScale==1 && !c.Started && t.Count==0,"Fresh fixture required.");Require(c.TryExecute(CellRunCommand.Start,out var error),error);
        var ids=t.Snapshot().Select(r=>r.Id).ToArray();string rework=ids[0],supplyRetreat=ids[1],classifierRetreat=ids[2],packingRetreat=ids[3],onsite=ids[4],shippingLost=ids[5];

        await Until(()=>At(rework,FactoryProcessController.ProcessPhase.Supply,4));Require(c.TryExecute(CellRunCommand.Pause,out error),error);
        Require(t.TryGetItem(rework,out var original),"Rework original missing.");Require(t.TryGet(rework,out var oldRecord),"Rework record missing.");var g=l.SupplyRobot.GetComponent<RobotGripper>();
        Require(original.Owner==g && ReferenceEquals(g.HeldItem,original),"Original not actually held.");original.gameObject.SetActive(false);await Task.Delay(100);original.gameObject.SetActive(true);await Task.Delay(150);
        Require(original.Owner==null && ReferenceEquals(g.HeldItem,null) && t.IsFaulted && t.FactoryUncertainCount==1,"Expected live unowned mismatch.");var position=original.Body.position;
        Require(t.TryReturnToQueue(oldRecord,"원래 실물 보유 불일치 확인·같은 ID 매거진 재입고",out error),error);Require(t.TryGet(rework,out var receiving),"Return record missing.");
        Require(c.IsFaulted && t.IsFaulted && receiving.Location==ProductLocation.Receiving && t.ScaraProductId==null && t.FactoryMaterialActive && original.Owner==null && original.Body.position==position &&
            c.FactoryJobTerminations.Single().Operation=="ReturnToQueue" && t.QueueRecoverySnapshot().Length==1,"Return request moved/regripped body or lost ID/history.");
        await AckResume();events.Add(new {operation="LiveOwnerMismatchReturn",id=rework});

        await Until(()=>At(supplyRetreat,FactoryProcessController.ProcessPhase.Supply,7));await ResolveDeleted(supplyRetreat);
        await Until(()=>At(classifierRetreat,FactoryProcessController.ProcessPhase.Sorting,7));await ResolveDeleted(classifierRetreat);
        await Until(()=>At(packingRetreat,FactoryProcessController.ProcessPhase.Packing,7));Require(t.TryGet(packingRetreat,out var completedRecord),"Completed record missing.");await ResolveDeleted(packingRetreat);
        Require(t.TryGet(packingRetreat,out var sameCompleted) && ReferenceEquals(completedRecord,sameCompleted) && t.FactoryCompletedLostCount==1,"Packing retreat rewrote completion.");
        await Until(()=>c.Completed);
        Require(t.Count==6 && t.FactoryCompletedCount==4 && t.FactoryLostCount==2 && t.FactoryCompletedLostCount==1 && t.FactoryOnsiteCompletedCount==3 && t.FactoryUncertainCount==0,"Production conservation failed.");
        Require(t.FactoryTransfers.Count(r=>r.Id==rework && r.Location==ProductLocation.Input)==2 && t.FactoryTransfers.Count(r=>r.Id==rework && r.Location==ProductLocation.Scara)==2 &&
            t.FactoryTransfers.Count(r=>r.Id==rework && r.Location==ProductLocation.OutputA)==1 && t.FactoryMaterialReceipts.Any(r=>r.Id==rework && r.Operation=="Returned"),"Same-ID return did not arrive before FIFO/reprocessing or erased prior attempt.");

        await ResolveDeleted(onsite);await Until(()=>c.Completed);Require(t.FactoryCompletedCount==4 && t.FactoryCompletedLostCount==2,"Idle completed loss changed production history.");
        Require(c.TryRequestShipment(ProductDestination.A,out error),error);await Task.Delay(220);Require(c.TryExecute(CellRunCommand.Pause,out error),error);
        var material=t.GetType().GetField("materialRun",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(t);var mt=material.GetType();var cargo=(string[])mt.GetField("Ids").GetValue(material);var targets=(Vector3[])mt.GetField("Targets").GetValue(material);
        Require(cargo.Length==2 && cargo.Contains(rework) && cargo.Contains(shippingLost),"Expected two original completed cargo items.");float progress=(float)mt.GetField("Progress").GetValue(material);var target=targets[Array.IndexOf(cargo,rework)];
        Require(t.TryGetItem(rework,out var survivingCargo),"Surviving cargo missing.");var cargoPosition=survivingCargo.Body.position;var cargoSlot=t.FactoryStorageSlot(rework);
        await ResolveDeleted(shippingLost,()=>{
            Require(ReferenceEquals(material,t.GetType().GetField("materialRun",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(t)) &&
                ((string[])mt.GetField("Ids").GetValue(material)).SequenceEqual(new[]{rework}) && ((Vector3[])mt.GetField("Targets").GetValue(material)).Single()==target &&
                (float)mt.GetField("Progress").GetValue(material)==progress && survivingCargo.Body.position==cargoPosition && t.FactoryStorageSlot(rework)==cargoSlot,"Partial cargo loss changed remaining progress/target/pose/slot.");
        });
        await Until(()=>c.Completed);
        Require(t.FactoryShippedCount==1 && t.FactoryCompletedCount==4 && t.FactoryCompletedLostCount==3 && t.FactoryOnsiteCompletedCount==0 &&
            t.FactoryMaterialReceipts.Count(r=>r.Id==rework && r.Operation=="Shipped")==1,"Remaining cargo did not ship exactly once.");

        Require(c.TryRequestRefill(FactoryProductKind.PlasticBox,out error),error);string inbound=t.Snapshot().Single(r=>r.Location==ProductLocation.Receiving).Id;await ResolveDeleted(inbound);await Until(()=>c.Completed);
        Require(t.Count==7 && t.FactoryCompletedCount==4 && t.FactoryLostCount==3 && t.FactoryResidentCount==0 && t.FactoryUncertainCount==0 &&
            t.FactoryShippedCount==1 && t.FactoryCompletedLostCount==3 && t.FactoryOnsiteCompletedCount==0 && !t.FactoryMaterialActive && c.ActiveJobCount==0 &&
            t.FactoryMainCount==0 && t.WaitingSnapshot().Count==0 && Enum.GetValues(typeof(ProductDestination)).Cast<ProductDestination>().All(d=>t.FactoryBranchSnapshot(d).Length==0),"Final conservation/drain failed.");
        Require(t.FactoryTransfers.Count(r=>r.Id==packingRetreat && r.Location==ProductLocation.OutputA)==1 && c.FactoryJobTerminations.Count==4 &&
            t.FactoryMaterialReceipts.Count(r=>r.Operation=="CompletedLost")==3 && !t.FactoryMaterialReceipts.Any(r=>r.Id==inbound && r.Operation=="Received"),"Resolution duplicated completion/history or admitted lost inbound cargo.");
        var report=new {passed=true,registered=7,historicalCompleted=4,precompletionLost=3,resident=0,uncertain=0,onsiteCompleted=0,shipped=1,completedInventoryLost=3,
            returnSameId=rework,returnAttemptHistoryKept=true,shippingRemainderProgressPreserved=true,terminationCount=4,events,
            completedRecordsUnchanged=true,normalIntegratedFlowOnly=true,negativeMatrixRun=false,uiInputInjected=false};
        Directory.CreateDirectory("Logs/SingleProcess");File.WriteAllText("Logs/SingleProcess/resolution-boundaries-verification.json",JsonConvert.SerializeObject(report,Formatting.Indented));return report;

        async Task ResolveDeleted(string id,Action afterCommit=null)
        {
            if(c.State==CellRunState.Running)Require(c.TryExecute(CellRunCommand.Pause,out error),error);
            Require(t.TryGet(id,out var selected),"Selected record missing.");Require(t.TryGetItem(id,out var item),"Original missing.");int completedBefore=t.FactoryCompletedCount,lossBefore=t.FactoryLostCount,inventoryBefore=t.FactoryCompletedLostCount;
            bool terminal=selected.Location==ProductLocation.OutputA || selected.Location==ProductLocation.OutputB || selected.Location==ProductLocation.OutputC;
            UnityEngine.Object.Destroy(item.gameObject);await Task.Delay(180);Require(c.IsFaulted && t.IsFaulted,"Deletion did not fault.");
            Require(t.TryConfirmDestroyedLoss(selected,"원본 삭제·물류/완료/퇴피 기록 확인",out error),error);Require(c.IsFaulted && t.IsFaulted && t.FactoryUncertainCount==0,"Resolution auto-acknowledged or left target uncertain.");
            Require(t.TryGet(id,out var resolved),"Resolved record missing.");
            if(terminal)Require(ReferenceEquals(selected,resolved) && t.FactoryCompletedCount==completedBefore && t.FactoryCompletedLostCount==inventoryBefore+1 && t.FactoryLostCount==lossBefore,"Completed loss rewrote production history/count.");
            else Require(resolved.Location==ProductLocation.Lost && resolved.LostFrom==selected.Location && t.FactoryLostCount==lossBefore+1,"Nonterminal loss receipt missing.");
            afterCommit?.Invoke();events.Add(new {operation=terminal?"CompletedInventoryLoss":"PrecompletionLoss",id,source=selected.Location.ToString()});await AckResume();
        }
        async Task AckResume()
        {Require(c.TryAcknowledgeFault("명시 처리 이력과 남은 원본/작업 확인",out error),error);Require(c.State==CellRunState.Paused && !c.Completed,"Acknowledgement did not remain Paused.");Require(c.TryExecute(CellRunCommand.Resume,out error),error);await Task.Delay(1);}
        bool At(string id,FactoryProcessController.ProcessPhase role,int step)
        {
            var flags=BindingFlags.Instance|BindingFlags.NonPublic;var type=c.GetType();var jobs=new[]{type.GetField("supply",flags).GetValue(c),type.GetField("sorter",flags).GetValue(c)}.Concat(((Array)type.GetField("packers",flags).GetValue(c)).Cast<object>());
            return jobs.Where(j=>j!=null).Any(j=>(int)j.GetType().GetProperty("Step").GetValue(j)==step && (FactoryProcessController.ProcessPhase)j.GetType().GetProperty("Role").GetValue(j)==role && ((GrippableItem)j.GetType().GetProperty("Item").GetValue(j)).ProductId==id);
        }
        async Task Until(Func<bool> condition)
        {var start=DateTime.UtcNow;while(!condition()){Require(!c.IsFaulted && !t.IsFaulted,c.LastError??t.FaultReason);Require((DateTime.UtcNow-start).TotalSeconds<110,"Boundary checkpoint timeout.");await Task.Delay(1);}}
    }
    private static void Require(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
}

