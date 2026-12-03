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

public static class VerifyFactoryInputLoss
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
        await Until(()=>t.InputProductId==id && Supply()!=null && Step(Supply())==2,20);
        Require(c.TryExecute(CellRunCommand.Pause,out error),error);Require(t.TryGet(id,out var selected),"Input record missing.");Require(t.TryGetItem(id,out var item),"Original missing.");
        var job=Supply();Require(selected.Location==ProductLocation.Input && item.Owner==null && g.HeldItem==null && t.FactoryStorageSlot(id)==null,"Not an unheld Input fixture.");
        item.gameObject.SetActive(false);await Task.Delay(120);
        Require(!t.TryConfirmDestroyedLoss(selected,"disabled original",out _) && ReferenceEquals(job,Supply()) && c.FactoryJobTerminations.Count==0,"Disabled original caused supply termination.");
        item.gameObject.SetActive(true);await Task.Delay(120);
        Require(c.IsFaulted && t.FactoryUncertainCount==1 && !t.TryConfirmDestroyedLoss(selected,"original returned",out _),"Original return auto-cleared fault/confirmed loss.");
        UnityEngine.Object.Destroy(item.gameObject);await Task.Delay(180);
        Require(item==null && c.IsFaulted && t.IsFaulted && t.FactoryUncertainCount==1,"Deleted Input original not uncertain.");
        string other=State(id,item);int jobs=Jobs().Length,receipts=t.FactoryTransfers.Count,materials=t.FactoryMaterialReceipts.Count;
        string fault=c.LastError,trackerFault=t.FaultReason;var oldRecovery=c.LastRecoveryUtc;
        Require(!t.TryConfirmDestroyedLoss(id,ProductLocation.Scara,"wrong source",out _) && !t.TryConfirmDestroyedLoss(selected," ",out _) &&
            ReferenceEquals(job,Supply()) && State(id,item)==other && t.InputProductId==id && c.FactoryJobTerminations.Count==0,"Source/reason rejection changed retained Input work.");
        const string reason="Input 원본 GameObject 삭제·S01 미집기/작업 확인";var start=DateTime.UtcNow;
        Require(t.CanConfirmDestroyedLoss(selected,reason,out error),error);Require(ReferenceEquals(job,Supply()) && State(id,item)==other,"Readiness query ended supply work.");
        Require(t.TryConfirmDestroyedLoss(selected,reason,out error),error);await Task.Delay(200);Require(t.TryGet(id,out var lost),"Lost record missing.");
        Require(lost.Location==ProductLocation.Lost && lost.LostFrom==ProductLocation.Input && lost.LossReason==reason && t.InputProductId==null && Supply()==null &&
            Jobs().Length==jobs-1 && t.FactoryLostCount==1 && t.FactoryUncertainCount==0 && t.FactoryCompletedCount==0 && t.FactoryResidentCount==2 &&
            c.IsFaulted && t.IsFaulted && c.LastError==fault && t.FaultReason==trackerFault && c.LastRecoveryUtc==oldRecovery && State(id,item)==other &&
            t.FactoryTransfers.Count==receipts && t.FactoryMaterialReceipts.Count==materials && c.FactoryJobTerminations.Count==1,"Input loss changed other work/history/fault or failed to remove only target job/occupancy.");
        var audit=c.FactoryJobTerminations.Single();Require(audit.ProductId==id && audit.RobotId==l.SupplyRobot.name && audit.Step==2 && audit.Reason==reason && audit.ObservedUtc>=start,"Supply termination receipt missing ID/robot/stage/reason/time.");
        Require(!t.TryConfirmDestroyedLoss(selected,"stale",out _) && !t.TryConfirmDestroyedLoss(lost,"duplicate",out _) && c.FactoryJobTerminations.Count==1,"Duplicate loss appended termination receipt.");
        Require(c.TryAcknowledgeFault("Input 원본 손실/공급 작업 종료와 나머지 재고 확인",out error),error);await Task.Delay(200);
        Require(c.State==CellRunState.Paused && !t.IsFaulted && State(id,item)==other,"Acknowledgement moved other state or auto-resumed.");
        Require(c.TryExecute(CellRunCommand.Resume,out error),error);

        // Representative boundary: a later, still-existing original has actually been gripped.
        string heldId=ids[1];await Until(()=>t.InputProductId==heldId,20);Require(t.TryGet(heldId,out var staleInput),"Later Input selection missing.");
        await Until(()=>t.ScaraProductId==heldId && Supply()!=null && Step(Supply())==3,15);
        Require(t.TryGetItem(heldId,out var held),"Held original missing.");Require(t.TryGet(heldId,out var heldRecord),"Held record missing.");var heldJob=Supply();
        Require(held.Owner==g && g.HeldItem==held,"Later item was not physically held.");
        t.enabled=false;await Task.Delay(90);t.enabled=true;await Task.Delay(160);
        string heldState=State(null,null);var recoveryBefore=c.LastRecoveryUtc;
        Require(c.IsFaulted && t.IsFaulted && !t.TryConfirmDestroyedLoss(staleInput,"stale Input after actual grip",out _) &&
            !t.TryConfirmDestroyedLoss(heldRecord,"still-held original",out _) && State(null,null)==heldState && ReferenceEquals(heldJob,Supply()) &&
            held.Owner==g && g.HeldItem==held && c.FactoryJobTerminations.Count==1 && ReferenceEquals(audit,c.FactoryJobTerminations[0]) && c.LastRecoveryUtc==recoveryBefore,
            "Held/stale selection rejection ended work, released owner or changed prior loss/termination history.");
        Require(c.TryAcknowledgeFault("추적기 재활성화와 정상 실제 보유/원래 S01 작업 확인",out error),error);await Task.Delay(200);
        Require(c.State==CellRunState.Paused && !t.IsFaulted && State(null,null)==heldState && held.Owner==g,"Explicit held acknowledgement rewound/regripped later item.");
        Require(c.TryExecute(CellRunCommand.Resume,out error),error);await Until(()=>c.Completed,65);
        Require(t.Count==3 && t.FactoryCompletedCount==2 && t.FactoryLostCount==1 && t.FactoryResidentCount==0 && t.FactoryUncertainCount==0 && c.ActiveJobCount==0 &&
            t.InputProductId==null && t.FactoryMainCount==0 && t.WaitingSnapshot().Count==0 && Enum.GetValues(typeof(ProductDestination)).Cast<ProductDestination>().All(d=>t.FactoryBranchSnapshot(d).Length==0) &&
            t.TryGet(id,out var sameLost) && ReferenceEquals(lost,sameLost) && c.FactoryJobTerminations.Count==1 && ReferenceEquals(audit,c.FactoryJobTerminations[0]),"Input-loss finite run failed conservation/history/drain.");
        Require(t.FactoryTransfers.Where(r=>r.Location==ProductLocation.Input).Select(r=>r.Id).SequenceEqual(ids) &&
            t.FactoryTransfers.Where(r=>r.Location==ProductLocation.Scara).Select(r=>r.Id).SequenceEqual(ids.Skip(1)) &&
            t.FactoryTransfers.Where(r=>r.Location==ProductLocation.Fanuc).Select(r=>r.Id).SequenceEqual(ids.Skip(1)) &&
            !t.FactoryTransfers.Any(r=>r.Id==id && r.Location!=ProductLocation.Input),"Lost Input was gripped again or surviving FIFO changed.");
        foreach(string survivor in ids.Skip(1))
        {
            Require(t.TryGetItem(survivor,out var body),"Surviving original missing.");Require(t.TryGet(survivor,out var r),"Surviving record missing.");var slot=t.FactoryStorageSlot(survivor);
            Require(slot!=null && body.Owner==null && Vector3.Distance(body.Body.position,slot.position)<=RobotGripper.PositionToleranceMetres &&
                (r.Location==ProductLocation.OutputB || r.Location==ProductLocation.OutputC) && t.FactoryTransfers.Count(e=>e.Id==survivor && e.Location==r.Location)==1,"Surviving original not completed once at reserved slot.");
        }
        await Task.Delay(200);Require(root.Q<Label>(className:"factory-progress").text.Contains("손실 확정 1"),"HUD lost count missing.");
        var report=new {passed=true,registered=3,completed=2,confirmedLost=1,resident=0,uncertain=0,id,terminatedStep=2,otherJobsAtConfirmation=jobs-1,
            termination=new {audit.ProductId,audit.RobotId,audit.Step,audit.Reason,audit.ObservedUtc},
            disabledReturnedOriginalAndBadReasonRejected=true,staleAndDuplicateRejected=true,actualHeldBoundaryRejected=true,heldOwnerAndJobPreserved=true,
            inputOccupancyReleased=true,onlyDeletedSupplyJobTerminated=true,otherJointsBodiesOwnersFifosAndHistoryPreserved=true,
            separateAcknowledgementsPaused=true,lostInputNeverGripped=true,remainingCompletionOnce=true,directUiCheck="skipped by user",uiStateRead=true,uiCallbacksInvoked=false,inputInjected=false,buttonClicked=false};
        Directory.CreateDirectory("Logs/SingleProcess");File.WriteAllText("Logs/SingleProcess/input-loss-verification.json",JsonConvert.SerializeObject(report,Formatting.Indented));return report;

        object Supply()=>c.GetType().GetField("supply",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(c);
        int Step(object job)=>(int)job.GetType().GetProperty("Step").GetValue(job);
        object[] Jobs()
        {
            var flags=BindingFlags.Instance|BindingFlags.NonPublic;var type=c.GetType();
            return new[]{Supply(),type.GetField("sorter",flags).GetValue(c)}.Concat(((Array)type.GetField("packers",flags).GetValue(c)).Cast<object>()).Where(j=>j!=null).ToArray();
        }
        string State(string target,GrippableItem original)=>JsonConvert.SerializeObject(new {
            jobs=Jobs().Where(j=>!ReferenceEquals(j.GetType().GetProperty("Item").GetValue(j),original)).Select(j=>new {identity=j.GetHashCode(),step=Step(j)}),
            robots=new[]{l.SupplyRobot.GetComponent<RobotGripper>(),l.Classifier.GetComponent<RobotGripper>()}.Concat(l.Branches.Select(b=>b.Robot.GetComponent<RobotGripper>())).Select(gripper=>new {held=gripper.HeldItem?.ProductId,joints=gripper.Fanuc!=null?gripper.Fanuc.Joints.Select(j=>j.CurrentPosition).ToArray():new[]{gripper.Scara.Axis1.CurrentPosition,gripper.Scara.Axis2.CurrentPosition,gripper.Scara.Axis3.CurrentPosition,gripper.Scara.Axis4.CurrentPosition}}),
            products=t.Snapshot().Where(r=>r.Id!=target).Select(r=>{t.TryGetItem(r.Id,out var body);return new {r.Id,r.Location,r.LostFrom,r.LossReason,owner=body!=null?body.Owner?.GetInstanceID():null,
                pose=body!=null?new[]{body.Body.position.x,body.Body.position.y,body.Body.position.z,body.Body.rotation.x,body.Body.rotation.y,body.Body.rotation.z,body.Body.rotation.w}:null,slot=t.FactoryStorageSlot(r.Id)?.GetInstanceID()};}),
            input=t.InputProductId==target?null:t.InputProductId,scara=t.ScaraProductId==target?null:t.ScaraProductId,handoff=t.HandoffProductId==target?null:t.HandoffProductId,
            waiting=t.WaitingSnapshot().Where(queued=>queued!=target),main=t.FactoryMainSnapshot().Where(queued=>queued!=target),branches=Enum.GetValues(typeof(ProductDestination)).Cast<ProductDestination>().Select(t.FactoryBranchSnapshot)});
        async Task Until(Func<bool> condition,int seconds)
        {
            var start=DateTime.UtcNow;
            while(!condition()){Require(!c.IsFaulted && !t.IsFaulted,c.LastError??t.FaultReason);Require(!c.Completed && (DateTime.UtcNow-start).TotalSeconds<seconds,"Input checkpoint timeout.");await Task.Delay(1);}
        }
    }
    private static void Require(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
}
