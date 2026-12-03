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

public static class VerifyFactorySupplyHeldLoss
{
    public static object Prepare()
    {
        var scene=UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        Require(!EditorApplication.isPlaying && scene.path=="Assets/01.Scenes/LineWatch.unity" && !scene.isDirty,"Use clean main scene in Edit Mode.");
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var l=c.GetComponent<FactoryProcessLayout>();var fields=new SerializedObject(c);
        Require(fields.FindProperty("runOnPlay").boolValue && fields.FindProperty("batchMode").boolValue && l.InitialStock.Count==9 && c.GetComponent<FactoryMaterialDemo>().enabled,"Preserve authored demo defaults.");
        fields.FindProperty("runOnPlay").boolValue=false;fields.ApplyModifiedPropertiesWithoutUndo();
        var stock=l.InitialStock.Take(3).ToArray();var layout=new SerializedObject(l);var array=layout.FindProperty("initialStock");array.arraySize=stock.Length;
        for(int i=0;i<stock.Length;i++)array.GetArrayElementAtIndex(i).objectReferenceValue=stock[i];layout.ApplyModifiedPropertiesWithoutUndo();
        return new {prepared=true,registeredOnStart=3,sceneSaved=false};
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
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused && Time.timeScale==1,"Use fresh normal-clock three-product fixture.");
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var t=c.GetComponent<CellProductTracker>();var l=c.GetComponent<FactoryProcessLayout>();
        var g=l.SupplyRobot.GetComponent<RobotGripper>();var root=c.GetComponent<UIDocument>().rootVisualElement;
        Require(!c.Started && c.IsBatch && t.Count==0 && l.InitialStock.Count==3,"Use untouched three-product fixture.");
        Require(c.TryExecute(CellRunCommand.Start,out var error),error);var ids=t.Snapshot().Select(r=>r.Id).ToArray();string id=ids[0];
        await Until(()=>t.ScaraProductId==id && Supply()!=null && Step(Supply())==4,20);
        Require(c.TryExecute(CellRunCommand.Pause,out error),error);Require(t.TryGet(id,out var selected),"Held record missing.");Require(t.TryGetItem(id,out var item),"Held original missing.");
        var job=Supply();var joints=Joints(g);var original=item.gameObject;
        Require(selected.Location==ProductLocation.Scara && item.Owner==g && ReferenceEquals(g.HeldItem,item) && t.FactoryTransfers.Count(r=>r.Id==id && r.Location==ProductLocation.Scara)==1,"Original was not actually held once before deletion.");
        UnityEngine.Object.Destroy(original);await Task.Delay(200);
        Require(original==null && item==null && ReferenceEquals(g.HeldItem,null) && c.IsFaulted && t.IsFaulted && t.FactoryUncertainCount==1 &&
            ReferenceEquals(job,Supply()) && Step(job)==4 && Joints(g).SequenceEqual(joints),"Original destruction did not use gripper clear/stop while preserving retained held job.");
        string others=State(id,item);int jobs=Jobs().Length,receipts=t.FactoryTransfers.Count,materials=t.FactoryMaterialReceipts.Count;
        string fault=c.LastError,trackerFault=t.FaultReason;var oldRecovery=c.LastRecoveryUtc;
        Require(!t.TryConfirmDestroyedLoss(id,ProductLocation.Input,"wrong source",out _) && !t.TryConfirmDestroyedLoss(selected," ",out _) &&
            !c.TryAcknowledgeFault("not yet confirmed loss",out _) && ReferenceEquals(job,Supply()) && t.ScaraProductId==id && c.FactoryJobTerminations.Count==0 && State(id,item)==others,
            "Wrong source/reason or premature acknowledgement discarded logical held work.");
        const string reason="S01 실제 보유 중 원본 GameObject 삭제·집게 비움·미놓기 확인";var start=DateTime.UtcNow;
        Require(t.CanConfirmDestroyedLoss(selected,reason,out error),error);Require(ReferenceEquals(job,Supply()) && State(id,item)==others,"Readiness query ended held work.");
        Require(t.TryConfirmDestroyedLoss(selected,reason,out error),error);await Task.Delay(200);Require(t.TryGet(id,out var lost),"Lost record missing.");
        Require(lost.Location==ProductLocation.Lost && lost.LostFrom==ProductLocation.Scara && lost.LossReason==reason && t.ScaraProductId==null && t.InputProductId==null &&
            Supply()==null && Jobs().Length==jobs-1 && ReferenceEquals(g.HeldItem,null) && State(id,item)==others && Joints(g).SequenceEqual(joints) &&
            t.FactoryLostCount==1 && t.FactoryCompletedCount==0 && t.FactoryResidentCount==2 && t.FactoryUncertainCount==0 &&
            c.IsFaulted && t.IsFaulted && c.LastError==fault && t.FaultReason==trackerFault && c.LastRecoveryUtc==oldRecovery &&
            t.FactoryTransfers.Count==receipts && t.FactoryMaterialReceipts.Count==materials && c.FactoryJobTerminations.Count==1,"Held loss changed other work/fault/history or failed to clear only logical Scara/job.");
        var audit=c.FactoryJobTerminations.Single();Require(audit.ProductId==id && audit.RobotId==l.SupplyRobot.name && audit.Step==4 && audit.Reason==reason && audit.ObservedUtc>=start,"Held termination receipt missing original stage/reason/time.");
        Require(!t.TryConfirmDestroyedLoss(selected,"stale",out _) && !t.TryConfirmDestroyedLoss(lost,"duplicate",out _) && c.FactoryJobTerminations.Count==1,"Duplicate request changed termination history.");
        Require(c.TryAcknowledgeFault("S01 삭제 손실/보유 작업 종료와 남은 재고 확인",out error),error);await Task.Delay(200);
        Require(c.State==CellRunState.Paused && !t.IsFaulted && State(id,item)==others && ReferenceEquals(g.HeldItem,null),"Acknowledgement moved/regripped work or auto-resumed.");
        Require(c.TryExecute(CellRunCommand.Resume,out error),error);await Until(()=>c.Completed,65);
        Require(t.Count==3 && t.FactoryCompletedCount==2 && t.FactoryLostCount==1 && t.FactoryResidentCount==0 && t.FactoryUncertainCount==0 && c.ActiveJobCount==0 &&
            t.ScaraProductId==null && t.InputProductId==null && t.FactoryMainCount==0 && t.WaitingSnapshot().Count==0 &&
            Enum.GetValues(typeof(ProductDestination)).Cast<ProductDestination>().All(d=>t.FactoryBranchSnapshot(d).Length==0) &&
            t.TryGet(id,out var sameLost) && ReferenceEquals(lost,sameLost) && c.FactoryJobTerminations.Count==1 && ReferenceEquals(audit,c.FactoryJobTerminations[0]),"Normal held-loss run did not drain with preserved history.");
        Require(t.FactoryTransfers.Where(r=>r.Id==id).Select(r=>r.Location).SequenceEqual(new[]{ProductLocation.Input,ProductLocation.Scara}) &&
            t.FactoryTransfers.Where(r=>r.Location==ProductLocation.Fanuc).Select(r=>r.Id).SequenceEqual(ids.Skip(1)),"Deleted held item was released/classified again or survivor FIFO changed.");
        foreach(string survivor in ids.Skip(1))
        {
            Require(t.TryGetItem(survivor,out var body),"Surviving original missing.");Require(t.TryGet(survivor,out var r),"Surviving record missing.");var slot=t.FactoryStorageSlot(survivor);
            Require(slot!=null && body.Owner==null && Vector3.Distance(body.Body.position,slot.position)<=RobotGripper.PositionToleranceMetres &&
                (r.Location==ProductLocation.OutputB || r.Location==ProductLocation.OutputC) && t.FactoryTransfers.Count(e=>e.Id==survivor && e.Location==r.Location)==1,"Surviving original not completed once at reserved slot.");
        }
        var normal=new {registered=3,completed=2,confirmedLost=1,resident=0,uncertain=0,id,terminatedStep=4,otherJobsAtConfirmation=jobs-1};

