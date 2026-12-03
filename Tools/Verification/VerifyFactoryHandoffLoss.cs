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

public static class VerifyFactoryHandoffLoss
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
        var root=c.GetComponent<UIDocument>().rootVisualElement;var evidence=new List<object>();
        Require(!c.Started && c.IsBatch && t.Count==0 && l.InitialStock.Count==4,"Use untouched four-product fixture.");
        Require(c.TryExecute(CellRunCommand.Start,out var error),error);var ids=t.Snapshot().Select(r=>r.Id).ToArray();string assigned=ids[0],unassigned=ids[1];
        var bSlots=l.GetBranch(FactoryProductKind.PlasticBox).StorageSlots.ToArray();SetSlots(FactoryProductKind.PlasticBox,Array.Empty<Transform>());
        Transform releasedSlot=null;
        try
        {
            await Until(()=>t.TryGet(assigned,out var r) && r.Location==ProductLocation.Handoff && Sorter()!=null && Step(Sorter())==2,50);
            Require(c.TryExecute(CellRunCommand.Pause,out error),error);releasedSlot=t.FactoryStorageSlot(assigned);
            Require(releasedSlot!=null,"Classifier did not reserve the original destination.");
            await Confirm(assigned,true);
            Require(c.TryExecute(CellRunCommand.Resume,out error),error);
            await Until(()=>t.HandoffProductId==unassigned && Sorter()==null && c.ClassifierWaitReason!=null,45);
            Require(c.TryExecute(CellRunCommand.Pause,out error),error);await Confirm(unassigned,false);
        }
        finally{SetSlots(FactoryProductKind.PlasticBox,bSlots);}
        Require(c.TryExecute(CellRunCommand.Resume,out error),error);await Until(()=>c.Completed,70);
        var survivors=ids.Skip(2).ToArray();
        Require(t.Count==4 && t.FactoryCompletedCount==2 && t.FactoryLostCount==2 && t.FactoryResidentCount==0 && t.FactoryUncertainCount==0 && c.ActiveJobCount==0 &&
            t.HandoffProductId==null && t.FactoryMainCount==0 && t.WaitingSnapshot().Count==0 && Enum.GetValues(typeof(ProductDestination)).Cast<ProductDestination>().All(d=>t.FactoryBranchSnapshot(d).Length==0),"Handoff-loss run failed conservation/drain.");
        Require(t.FactoryTransfers.Where(r=>r.Location==ProductLocation.Fanuc).Select(r=>r.Id).SequenceEqual(survivors) &&
            !t.FactoryTransfers.Any(r=>(r.Id==assigned || r.Id==unassigned) && r.Location==ProductLocation.Fanuc),"Lost originals were gripped/classified or surviving FIFO changed.");
        foreach(string id in survivors)
        {
            Require(t.TryGetItem(id,out var item),"Surviving original missing.");Require(t.TryGet(id,out var r),"Surviving record missing.");var slot=t.FactoryStorageSlot(id);
            Require(slot!=null && item.Owner==null && Vector3.Distance(item.Body.position,slot.position)<=RobotGripper.PositionToleranceMetres &&
                t.FactoryTransfers.Count(receipt=>receipt.Id==id && receipt.Location==r.Location)==1 && (r.Location==ProductLocation.OutputA || r.Location==ProductLocation.OutputC),"Surviving original not completed once at reserved destination.");
        }
        Require(t.FactoryStorageSlot(ids[3])==releasedSlot && c.FactoryJobTerminations.Count==1,"Freed original slot was not reused or normal jobs were logged as terminated.");
        await Task.Delay(200);Require(root.Q<Label>(className:"factory-progress").text.Contains("손실 확정 2"),"HUD did not preserve separate lost count.");
        var report=new {passed=true,registered=4,completed=2,confirmedLost=2,resident=0,uncertain=0,assigned,unassigned,evidence,
            terminatedJobs=c.FactoryJobTerminations.Select(r=>new {r.ProductId,r.RobotId,r.Step,r.Reason,r.ObservedUtc}).ToArray(),
            disabledOriginalAndDisconnectedReservationRejected=true,staleAndDuplicateRejected=true,onlyDeletedPregripJobTerminated=true,
            otherWorkJointsOwnersFifosAndHistoryPreserved=true,separateAcknowledgementPaused=true,lostOriginalsNeverGripped=true,
            returnedSlotReused=releasedSlot.name,directUiCheck="skipped by user",uiStateRead=true,uiCallbacksInvoked=false,inputInjected=false,buttonClicked=false};
        Directory.CreateDirectory("Logs/SingleProcess");File.WriteAllText("Logs/SingleProcess/handoff-loss-verification.json",JsonConvert.SerializeObject(report,Formatting.Indented));return report;

        async Task Confirm(string id,bool hasJob)
        {
            Require(t.TryGet(id,out var selected),"Selected record missing.");Require(t.TryGetItem(id,out var item),"Original missing.");
            var job=Sorter();var slot=t.FactoryStorageSlot(id);
            Require(selected.Location==ProductLocation.Handoff && item.Owner==null && (hasJob?job!=null && Step(job)==2 && slot!=null:job==null && slot==null),"Wrong Handoff fixture.");
            if(hasJob)
            {
                item.gameObject.SetActive(false);await Task.Delay(120);
                Require(!t.TryConfirmDestroyedLoss(selected,"disabled original",out _) && ReferenceEquals(job,Sorter()) && c.FactoryJobTerminations.Count==0,"Existing original caused retained job termination.");
                item.gameObject.SetActive(true);await Task.Delay(120);
                Require(c.IsFaulted && t.FactoryUncertainCount==1 && !t.TryConfirmDestroyedLoss(selected,"original returned",out _),"Original restoration cleared fault/confirmed loss.");
            }
            UnityEngine.Object.Destroy(item.gameObject);await Task.Delay(180);
            Require(item==null && c.IsFaulted && t.IsFaulted && t.FactoryUncertainCount==1,"Deleted Handoff original not uncertain.");
            string others=OtherState(id,item);var before=t.Snapshot().Where(r=>r.Id!=id).ToArray();var main=t.FactoryMainSnapshot();var waiting=t.WaitingSnapshot().ToArray();
            var branches=Enum.GetValues(typeof(ProductDestination)).Cast<ProductDestination>().Select(t.FactoryBranchSnapshot).ToArray();
            int jobs=Jobs().Length,receipts=t.FactoryTransfers.Count,materials=t.FactoryMaterialReceipts.Count,terminated=c.FactoryJobTerminations.Count;
            string fault=c.LastError,trackerFault=t.FaultReason;var oldRecovery=c.LastRecoveryUtc;
            Require(!t.TryConfirmDestroyedLoss(id,ProductLocation.Fanuc,"wrong source",out _) && !t.TryConfirmDestroyedLoss(selected," ",out _),"Wrong source/empty reason accepted.");
            if(hasJob)
            {
                var slots=l.GetBranch(FactoryProductKind.Carton).StorageSlots.ToArray();SetSlots(FactoryProductKind.Carton,slots.Where(s=>s!=slot).ToArray());
                try{Require(!t.TryConfirmDestroyedLoss(selected,"disconnected reservation",out _) && ReferenceEquals(job,Sorter()) && c.FactoryJobTerminations.Count==terminated && t.HandoffProductId==id && t.FactoryMainSnapshot().SequenceEqual(main) && OtherState(id,item)==others,"Invalid reservation partially ended job or cleared Handoff/FIFO.");}
                finally{SetSlots(FactoryProductKind.Carton,slots);}
            }
            string reason="Handoff 원본 삭제·미집기·F01 작업/예약 확인";var start=DateTime.UtcNow;
            Require(t.CanConfirmDestroyedLoss(selected,reason,out error),error);Require(OtherState(id,item)==others && (hasJob?ReferenceEquals(job,Sorter()):Sorter()==null),"Readiness query ended retained work.");
            Require(t.TryConfirmDestroyedLoss(selected,reason,out error),error);await Task.Delay(200);
            Require(t.TryGet(id,out var loss),"Loss record missing.");
            Require(loss.Location==ProductLocation.Lost && loss.LostFrom==ProductLocation.Handoff && loss.LossReason==reason && c.IsFaulted && t.IsFaulted &&
                c.LastError==fault && t.FaultReason==trackerFault && c.LastRecoveryUtc==oldRecovery && t.FactoryUncertainCount==0 &&
                Jobs().Length==jobs-(hasJob?1:0) && Sorter()==null && t.HandoffProductId==null && t.FactoryStorageSlot(id)==null &&
                t.FactoryMainSnapshot().SequenceEqual(main.Where(queued=>queued!=id)) && t.WaitingSnapshot().SequenceEqual(waiting) &&
                Enum.GetValues(typeof(ProductDestination)).Cast<ProductDestination>().All(d=>t.FactoryBranchSnapshot(d).SequenceEqual(branches[(int)d])) &&
                t.FactoryTransfers.Count==receipts && t.FactoryMaterialReceipts.Count==materials && OtherState(id,item)==others &&
                before.All(r=>t.TryGet(r.Id,out var current) && ReferenceEquals(r,current)) && c.FactoryJobTerminations.Count==terminated+(hasJob?1:0),"Loss did not atomically remove only target job/Handoff/FIFO/slot or altered other work/history/fault.");
            if(hasJob)
            {
                var audit=c.FactoryJobTerminations.Last();Require(audit.ProductId==id && audit.Step==2 && audit.RobotId==l.Classifier.name && audit.Reason==reason && audit.ObservedUtc>=start,"Termination receipt lost original ID/robot/stage/reason/time.");
            }
            Require(!t.TryConfirmDestroyedLoss(selected,"stale",out _) && !t.TryConfirmDestroyedLoss(loss,"duplicate",out _) && c.FactoryJobTerminations.Count==terminated+(hasJob?1:0),"Duplicate request appended termination receipt.");
            Require(c.TryAcknowledgeFault("Handoff 원본 손실/작업 종료 이력과 남은 공정 확인",out error),error);await Task.Delay(200);
            Require(c.State==CellRunState.Paused && !t.IsFaulted && OtherState(id,item)==others,"Acknowledgement moved/recreated other work or auto-resumed.");
            evidence.Add(new {id,hadClassifierJob=hasJob,terminatedStage=hasJob?(int?)2:null,otherJobs=jobs-(hasJob?1:0),mainBefore=main,mainAfter=t.FactoryMainSnapshot(),lostCount=t.FactoryLostCount});
        }
        object Sorter()=>c.GetType().GetField("sorter",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(c);
        int Step(object job)=>(int)job.GetType().GetProperty("Step").GetValue(job);
        object[] Jobs()
        {
            var flags=BindingFlags.Instance|BindingFlags.NonPublic;var type=c.GetType();
            return new[]{type.GetField("supply",flags).GetValue(c),Sorter()}.Concat(((Array)type.GetField("packers",flags).GetValue(c)).Cast<object>()).Where(j=>j!=null).ToArray();
        }
        string OtherState(string target,GrippableItem original)=>JsonConvert.SerializeObject(new {
            jobs=Jobs().Where(j=>!ReferenceEquals(j.GetType().GetProperty("Item").GetValue(j),original)).Select(j=>new {identity=j.GetHashCode(),step=Step(j)}),
            robots=new[]{l.SupplyRobot.GetComponent<RobotGripper>(),l.Classifier.GetComponent<RobotGripper>()}.Concat(l.Branches.Select(b=>b.Robot.GetComponent<RobotGripper>())).Select(g=>new {held=g.HeldItem?.ProductId,joints=g.Fanuc!=null?g.Fanuc.Joints.Select(j=>j.CurrentPosition).ToArray():new[]{g.Scara.Axis1.CurrentPosition,g.Scara.Axis2.CurrentPosition,g.Scara.Axis3.CurrentPosition,g.Scara.Axis4.CurrentPosition}}),
            products=t.Snapshot().Where(r=>r.Id!=target).Select(r=>{t.TryGetItem(r.Id,out var body);return new {r.Id,r.Location,r.LostFrom,r.LossReason,owner=body!=null?body.Owner?.GetInstanceID():null,
                pose=body!=null?new[]{body.Body.position.x,body.Body.position.y,body.Body.position.z,body.Body.rotation.x,body.Body.rotation.y,body.Body.rotation.z,body.Body.rotation.w}:null,slot=t.FactoryStorageSlot(r.Id)?.GetInstanceID()};})});
        void SetSlots(FactoryProductKind kind,Transform[] slots)
        {
            var fields=new SerializedObject(l);int index=l.Branches.ToList().FindIndex(b=>b.Kind==kind);var array=fields.FindProperty("branches").GetArrayElementAtIndex(index).FindPropertyRelative("storageSlots");array.arraySize=slots.Length;
            for(int i=0;i<slots.Length;i++)array.GetArrayElementAtIndex(i).objectReferenceValue=slots[i];fields.ApplyModifiedPropertiesWithoutUndo();
        }
        async Task Until(Func<bool> condition,int seconds)
        {
            var start=DateTime.UtcNow;
            while(!condition()){Require(!c.IsFaulted && !t.IsFaulted,c.LastError??t.FaultReason);Require(!c.Completed && (DateTime.UtcNow-start).TotalSeconds<seconds,"Handoff checkpoint timeout.");await Task.Delay(1);}
        }
    }
    private static void Require(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
}
