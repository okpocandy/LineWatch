using System;
using System.Collections;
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

public static class VerifyFactoryDestroyedLoss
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
        var root=c.GetComponent<UIDocument>().rootVisualElement;
        Require(!c.Started && c.IsBatch && t.Count==0 && l.InitialStock.Count==3,"Use untouched three-product fixture.");
        Require(c.TryExecute(CellRunCommand.Start,out var error),error);
        string id=t.Snapshot().Single(r=>r.Destination==ProductDestination.C).Id;Require(t.TryGetItem(id,out var item),"Original missing.");
        await Until(()=>t.TryGet(id,out var r) && r.Location==ProductLocation.OutfeedC && !Jobs().Any(j=>ReferenceEquals(j.GetType().GetProperty("Item").GetValue(j),item)),70);
        Require(c.TryExecute(CellRunCommand.Pause,out error),error);Require(t.TryGet(id,out var selected),"Record missing.");
        var original=item.gameObject;var slot=t.FactoryStorageSlot(id);Require(slot!=null && t.FactoryBranchSnapshot(ProductDestination.C).Contains(id),"Original branch reservation missing.");
        original.SetActive(false);await Task.Delay(150);
        Require(c.IsFaulted && t.IsFaulted && t.FactoryUncertainCount==1 && !t.TryConfirmDestroyedLoss(selected,"disabled original",out _),"Disabled original accepted as destroyed.");
        original.SetActive(true);await Task.Delay(150);
        Require(c.IsFaulted && t.FactoryUncertainCount==1 && !t.TryConfirmDestroyedLoss(selected,"original still exists",out _),"Original return auto-cleared uncertainty or confirmed loss.");
        // Remove the dependent category component first; Unity blocks removal of its required GrippableItem.
        UnityEngine.Object.Destroy(original.GetComponent<FactoryProduct>());await Task.Delay(100);
        UnityEngine.Object.Destroy(item);await Task.Delay(150);
        Require(item==null && original!=null,"Fixture did not remove the component while retaining the original GameObject.");
        Require(!t.TryConfirmDestroyedLoss(selected,"component only",out _),"Component-only destruction accepted while original GameObject remains.");
        UnityEngine.Object.Destroy(original);await Task.Delay(150);
        Require(original==null && item==null && c.IsFaulted && !c.CanAcknowledgeFault(out _),"Destroyed original was automatically acknowledged.");
        Require(!t.TryConfirmDestroyedLoss(id,ProductLocation.PackingC,"wrong expected state",out _) && !t.TryConfirmDestroyedLoss(selected," ",out _),"Wrong state/reason accepted.");
        var currentOthers=OtherState();var before=t.Snapshot().Where(r=>r.Id!=id).ToArray();var waiting=t.WaitingSnapshot().ToArray();var main=t.FactoryMainSnapshot();
        var branches=Enum.GetValues(typeof(ProductDestination)).Cast<ProductDestination>().Select(t.FactoryBranchSnapshot).ToArray();
        int transfers=t.FactoryTransfers.Count,materials=t.FactoryMaterialReceipts.Count,completed=t.FactoryCompletedCount,jobs=Jobs().Length;
        string fault=c.LastError,trackerFault=t.FaultReason,faultId=t.FaultProductId;var oldRecovery=c.LastRecoveryUtc;
        const string reason="C 원본 GameObject 삭제와 현장 부재 확인";
        Require(t.CanConfirmDestroyedLoss(selected,reason,out error),error);Require(OtherState()==currentOthers && c.IsFaulted,"Readiness query changed remaining work.");
        Require(t.TryConfirmDestroyedLoss(selected,"  "+reason+"  ",out error),error);await Task.Delay(250);
        Require(t.TryGet(id,out var lost),"Lost record missing.");
        Require(lost.Location==ProductLocation.Lost && lost.LostFrom==ProductLocation.OutfeedC && lost.LossReason==reason && t.Count==3 && t.FactoryLostCount==1 &&
            t.FactoryUncertainCount==0 && t.FactoryCompletedCount==completed && t.FactoryResidentCount==2-completed && t.FactoryStorageSlot(id)==null && t.FactoryClaimedSlots(ProductDestination.C)==0 &&
            c.IsFaulted && t.IsFaulted && c.LastError==fault && t.FaultReason==trackerFault && t.FaultProductId==faultId && c.LastRecoveryUtc==oldRecovery &&
            Jobs().Length==jobs && OtherState()==currentOthers && t.FactoryTransfers.Count==transfers && t.FactoryMaterialReceipts.Count==materials &&
            t.WaitingSnapshot().SequenceEqual(waiting) && t.FactoryMainSnapshot().SequenceEqual(main) &&
            Enum.GetValues(typeof(ProductDestination)).Cast<ProductDestination>().All(d=>t.FactoryBranchSnapshot(d).SequenceEqual(branches[(int)d].Where(queued=>queued!=id))) &&
            before.All(r=>t.TryGet(r.Id,out var current) && ReferenceEquals(r,current)),"Loss confirmation changed other work/history/fault, failed to return only target queue/slot or recounted completion.");
        Require(root.Q<Label>(className:"factory-progress").text.Contains("손실 확정 1"),"HUD did not distinguish confirmed loss from completion/resident.");
        Require(!t.TryConfirmDestroyedLoss(selected,"stale overwrite",out _) && !t.TryConfirmDestroyedLoss(lost,"terminal overwrite",out _) &&
            !t.TryConfirmDestroyedLoss(id,ProductLocation.OutfeedC,"duplicate",out _) && t.TryGet(id,out var sameLost) && ReferenceEquals(lost,sameLost),"Stale/duplicate request overwrote loss history.");
        Require(c.TryAcknowledgeFault("분기 원본 삭제 손실 확정과 나머지 원본/작업 확인",out error),error);await Task.Delay(200);
        Require(c.State==CellRunState.Paused && !t.IsFaulted && t.FactoryLostCount==1 && OtherState()==currentOthers,"Separate acknowledgement failed to preserve work or auto-resumed.");
        Require(c.TryExecute(CellRunCommand.Resume,out error),error);await Until(()=>c.Completed,60);
        Require(t.Count==3 && t.FactoryCompletedCount==2 && t.FactoryLostCount==1 && t.FactoryResidentCount==0 && t.FactoryUncertainCount==0 && c.ActiveJobCount==0 &&
            t.FactoryMainCount==0 && Enum.GetValues(typeof(ProductDestination)).Cast<ProductDestination>().All(d=>t.FactoryBranchSnapshot(d).Length==0) &&
            t.TryGet(id,out sameLost) && ReferenceEquals(lost,sameLost) && t.FactoryTransfers.Count(r=>r.Id==id && (r.Location==ProductLocation.PackingC || r.Location==ProductLocation.OutputC))==0,
            "Remaining finite run failed conservation or processed lost ID again.");
        foreach(var record in t.Snapshot().Where(r=>r.Id!=id))
        {
            Require(t.TryGetItem(record.Id,out var body),"Remaining original missing.");var reserved=t.FactoryStorageSlot(record.Id);
            Require(reserved!=null && body.Owner==null && Vector3.Distance(body.Body.position,reserved.position)<=RobotGripper.PositionToleranceMetres &&
                t.FactoryTransfers.Count(r=>r.Id==record.Id && r.Location==record.Location)==1,"Surviving completion/physical reservation duplicated or lost.");
            Require(!t.TryConfirmDestroyedLoss(record,"completed history",out _),"Completed history accepted as a loss.");
        }
        await Task.Delay(200);Require(root.Q<Label>(className:"factory-progress").text.Contains("손실 확정 1") && root.Q<Label>(className:"factory-title").text.Contains("손실 있음"),"Final UI reported all products as successful completion.");
        var report=new {passed=true,registered=3,completed=2,confirmedLost=1,resident=0,uncertain=0,id,lostFrom=lost.LostFrom.ToString(),lossReason=lost.LossReason,
            returnedReservation=slot.name,retainedOtherJobsAtConfirmation=jobs,disabledAndReturnedOriginalRejected=true,componentOnlyRejected=true,wrongStateAndEmptyReasonRejected=true,
            staleDuplicateAndCompletedHistoryRejected=true,otherBodiesJointsOwnersFifoSlotsAndHistoryPreserved=true,lossKeptFault=true,separateAcknowledgementPaused=true,
            lostIdNotProcessedAgain=true,hudLossCountRead=true,directUiCheck="skipped by user",uiCallbacksInvoked=false,inputInjected=false,buttonClicked=false};
        Directory.CreateDirectory("Logs/SingleProcess");File.WriteAllText("Logs/SingleProcess/destroyed-loss-verification.json",JsonConvert.SerializeObject(report,Formatting.Indented));return report;

        object[] Jobs()
        {
            var flags=BindingFlags.Instance|BindingFlags.NonPublic;var type=c.GetType();
            return new[]{type.GetField("supply",flags).GetValue(c),type.GetField("sorter",flags).GetValue(c)}.Concat(((Array)type.GetField("packers",flags).GetValue(c)).Cast<object>()).Where(j=>j!=null).ToArray();
        }
        string OtherState()=>JsonConvert.SerializeObject(new {
            jobs=Jobs().Select(j=>new {identity=j.GetHashCode(),step=j.GetType().GetProperty("Step").GetValue(j)}),
            robots=new[]{l.SupplyRobot.GetComponent<RobotGripper>(),l.Classifier.GetComponent<RobotGripper>()}.Concat(l.Branches.Select(b=>b.Robot.GetComponent<RobotGripper>())).Select(g=>new {held=g.HeldItem?.ProductId,joints=g.Fanuc!=null?g.Fanuc.Joints.Select(j=>j.CurrentPosition).ToArray():new[]{g.Scara.Axis1.CurrentPosition,g.Scara.Axis2.CurrentPosition,g.Scara.Axis3.CurrentPosition,g.Scara.Axis4.CurrentPosition}}),
            products=t.Snapshot().Where(r=>r.Id!=id).Select(r=>{t.TryGetItem(r.Id,out var body);return new {r.Id,r.Location,owner=body.Owner?.GetInstanceID(),pose=new[]{body.Body.position.x,body.Body.position.y,body.Body.position.z,body.Body.rotation.x,body.Body.rotation.y,body.Body.rotation.z,body.Body.rotation.w},slot=t.FactoryStorageSlot(r.Id)?.GetInstanceID()};})});
        async Task Until(Func<bool> condition,int seconds)
        {
            var start=DateTime.UtcNow;
            while(!condition()){Require(!c.IsFaulted && !t.IsFaulted,c.LastError??t.FaultReason);Require(!c.Completed && (DateTime.UtcNow-start).TotalSeconds<seconds,"Checkpoint timeout.");await Task.Delay(1);}
        }
    }
    private static void Require(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
}
