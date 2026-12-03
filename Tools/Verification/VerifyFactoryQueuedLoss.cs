using System;
using System.Collections;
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
using UnityEngine.UIElements;

public static class VerifyFactoryQueuedLoss
{
    public static object Prepare()
    {
        var scene=UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        Require(!EditorApplication.isPlaying && scene.path=="Assets/01.Scenes/LineWatch.unity" && !scene.isDirty,"Use clean main scene in Edit Mode.");
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var l=c.GetComponent<FactoryProcessLayout>();var fields=new SerializedObject(c);
        Require(fields.FindProperty("runOnPlay").boolValue && fields.FindProperty("batchMode").boolValue && l.InitialStock.Count==9 && c.GetComponent<FactoryMaterialDemo>().enabled,"Preserve authored demo defaults.");
        fields.FindProperty("runOnPlay").boolValue=false;fields.ApplyModifiedPropertiesWithoutUndo();
        var stock=l.InitialStock.Take(4).ToArray();var layout=new SerializedObject(l);var array=layout.FindProperty("initialStock");array.arraySize=stock.Length;
        for(int i=0;i<stock.Length;i++)array.GetArrayElementAtIndex(i).objectReferenceValue=stock[i];layout.ApplyModifiedPropertiesWithoutUndo();
        return new {prepared=true,registeredOnStart=4,sceneSaved=false};
    }
    public static object Restore()
    {
        Require(!EditorApplication.isPlaying,"Stop fixture Play Mode first.");
        EditorSceneManager.OpenScene("Assets/01.Scenes/LineWatch.unity",OpenSceneMode.Single);
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var fields=new SerializedObject(c);
        Require(fields.FindProperty("runOnPlay").boolValue && fields.FindProperty("batchMode").boolValue && c.GetComponent<FactoryMaterialDemo>().enabled && c.GetComponent<FactoryProcessLayout>().InitialStock.Count==9,"Demo defaults not restored.");
        return new {restored=true,runOnPlay=true,batchMode=true,materialDemo=true,initialStock=9};
    }
    public static async Task<object> Run()
    {
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused && Time.timeScale==1,"Use fresh normal-clock four-product fixture.");
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var t=c.GetComponent<CellProductTracker>();var l=c.GetComponent<FactoryProcessLayout>();
        var root=c.GetComponent<UIDocument>().rootVisualElement;var confirmations=new List<object>();
        Require(!c.Started && c.IsBatch && t.Count==0 && l.InitialStock.Count==4,"Use untouched four-product fixture.");
        Require(c.TryExecute(CellRunCommand.Start,out var error),error);Require(c.TryExecute(CellRunCommand.Pause,out error),error);
        var ids=t.Snapshot().Select(r=>r.Id).ToArray();string waitingId=ids[1],mainId=ids[2];
        Require(t.WaitingSnapshot().SequenceEqual(ids) && c.ActiveJobCount==0,"Start/Pause did not retain original four-item FIFO.");
        await Confirm(waitingId,ProductLocation.Waiting,1);
        Require(t.WaitingSnapshot().SequenceEqual(ids.Where(id=>id!=waitingId)),"Waiting middle removal reordered remaining stock.");
        Require(c.TryExecute(CellRunCommand.Resume,out error),error);
        Require(t.TryGetItem(mainId,out var mainItem),"Original main candidate missing.");
        await Until(()=>t.TryGet(mainId,out var r) && r.Location==ProductLocation.MainConveyor && !Jobs().Any(j=>ReferenceEquals(j.GetType().GetProperty("Item").GetValue(j),mainItem)),45);
        Require(c.TryExecute(CellRunCommand.Pause,out error),error);await Confirm(mainId,ProductLocation.MainConveyor,2);
        Require(c.TryExecute(CellRunCommand.Resume,out error),error);await Until(()=>c.Completed,70);
        var survivors=ids.Where(id=>id!=waitingId && id!=mainId).ToArray();
        Require(t.Count==4 && t.FactoryCompletedCount==2 && t.FactoryLostCount==2 && t.FactoryResidentCount==0 && t.FactoryUncertainCount==0 && c.ActiveJobCount==0 &&
            t.FactoryMainCount==0 && t.WaitingSnapshot().Count==0 && Enum.GetValues(typeof(ProductDestination)).Cast<ProductDestination>().All(d=>t.FactoryBranchSnapshot(d).Length==0),"Queued-loss run failed conservation/drain.");
        Require(t.FactoryTransfers.Where(r=>r.Location==ProductLocation.Input).Select(r=>r.Id).SequenceEqual(ids.Where(id=>id!=waitingId)) &&
            t.FactoryTransfers.Where(r=>r.Location==ProductLocation.Fanuc).Select(r=>r.Id).SequenceEqual(survivors) &&
            !t.FactoryTransfers.Any(r=>r.Id==waitingId) && !t.FactoryTransfers.Any(r=>r.Id==mainId && r.Location==ProductLocation.Fanuc),"Removed IDs were fed/classified again or surviving FIFO order changed.");
        var slots=survivors.Select(t.FactoryStorageSlot).ToArray();Require(slots.All(s=>s!=null) && slots.Distinct().Count()==2,"Surviving reservations overlap or disappeared.");
        foreach(string id in survivors)
        {
            Require(t.TryGetItem(id,out var item),"Surviving original missing.");Require(t.TryGet(id,out var r),"Surviving record missing.");
            Require(r.Location==ProductLocation.OutputA && item.Owner==null && Vector3.Distance(item.Body.position,t.FactoryStorageSlot(id).position)<=RobotGripper.PositionToleranceMetres &&
                t.FactoryTransfers.Count(receipt=>receipt.Id==id && receipt.Location==ProductLocation.OutputA)==1,"Surviving original was not completed once at its reserved slot.");
        }
        await Task.Delay(200);Require(root.Q<Label>(className:"factory-progress").text.Contains("손실 확정 2"),"HUD lost count not updated.");
        var report=new {passed=true,registered=4,completed=2,confirmedLost=2,resident=0,uncertain=0,waitingId,mainId,confirmations,
            waitingMiddleOrderPreserved=true,mainFifoRemovalPreservedOthers=true,previousLossHistoryPreserved=true,lostIdsNotProcessedAgain=true,
            survivingFifoAndCompletionOnce=true,slots=slots.Select(s=>s.name).ToArray(),directUiCheck="skipped by user",uiStateRead=true,uiCallbacksInvoked=false,inputInjected=false,buttonClicked=false};
        Directory.CreateDirectory("Logs/SingleProcess");File.WriteAllText("Logs/SingleProcess/queued-loss-verification.json",JsonConvert.SerializeObject(report,Formatting.Indented));return report;