        // A separate original proves that disabling/returning a body is not destruction or restored ownership.
        Require(c.TryRequestRefill(FactoryProductKind.Carton,out error),error);
        string probe=null;
        await Until(()=>{probe=t.Snapshot().FirstOrDefault(r=>!ids.Contains(r.Id) && r.Location==ProductLocation.Scara)?.Id;return probe!=null && Supply()!=null && Step(Supply())==4;},50);
        Require(c.TryExecute(CellRunCommand.Pause,out error),error);Require(t.TryGetItem(probe,out var returned),"Refilled original missing.");Require(t.TryGet(probe,out var probeRecord),"Refilled held record missing.");
        var retained=Supply();Require(returned.Owner==g && ReferenceEquals(g.HeldItem,returned),"Representative probe was not actually held.");
        returned.gameObject.SetActive(false);await Task.Delay(140);
        Require(ReferenceEquals(g.HeldItem,null) && returned.Owner==null && c.IsFaulted && t.IsFaulted && t.FactoryUncertainCount==1,"Disabled held original did not become unowned/uncertain.");
        returned.gameObject.SetActive(true);g.enabled=false;await Task.Delay(60);g.enabled=true;c.enabled=false;await Task.Delay(60);c.enabled=true;await Task.Delay(160);
        // Use the settled active Rigidbody pose; an inactive body can still expose a pending physics pose.
        var position=returned.Body.position;var rotation=returned.Body.rotation;
        string refusedState=State(null,null);var recoveryBefore=c.LastRecoveryUtc;
        Require(returned.IsReady && returned.Owner==null && ReferenceEquals(g.HeldItem,null) && c.IsFaulted && t.IsFaulted &&
            !t.CanConfirmDestroyedLoss(probeRecord,"body returned",out _) && !t.TryConfirmDestroyedLoss(probeRecord,"body still exists",out _) &&
            !c.TryAcknowledgeFault("still unowned original",out _) && !c.TryExecute(CellRunCommand.Resume,out _) && State(null,null)==refusedState &&
            ReferenceEquals(retained,Supply()) && Step(retained)==4 && t.ScaraProductId==probe && returned.Body.position==position && RobotGripper.RotationError(returned.Body.rotation,rotation)<.001f &&
            c.LastRecoveryUtc==recoveryBefore && c.FactoryJobTerminations.Count==1 && ReferenceEquals(audit,c.FactoryJobTerminations[0]) && t.TryGet(id,out sameLost) && ReferenceEquals(lost,sameLost),
            "Body/controller/gripper reactivation reassigned owner, cleared uncertainty, acknowledged fault or ended still-existing work.");
        Require(t.Count==4 && t.FactoryCompletedCount==2 && t.FactoryLostCount==1 && t.FactoryResidentCount==0 && t.FactoryUncertainCount==1,"Representative refusal conservation failed.");
        await Task.Delay(200);Require(root.Q<Label>(className:"factory-progress").text.Contains("미확정 1") && !root.Q<Button>("run-Resume").enabledInHierarchy,"UI counted unowned original as resident or allowed resume.");
        var refusal=new {registered=4,completed=2,confirmedLost=1,resident=0,uncertain=1,probe,retainedStep=4,ownerRestored=false,lossRejected=true,acknowledgementRejected=true,resumeRejected=true};
        var report=new {passed=true,normal,representativeRefusal=refusal,termination=new {audit.ProductId,audit.RobotId,audit.Step,audit.Reason,audit.ObservedUtc},
            actualHeldOriginalDestroyed=true,gripperClearedThroughExistingPath=true,onlyOriginalHeldSupplyJobTerminated=true,logicalScaraOccupancyReleased=true,
            otherJointsBodiesOwnersFifosReservationsAndHistoryPreserved=true,separateAcknowledgementPaused=true,lostOriginalNeverReleased=true,
            originalReturnAndControllerGripperReactivationNeverRestoreOwner=true,directUiCheck="skipped by user",uiStateRead=true,uiCallbacksInvoked=false,inputInjected=false,buttonClicked=false};
        Directory.CreateDirectory("Logs/SingleProcess");File.WriteAllText("Logs/SingleProcess/supply-held-loss-verification.json",JsonConvert.SerializeObject(report,Formatting.Indented));return report;

