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
using UnityEngine.UIElements;

public static class VerifyFactoryPackingLoss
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
        Require(c.TryExecute(CellRunCommand.Start,out var error),error);var ids=t.Snapshot().Select(r=>r.Id).ToArray();var pending=new HashSet<string>(ids.Take(3));
        var lostRecords=new Dictionary<string,ProductRecord>();Transform survivorSlot=null;object next=null;
        while(pending.Count>0)
        {
            await Until(()=>{ObserveSlot();next=Jobs().FirstOrDefault(j=>Role(j)==FactoryProcessController.ProcessPhase.Packing && Step(j)==2 && pending.Contains(Item(j).ProductId));return next!=null;},70);
            Require(c.TryExecute(CellRunCommand.Pause,out error),error);var item=Item(next);string id=item.ProductId;
            Require(t.TryGet(id,out var selected),"Selected Outfeed record missing.");var d=selected.Destination;var branch=l.Branches.Single(b=>FactoryProduct.DestinationFor(b.Kind)==d);var g=branch.Robot.GetComponent<RobotGripper>();var slot=t.FactoryStorageSlot(id);
            Require(selected.Location==Outfeed(d) && item.Owner==null && g.HeldItem==null && slot!=null && t.FactoryBranchSnapshot(d).First()==id,"Wrong unheld packing-head fixture.");
            bool representative=d==ProductDestination.A;
            if(representative)
            {
                item.gameObject.SetActive(false);await Task.Delay(120);
                Require(!t.TryConfirmDestroyedLoss(selected,"disabled original",out _) && Jobs().Contains(next) && c.FactoryJobTerminations.Count==lostRecords.Count,"Disabled original terminated packing work.");
                item.gameObject.SetActive(true);await Task.Delay(120);
                Require(c.IsFaulted && t.FactoryUncertainCount==1 && !t.TryConfirmDestroyedLoss(selected,"returned original",out _),"Original restoration auto-cleared fault or loss.");
            }
            UnityEngine.Object.Destroy(item.gameObject);await Task.Delay(180);
            Require(item==null && c.IsFaulted && t.IsFaulted && t.FactoryUncertainCount==1,"Deleted Outfeed original not uncertain.");
            string others=State(id,item);var before=t.Snapshot().Where(r=>r.Id!=id).ToArray();var queues=Enum.GetValues(typeof(ProductDestination)).Cast<ProductDestination>().Select(t.FactoryBranchSnapshot).ToArray();
            var main=t.FactoryMainSnapshot();var waiting=t.WaitingSnapshot().ToArray();int jobs=Jobs().Length,receipts=t.FactoryTransfers.Count,materials=t.FactoryMaterialReceipts.Count,completed=t.FactoryCompletedCount;
            string fault=c.LastError,trackerFault=t.FaultReason;var oldRecovery=c.LastRecoveryUtc;int terminated=c.FactoryJobTerminations.Count;
            if(representative)
            {
                Require(!t.TryConfirmDestroyedLoss(id,Packing(d),"wrong phase",out _) && !t.TryConfirmDestroyedLoss(selected," ",out _),"Wrong phase/reason accepted.");
                var slots=branch.StorageSlots.ToArray();SetSlots(branch.Kind,slots.Where(s=>s!=slot).ToArray());
                try{Require(!t.TryConfirmDestroyedLoss(selected,"disconnected slot",out _) && Jobs().Contains(next) && c.FactoryJobTerminations.Count==terminated && t.FactoryStorageSlot(id)==slot && State(id,item)==others,"Disconnected slot partially terminated work or reassigned reservation.");}
                finally{SetSlots(branch.Kind,slots);}
            }
            string reason=d+" Outfeed 원본 삭제·후단 미집기/FIFO/예약 확인";var start=DateTime.UtcNow;
            Require(t.CanConfirmDestroyedLoss(selected,reason,out error),error);Require(Jobs().Contains(next) && State(id,item)==others,"Readiness query changed packing work.");
            Require(t.TryConfirmDestroyedLoss(selected,reason,out error),error);await Task.Delay(200);Require(t.TryGet(id,out var loss),"Lost record missing.");
            Require(loss.Location==ProductLocation.Lost && loss.LostFrom==Outfeed(d) && loss.LossReason==reason && c.IsFaulted && t.IsFaulted &&
                c.LastError==fault && t.FaultReason==trackerFault && c.LastRecoveryUtc==oldRecovery && !Jobs().Contains(next) && Jobs().Length==jobs-1 &&
                t.FactoryLostCount==lostRecords.Count+1 && t.FactoryUncertainCount==0 && t.FactoryCompletedCount==completed &&
                t.Count==t.FactoryCompletedCount+t.FactoryLostCount+t.FactoryResidentCount+t.FactoryUncertainCount && State(id,item)==others &&
                t.FactoryStorageSlot(id)==null && t.FactoryTransfers.Count==receipts && t.FactoryMaterialReceipts.Count==materials &&
                t.FactoryMainSnapshot().SequenceEqual(main) && t.WaitingSnapshot().SequenceEqual(waiting) &&
                Enum.GetValues(typeof(ProductDestination)).Cast<ProductDestination>().All(dest=>t.FactoryBranchSnapshot(dest).SequenceEqual(queues[(int)dest].Where(queued=>queued!=id))) &&
                before.All(r=>t.TryGet(r.Id,out var current) && ReferenceEquals(r,current)) && c.FactoryJobTerminations.Count==terminated+1,
                "Packing loss changed other work/history/completion/fault or failed to remove only target job/FIFO/slot.");
            var audit=c.FactoryJobTerminations.Last();Require(audit.ProductId==id && audit.RobotId==branch.Robot.name && audit.Step==2 && audit.Reason==reason && audit.ObservedUtc>=start,"Wrong branch/robot termination receipt.");
            Require(!t.TryConfirmDestroyedLoss(selected,"stale",out _) && !t.TryConfirmDestroyedLoss(loss,"duplicate",out _) && c.FactoryJobTerminations.Count==terminated+1,"Duplicate request changed termination history.");
            lostRecords.Add(id,loss);pending.Remove(id);
            Require(c.TryAcknowledgeFault("후단 원본 손실/집기 전 종료와 남은 작업/실물 확인",out error),error);await Task.Delay(200);
            Require(c.State==CellRunState.Paused && !t.IsFaulted && State(id,item)==others && g.HeldItem==null,"Acknowledgement moved/rewound/regripped work or auto-resumed.");
            evidence.Add(new {id,destination=d.ToString(),robot=branch.Robot.name,terminatedStep=2,otherJobs=jobs-1,returnedSlot=slot.name,branchBefore=queues[(int)d],branchAfter=t.FactoryBranchSnapshot(d),completedAtLoss=completed,lostCount=t.FactoryLostCount});
            Require(c.TryExecute(CellRunCommand.Resume,out error),error);
        }
        await Until(()=>{ObserveSlot();return c.Completed;},65);
        string survivor=ids[3];Require(t.TryGetItem(survivor,out var body),"Surviving original missing.");Require(t.TryGet(survivor,out var record),"Surviving record missing.");
        Require(t.Count==4 && t.FactoryCompletedCount==1 && t.FactoryLostCount==3 && t.FactoryResidentCount==0 && t.FactoryUncertainCount==0 && c.ActiveJobCount==0 &&
            t.FactoryMainCount==0 && t.WaitingSnapshot().Count==0 && Enum.GetValues(typeof(ProductDestination)).Cast<ProductDestination>().All(d=>t.FactoryBranchSnapshot(d).Length==0) &&
            lostRecords.All(pair=>t.TryGet(pair.Key,out var current) && ReferenceEquals(pair.Value,current)) && c.FactoryJobTerminations.Count==3 &&
            c.FactoryJobTerminations.Select(r=>r.ProductId).Distinct().Count()==3 && t.FactoryTransfers.Where(r=>r.Location==ProductLocation.Fanuc).Select(r=>r.Id).SequenceEqual(ids),"Packing-loss run failed conservation/drain/history or classifier FIFO.");
        foreach(string lostId in ids.Take(3))Require(!t.FactoryTransfers.Any(r=>r.Id==lostId && (IsPacking(r.Location) || IsOutput(r.Location))),"Lost original was gripped/packed or counted complete.");
        Require(record.Location==ProductLocation.OutputA && survivorSlot!=null && t.FactoryStorageSlot(survivor)==survivorSlot && body.Owner==null &&
            Vector3.Distance(body.Body.position,survivorSlot.position)<=RobotGripper.PositionToleranceMetres && t.FactoryTransfers.Count(r=>r.Id==survivor && r.Location==ProductLocation.PackingA)==1 &&
            t.FactoryTransfers.Count(r=>r.Id==survivor && r.Location==ProductLocation.OutputA)==1,"Survivor reservation changed or final completion duplicated.");
        await Task.Delay(200);Require(root.Q<Label>(className:"factory-progress").text.Contains("손실 확정 3"),"HUD lost count not updated.");
        var report=new {passed=true,registered=4,completed=1,confirmedLost=3,resident=0,uncertain=0,evidence,survivor,survivorSlot=survivorSlot.name,
            terminations=c.FactoryJobTerminations.Select(r=>new {r.ProductId,r.RobotId,r.Step,r.Reason,r.ObservedUtc}).ToArray(),
            allThreeBranchMappingsVerified=true,disabledReturnedOriginalAndDisconnectedSlotRejected=true,staleDuplicateRejected=true,
            onlyOriginalPregripJobsTerminated=true,otherWorkJointsOwnersFifosReservationsAndHistoryPreserved=true,separateAcknowledgementsPaused=true,
            lostOriginalsNeverPackedOrCompleted=true,survivorCompletionOnce=true,directUiCheck="skipped by user",uiStateRead=true,uiCallbacksInvoked=false,inputInjected=false,buttonClicked=false};
        Directory.CreateDirectory("Logs/SingleProcess");File.WriteAllText("Logs/SingleProcess/packing-loss-verification.json",JsonConvert.SerializeObject(report,Formatting.Indented));return report;

        void ObserveSlot(){var slot=t.FactoryStorageSlot(ids[3]);if(slot==null)return;if(survivorSlot==null)survivorSlot=slot;else Require(survivorSlot==slot,"Survivor reservation changed during another product's loss.");}
        object[] Jobs()
        {
            var flags=BindingFlags.Instance|BindingFlags.NonPublic;var type=c.GetType();
            return new[]{type.GetField("supply",flags).GetValue(c),type.GetField("sorter",flags).GetValue(c)}.Concat(((Array)type.GetField("packers",flags).GetValue(c)).Cast<object>()).Where(j=>j!=null).ToArray();
        }
        int Step(object job)=>(int)job.GetType().GetProperty("Step").GetValue(job);
        FactoryProcessController.ProcessPhase Role(object job)=>(FactoryProcessController.ProcessPhase)job.GetType().GetProperty("Role").GetValue(job);
        GrippableItem Item(object job)=>(GrippableItem)job.GetType().GetProperty("Item").GetValue(job);
        string State(string target,GrippableItem original)=>JsonConvert.SerializeObject(new {
            jobs=Jobs().Where(j=>!ReferenceEquals(Item(j),original)).Select(j=>new {identity=j.GetHashCode(),step=Step(j)}),
            robots=new[]{l.SupplyRobot.GetComponent<RobotGripper>(),l.Classifier.GetComponent<RobotGripper>()}.Concat(l.Branches.Select(b=>b.Robot.GetComponent<RobotGripper>())).Select(g=>new {held=g.HeldItem?.ProductId,joints=g.Fanuc!=null?g.Fanuc.Joints.Select(j=>j.CurrentPosition).ToArray():new[]{g.Scara.Axis1.CurrentPosition,g.Scara.Axis2.CurrentPosition,g.Scara.Axis3.CurrentPosition,g.Scara.Axis4.CurrentPosition}}),
            products=t.Snapshot().Where(r=>r.Id!=target).Select(r=>{t.TryGetItem(r.Id,out var item);return new {r.Id,r.Location,r.LostFrom,r.LossReason,owner=item!=null?item.Owner?.GetInstanceID():null,
                pose=item!=null?new[]{item.Body.position.x,item.Body.position.y,item.Body.position.z,item.Body.rotation.x,item.Body.rotation.y,item.Body.rotation.z,item.Body.rotation.w}:null,slot=t.FactoryStorageSlot(r.Id)?.GetInstanceID()};})});
        void SetSlots(FactoryProductKind kind,Transform[] slots)
        {
            var fields=new SerializedObject(l);int index=l.Branches.ToList().FindIndex(b=>b.Kind==kind);var array=fields.FindProperty("branches").GetArrayElementAtIndex(index).FindPropertyRelative("storageSlots");array.arraySize=slots.Length;
            for(int i=0;i<slots.Length;i++)array.GetArrayElementAtIndex(i).objectReferenceValue=slots[i];fields.ApplyModifiedPropertiesWithoutUndo();
        }
        async Task Until(Func<bool> condition,int seconds)
        {
            var start=DateTime.UtcNow;
            while(!condition()){Require(!c.IsFaulted && !t.IsFaulted,c.LastError??t.FaultReason);Require(!c.Completed && (DateTime.UtcNow-start).TotalSeconds<seconds,"Packing loss checkpoint timeout.");await Task.Delay(1);}
        }
    }
    private static ProductLocation Outfeed(ProductDestination d)=>d==ProductDestination.A?ProductLocation.OutfeedA:d==ProductDestination.B?ProductLocation.OutfeedB:ProductLocation.OutfeedC;
    private static ProductLocation Packing(ProductDestination d)=>d==ProductDestination.A?ProductLocation.PackingA:d==ProductDestination.B?ProductLocation.PackingB:ProductLocation.PackingC;
    private static bool IsPacking(ProductLocation p)=>p==ProductLocation.PackingA || p==ProductLocation.PackingB || p==ProductLocation.PackingC;
    private static bool IsOutput(ProductLocation p)=>p==ProductLocation.OutputA || p==ProductLocation.OutputB || p==ProductLocation.OutputC;
    private static void Require(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
}