        async Task Confirm(string id,ProductLocation location,int lostCount)
        {
            Require(t.TryGet(id,out var selected),"Selected record missing.");Require(selected.Location==location && t.TryGetItem(id,out _),"Wrong selected queue phase.");
            t.TryGetItem(id,out var item);Require(item.Owner==null && t.FactoryStorageSlot(id)==null,"Queued original was held or already reserved.");
            UnityEngine.Object.Destroy(item.gameObject);await Task.Delay(200);
            Require(item==null && c.IsFaulted && t.IsFaulted && t.FactoryUncertainCount==1,"Destroyed queue original not faulted/uncertain.");
            string others=OtherState(id);var records=t.Snapshot().Where(r=>r.Id!=id).ToArray();
            var waiting=t.WaitingSnapshot().ToArray();var main=t.FactoryMainSnapshot();var branches=Enum.GetValues(typeof(ProductDestination)).Cast<ProductDestination>().Select(t.FactoryBranchSnapshot).ToArray();
            int transfers=t.FactoryTransfers.Count,materials=t.FactoryMaterialReceipts.Count,jobs=Jobs().Length;string fault=c.LastError,trackerFault=t.FaultReason;var oldRecovery=c.LastRecoveryUtc;
            Require(!t.TryConfirmDestroyedLoss(id,location==ProductLocation.Waiting?ProductLocation.Input:ProductLocation.Handoff,"wrong expected queue",out _) &&
                !t.TryConfirmDestroyedLoss(selected," ",out _) && OtherState(id)==others,"Queue state/reason rejection changed other work.");
            if(lostCount==2)
            {
                Require(t.TryGet(waitingId,out var oldLoss),"Previous loss missing.");
                Require(!t.TryConfirmDestroyedLoss(oldLoss,"overwrite previous loss",out _),"Previous terminal loss was editable.");
            }
            string reason=location+" 원본 GameObject 삭제와 FIFO 확인";
            Require(t.CanConfirmDestroyedLoss(selected,reason,out error),error);Require(OtherState(id)==others,"Readiness query changed remaining work.");
            Require(t.TryConfirmDestroyedLoss(selected,reason,out error),error);await Task.Delay(200);
            Require(t.TryGet(id,out var loss),"Lost record missing.");
            Require(loss.Location==ProductLocation.Lost && loss.LostFrom==location && loss.LossReason==reason && t.FactoryLostCount==lostCount && t.FactoryUncertainCount==0 &&
                t.Count==t.FactoryCompletedCount+t.FactoryLostCount+t.FactoryResidentCount+t.FactoryUncertainCount && c.IsFaulted && t.IsFaulted &&
                c.LastError==fault && t.FaultReason==trackerFault && c.LastRecoveryUtc==oldRecovery && OtherState(id)==others && t.FactoryStorageSlot(id)==null &&
                t.FactoryTransfers.Count==transfers && t.FactoryMaterialReceipts.Count==materials &&
                t.WaitingSnapshot().SequenceEqual(waiting.Where(queued=>queued!=id)) && t.FactoryMainSnapshot().SequenceEqual(main.Where(queued=>queued!=id)) &&
                Enum.GetValues(typeof(ProductDestination)).Cast<ProductDestination>().All(d=>t.FactoryBranchSnapshot(d).SequenceEqual(branches[(int)d])) &&
                records.All(r=>t.TryGet(r.Id,out var current) && ReferenceEquals(r,current)),"Queue loss changed history/other work, left occupancy or acknowledged fault.");
            Require(!t.TryConfirmDestroyedLoss(selected,"stale",out _) && !t.TryConfirmDestroyedLoss(loss,"duplicate",out _),"Stale/duplicate loss accepted.");
            Require(c.TryAcknowledgeFault("대기/주 레일 원본 손실 확정과 남은 실물/작업 확인",out error),error);await Task.Delay(200);
            Require(c.State==CellRunState.Paused && !t.IsFaulted && OtherState(id)==others && t.FactoryLostCount==lostCount,"Acknowledgement rewound other work or auto-resumed.");
            confirmations.Add(new {id,source=location.ToString(),retainedOtherJobs=jobs,waitingBefore=waiting,waitingAfter=t.WaitingSnapshot(),mainBefore=main,mainAfter=t.FactoryMainSnapshot(),lostCount});
        }
        object[] Jobs()
        {
            var flags=BindingFlags.Instance|BindingFlags.NonPublic;var type=c.GetType();
            return new[]{type.GetField("supply",flags).GetValue(c),type.GetField("sorter",flags).GetValue(c)}.Concat(((Array)type.GetField("packers",flags).GetValue(c)).Cast<object>()).Where(j=>j!=null).ToArray();
        }
        string OtherState(string target)=>JsonConvert.SerializeObject(new {
            jobs=Jobs().Select(j=>new {identity=j.GetHashCode(),step=j.GetType().GetProperty("Step").GetValue(j)}),
            robots=new[]{l.SupplyRobot.GetComponent<RobotGripper>(),l.Classifier.GetComponent<RobotGripper>()}.Concat(l.Branches.Select(b=>b.Robot.GetComponent<RobotGripper>())).Select(g=>new {held=g.HeldItem?.ProductId,joints=g.Fanuc!=null?g.Fanuc.Joints.Select(j=>j.CurrentPosition).ToArray():new[]{g.Scara.Axis1.CurrentPosition,g.Scara.Axis2.CurrentPosition,g.Scara.Axis3.CurrentPosition,g.Scara.Axis4.CurrentPosition}}),
            products=t.Snapshot().Where(r=>r.Id!=target).Select(r=>{t.TryGetItem(r.Id,out var body);return new {r.Id,r.Location,r.LostFrom,r.LossReason,owner=body!=null?body.Owner?.GetInstanceID():null,
                pose=body!=null?new[]{body.Body.position.x,body.Body.position.y,body.Body.position.z,body.Body.rotation.x,body.Body.rotation.y,body.Body.rotation.z,body.Body.rotation.w}:null,slot=t.FactoryStorageSlot(r.Id)?.GetInstanceID(),travel=Travel(r.Id)};})});
        object Travel(string id)
        {
            var runs=(IDictionary)typeof(CellProductTracker).GetField("factoryRuns",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(t);var run=runs[id];var type=run.GetType();
            return new {released=type.GetField("Released").GetValue(run),distance=type.GetField("Distance").GetValue(run),shipped=type.GetField("Shipped").GetValue(run)};
        }
        async Task Until(Func<bool> condition,int seconds)
        {
            var start=DateTime.UtcNow;
            while(!condition()){Require(!c.IsFaulted && !t.IsFaulted,c.LastError??t.FaultReason);Require(!c.Completed && (DateTime.UtcNow-start).TotalSeconds<seconds,"Queue checkpoint timeout.");await Task.Delay(1);}
        }
    }
    private static void Require(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
}