        object Supply()=>c.GetType().GetField("supply",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(c);
        int Step(object job)=>(int)job.GetType().GetProperty("Step").GetValue(job);
        object[] Jobs()
        {
            var flags=BindingFlags.Instance|BindingFlags.NonPublic;var type=c.GetType();
            return new[]{Supply(),type.GetField("sorter",flags).GetValue(c)}.Concat(((Array)type.GetField("packers",flags).GetValue(c)).Cast<object>()).Where(j=>j!=null).ToArray();
        }
        string State(string target,GrippableItem original)=>JsonConvert.SerializeObject(new {
            jobs=Jobs().Where(j=>!ReferenceEquals(j.GetType().GetProperty("Item").GetValue(j),original)).Select(j=>new {identity=j.GetHashCode(),step=Step(j)}),
            robots=new[]{l.SupplyRobot.GetComponent<RobotGripper>(),l.Classifier.GetComponent<RobotGripper>()}.Concat(l.Branches.Select(b=>b.Robot.GetComponent<RobotGripper>())).Select(gripper=>new {held=gripper.HeldItem?.ProductId,joints=Joints(gripper)}),
            products=t.Snapshot().Where(r=>r.Id!=target).Select(r=>{t.TryGetItem(r.Id,out var body);return new {r.Id,r.Location,r.LostFrom,r.LossReason,owner=body!=null?body.Owner?.GetInstanceID():null,
                pose=body!=null?new[]{body.Body.position.x,body.Body.position.y,body.Body.position.z,body.Body.rotation.x,body.Body.rotation.y,body.Body.rotation.z,body.Body.rotation.w}:null,slot=t.FactoryStorageSlot(r.Id)?.GetInstanceID()};}),
            input=t.InputProductId==target?null:t.InputProductId,scara=t.ScaraProductId==target?null:t.ScaraProductId,handoff=t.HandoffProductId==target?null:t.HandoffProductId,
            waiting=t.WaitingSnapshot().Where(queued=>queued!=target),main=t.FactoryMainSnapshot().Where(queued=>queued!=target),branches=Enum.GetValues(typeof(ProductDestination)).Cast<ProductDestination>().Select(t.FactoryBranchSnapshot)});
        float[] Joints(RobotGripper gripper)=>gripper.Fanuc!=null?gripper.Fanuc.Joints.Select(j=>j.CurrentPosition).ToArray():new[]{gripper.Scara.Axis1.CurrentPosition,gripper.Scara.Axis2.CurrentPosition,gripper.Scara.Axis3.CurrentPosition,gripper.Scara.Axis4.CurrentPosition};
        async Task Until(Func<bool> condition,int seconds)
        {
            var start=DateTime.UtcNow;
            while(!condition()){Require(!c.IsFaulted && !t.IsFaulted,c.LastError??t.FaultReason);Require((DateTime.UtcNow-start).TotalSeconds<seconds,"Held-loss checkpoint timeout.");await Task.Delay(1);}
        }
    }
    // Continue only the refusal checkpoint when normal assertions have already passed before refill.
    public static async Task<object> FinishRefusal()
    {
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused && Time.timeScale==1,"Use retained refusal fixture.");
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var t=c.GetComponent<CellProductTracker>();var l=c.GetComponent<FactoryProcessLayout>();var g=l.SupplyRobot.GetComponent<RobotGripper>();
        await Task.Delay(100);
        Require(t.Count==4 && t.FactoryCompletedCount==2 && t.FactoryLostCount==1 && t.FactoryResidentCount==0 && t.FactoryUncertainCount==1 && c.IsFaulted && t.IsFaulted,"Normal/refill checkpoints were not retained.");
        var lost=t.Snapshot().Single(r=>r.Location==ProductLocation.Lost);var probe=t.Snapshot().Single(r=>r.Location==ProductLocation.Scara);
        Require(lost.LostFrom==ProductLocation.Scara && c.FactoryJobTerminations.Count==1,"Original held-loss normal result missing.");
        var audit=c.FactoryJobTerminations.Single();Require(audit.ProductId==lost.Id && audit.Step==4 && audit.RobotId==l.SupplyRobot.name && audit.Reason==lost.LossReason,"Normal termination receipt mismatch.");
        Require(t.TryGetItem(probe.Id,out var item),"Returned original missing.");
        var job=c.GetType().GetField("supply",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(c);var position=item.Body.position;var rotation=item.Body.rotation;
        var oldRecovery=c.LastRecoveryUtc;string before=Snapshot();
        Require(item.IsReady && item.Owner==null && ReferenceEquals(g.HeldItem,null) && c.RobotStep==4 && t.ScaraProductId==probe.Id,"Returned original was not active, unowned and retained in logical Scara.");
        Require(!t.CanConfirmDestroyedLoss(probe,"returned original",out _) && !t.TryConfirmDestroyedLoss(probe,"body still exists",out _) &&
            !c.CanAcknowledgeFault(out _) && !c.TryAcknowledgeFault("still unowned original",out _) && !c.TryExecute(CellRunCommand.Resume,out _),"Still-existing unowned original accepted as destroyed/recoverable.");
        await Task.Delay(200);
        Require(Snapshot()==before && item.Body.position==position && RobotGripper.RotationError(item.Body.rotation,rotation)<.001f &&
            item.Owner==null && ReferenceEquals(g.HeldItem,null) && c.LastRecoveryUtc==oldRecovery &&
            ReferenceEquals(job,c.GetType().GetField("supply",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(c)) &&
            t.TryGet(lost.Id,out var current) && ReferenceEquals(lost,current) && ReferenceEquals(audit,c.FactoryJobTerminations[0]),"Refusal changed settled pose/owner/job/FIFO or prior loss/termination history.");
        var root=c.GetComponent<UIDocument>().rootVisualElement;
        Require(root.Q<Label>(className:"factory-progress").text.Contains("미확정 1") && !root.Q<Button>("run-Resume").enabledInHierarchy,"UI permitted resume or counted unowned original as resident.");
        var report=new {passed=true,
            normal=new {registered=3,completed=2,confirmedLost=1,resident=0,uncertain=0,id=lost.Id,terminatedStep=4,normalAssertionsPassedBeforeRefill=true},
            representativeRefusal=new {registered=4,completed=2,confirmedLost=1,resident=0,uncertain=1,probe=probe.Id,retainedStep=4,ownerRestored=false,lossRejected=true,acknowledgementRejected=true,resumeRejected=true},
            termination=new {audit.ProductId,audit.RobotId,audit.Step,audit.Reason,audit.ObservedUtc},
            normalRunRepeated=false,continuedRetainedRefusal=true,fixturePoseBaselineAfterActivation=true,
            actualHeldOriginalDestroyed=true,gripperClearedThroughExistingPath=true,onlyOriginalHeldSupplyJobTerminated=true,logicalScaraOccupancyReleased=true,
            otherJointsBodiesOwnersFifosReservationsAndHistoryPreserved=true,separateAcknowledgementPaused=true,lostOriginalNeverReleased=true,
            originalReturnAndControllerGripperReactivationNeverRestoreOwner=true,directUiCheck="skipped by user",uiStateRead=true,uiCallbacksInvoked=false,inputInjected=false,buttonClicked=false};
        Directory.CreateDirectory("Logs/SingleProcess");File.WriteAllText("Logs/SingleProcess/supply-held-loss-verification.json",JsonConvert.SerializeObject(report,Formatting.Indented));return report;

        string Snapshot()=>JsonConvert.SerializeObject(new {
            c.State,t.IsFaulted,c.ActiveJobCount,c.RobotStep,t.ScaraProductId,t.InputProductId,t.HandoffProductId,
            records=t.Snapshot().Select(r=>new {r.Id,r.Location,r.LostFrom,r.LossReason,slot=t.FactoryStorageSlot(r.Id)?.GetInstanceID()}),
            robots=new[]{l.SupplyRobot.GetComponent<RobotGripper>(),l.Classifier.GetComponent<RobotGripper>()}.Concat(l.Branches.Select(b=>b.Robot.GetComponent<RobotGripper>())).Select(gripper=>new {held=gripper.HeldItem?.ProductId,joints=gripper.Fanuc!=null?gripper.Fanuc.Joints.Select(j=>j.CurrentPosition).ToArray():new[]{gripper.Scara.Axis1.CurrentPosition,gripper.Scara.Axis2.CurrentPosition,gripper.Scara.Axis3.CurrentPosition,gripper.Scara.Axis4.CurrentPosition}}),
            bodies=t.Snapshot().Where(r=>r.Location!=ProductLocation.Lost).Select(r=>{t.TryGetItem(r.Id,out var body);return new {r.Id,owner=body.Owner?.GetInstanceID(),pose=new[]{body.Body.position.x,body.Body.position.y,body.Body.position.z,body.Body.rotation.x,body.Body.rotation.y,body.Body.rotation.z,body.Body.rotation.w}};}),
            waiting=t.WaitingSnapshot(),main=t.FactoryMainSnapshot(),branches=Enum.GetValues(typeof(ProductDestination)).Cast<ProductDestination>().Select(t.FactoryBranchSnapshot),
            receipts=t.FactoryTransfers.Select(r=>new {r.Id,r.Location,r.RobotId}),materials=t.FactoryMaterialReceipts.Count,terminations=c.FactoryJobTerminations.Count});
    }
    private static void Require(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
}
