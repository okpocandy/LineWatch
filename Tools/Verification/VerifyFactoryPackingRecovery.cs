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

public static class VerifyFactoryPackingRecovery
{
    // Only the fixture's unsaved runOnPlay switch changes in Edit Mode. Never save the scene.
    public static object Prepare()
    {
        var scene=UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        Require(!EditorApplication.isPlaying && scene.path=="Assets/01.Scenes/LineWatch.unity" && !scene.isDirty,"Use clean main scene in Edit Mode.");
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var fields=new SerializedObject(c);
        Require(fields.FindProperty("runOnPlay").boolValue && fields.FindProperty("batchMode").boolValue && c.GetComponent<FactoryMaterialDemo>().enabled,"Preserve default demo settings.");
        fields.FindProperty("runOnPlay").boolValue=false;fields.ApplyModifiedPropertiesWithoutUndo();
        return new {prepared=true,sceneSaved=false};
    }
    public static object Restore()
    {
        Require(!EditorApplication.isPlaying,"Stop fixture Play Mode first.");
        EditorSceneManager.OpenScene("Assets/01.Scenes/LineWatch.unity",OpenSceneMode.Single);
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var fields=new SerializedObject(c);
        Require(fields.FindProperty("runOnPlay").boolValue && fields.FindProperty("batchMode").boolValue && c.GetComponent<FactoryMaterialDemo>().enabled,"Demo defaults not restored.");
        return new {restored=true,runOnPlay=true,batchMode=true,materialDemo=true};
    }
    public static async Task<object> Run(int kind)
    {
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused && Time.timeScale==1,"Use fresh normal-clock fixture.");
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var t=c.GetComponent<CellProductTracker>();var l=c.GetComponent<FactoryProcessLayout>();
        var k=(FactoryProductKind)kind;var d=FactoryProduct.DestinationFor(k);var b=l.GetBranch(k);var g=b.Robot.GetComponent<RobotGripper>();
        var root=c.GetComponent<UIDocument>().rootVisualElement;var checkpoints=kind==0?new[]{2,4,6,7,8}:kind==1?new[]{7}:new[]{8};
        Require(!c.Started && t.Count==0 && c.TrySelectSampleKind(k,out _),"Use untouched single-product fixture.");
        Require(c.TryExecute(CellRunCommand.Start,out var error),error);
        GrippableItem item=null;Transform slot=null;string id=null;bool reservationRejected=false,pickupRejected=false,dropRejected=false,outputMismatchRejected=false;
        foreach(int step in checkpoints)
        {
            await Until(()=>c.Phase==FactoryProcessController.ProcessPhase.Packing && c.RobotStep==step && c.ActiveJobCount==1,65);
            c.enabled=false;await Task.Delay(90);c.enabled=true;await Task.Delay(160);
            Require(c.IsFaulted && c.RobotStep==step,"Manager reactivation auto-cleared fault or changed checkpoint.");
            id=t.Snapshot().Single().Id;Require(t.TryGetItem(id,out item),"Original missing.");slot=t.FactoryStorageSlot(id);
            Require(slot!=null && b.StorageSlots.Contains(slot) && t.FactoryClaimedSlots(d)==1,"Original reservation missing.");
            Require(c.CanAcknowledgeFault(out error),error);
            if(kind==0 && step==2)
            {
                var slots=b.StorageSlots.ToArray();SetSlots(slots.Where(s=>s!=slot).ToArray());
                try{Require(!c.TryAcknowledgeFault("reservation disconnected",out _) && t.FactoryStorageSlot(id)==slot,"Disconnected slot accepted or reassigned.");reservationRejected=true;}
                finally{SetSlots(slots);}
                var p=b.Pickup.position;b.Pickup.position+=Vector3.right*.04f;
                try{Require(!c.TryAcknowledgeFault("changed pickup",out _),"Changed branch pickup accepted.");pickupRejected=true;}
                finally{b.Pickup.position=p;}
                Require(!c.TryAcknowledgeFault(" ",out _) && !c.TryAcknowledgeMaterialFault("wrong API",out _),"Reason/material-only contract bypassed.");
            }
            if(kind==0 && step==4)
            {
                var p=slot.position;slot.position+=Vector3.right*.04f;
                try{Require(!c.TryAcknowledgeFault("changed storage target",out _) && item.Owner==g && g.HeldItem==item,"Changed final target accepted or grip lost.");dropRejected=true;}
                finally{slot.position=p;}
            }
            if(kind==0 && step==7)
            {
                var p=item.Body.position;item.Body.position+=Vector3.up*.03f;await Task.Delay(100);
                try{Require(t.IsFaulted && t.FactoryUncertainCount==1 && !c.TryAcknowledgeFault("moved completed item",out _),"Moved completed original accepted or counted as resident.");outputMismatchRejected=true;}
                finally{item.Body.position=p;}
                await Task.Delay(100);
                Require(c.IsFaulted && t.IsFaulted && t.FactoryUncertainCount==1 && c.CanAcknowledgeFault(out error),error??"Original return auto-cleared uncertainty.");
            }
            var p0=item.Body.position;var r0=item.Body.rotation;var joints=Joints();int receipts=t.FactoryTransfers.Count;
            var waiting=t.WaitingSnapshot().ToArray();var main=t.FactoryMainSnapshot();var queues=Enum.GetValues(typeof(ProductDestination)).Cast<ProductDestination>().Select(t.FactoryBranchSnapshot).ToArray();
            bool released=TravelReleased();var location=step<=2?Outfeed():step<=6?Packing():Output();int completedBefore=step>=7?1:0;
            Require(t.TryGet(id,out var record) && record.Location==location && t.FactoryTransfers.Count(r=>r.Id==id && r.Location==Output())==completedBefore,"Final completion occurred at wrong checkpoint.");
            Require(c.TryAcknowledgeFault("후단 원래 상품·보유·분기 FIFO·예약 적재·완료 기록과 남은 경로 확인",out error),error);await Task.Delay(200);
            Require(c.State==CellRunState.Paused && !c.Completed && c.ActiveJobCount==1 && c.RobotStep==step && !t.IsFaulted &&
                t.TryGet(id,out record) && record.Location==location && item.ProductId==id && item.Body.position==p0 && RobotGripper.RotationError(item.Body.rotation,r0)<.001f &&
                Joints().SequenceEqual(joints) && (step>=3 && step<=6?item.Owner==g && g.HeldItem==item:item.Owner==null && g.HeldItem==null) &&
                t.FactoryStorageSlot(id)==slot && t.FactoryClaimedSlots(d)==1 && t.FactoryTransfers.Count==receipts && TravelReleased()==released &&
                t.FactoryCompletedCount==completedBefore && t.FactoryResidentCount==1-completedBefore && t.FactoryUncertainCount==0 && t.WaitingSnapshot().SequenceEqual(waiting) && t.FactoryMainSnapshot().SequenceEqual(main) &&
                Enum.GetValues(typeof(ProductDestination)).Cast<ProductDestination>().All(dest=>t.FactoryBranchSnapshot(dest).SequenceEqual(queues[(int)dest])),"Acknowledgement changed retained stage/joints/product/owner/FIFO/slot/travel/completion or auto-resumed.");
            Require(root.Q<Label>("recovery-status").text.Contains("명시 해제 완료") && root.Q<Button>("run-Resume").enabledInHierarchy,"Recovery UI state did not reflect acknowledgement.");
            Require(c.TryExecute(CellRunCommand.Resume,out error),error);
        }
        await Until(()=>c.Completed,20);
        Require(t.Count==1 && t.FactoryCompletedCount==1 && t.FactoryResidentCount==0 && t.FactoryUncertainCount==0 && c.ActiveJobCount==0 &&
            t.FactoryMainCount==0 && Enum.GetValues(typeof(ProductDestination)).Cast<ProductDestination>().All(dest=>t.FactoryBranchSnapshot(dest).Length==0) &&
            t.FactoryTransfers.Count(r=>r.Id==id && r.Location==Packing())==1 && t.FactoryTransfers.Count(r=>r.Id==id && r.Location==Output())==1 &&
            t.FactoryStorageSlot(id)==slot && t.FactoryClaimedSlots(d)==1 && !TravelReleased() && item.Owner==null && g.HeldItem==null &&
            Vector3.Distance(item.Body.position,slot.position)<=RobotGripper.PositionToleranceMetres,"Packing recovery duplicated completion, released travel/slot or missed actual final storage.");
        var report=new {passed=true,kind=k.ToString(),destination=d.ToString(),id,slot=slot.name,registered=1,completed=1,resident=0,uncertain=0,checkpoints,
            reservationRejected,pickupRejected,dropRejected,outputMismatchRejected,pausedJointsPoseOwnerFifoSlotAndTravelPreserved=true,
            finalGripOnce=true,finalCompletionOnce=true,terminalTravelNotReleased=true,slotRetained=true,uiStateRead=true,uiCallbacksInvoked=false,inputInjected=false,buttonClicked=false};
        Directory.CreateDirectory("Logs/SingleProcess");File.WriteAllText("Logs/SingleProcess/packing-recovery-"+d+"-verification.json",JsonConvert.SerializeObject(report,Formatting.Indented));return report;

        float[] Joints()=>new[]{b.Robot.Axis1.CurrentPosition,b.Robot.Axis2.CurrentPosition,b.Robot.Axis3.CurrentPosition,b.Robot.Axis4.CurrentPosition};
        ProductLocation Outfeed()=>d==ProductDestination.A?ProductLocation.OutfeedA:d==ProductDestination.B?ProductLocation.OutfeedB:ProductLocation.OutfeedC;
        ProductLocation Packing()=>d==ProductDestination.A?ProductLocation.PackingA:d==ProductDestination.B?ProductLocation.PackingB:ProductLocation.PackingC;
        ProductLocation Output()=>d==ProductDestination.A?ProductLocation.OutputA:d==ProductDestination.B?ProductLocation.OutputB:ProductLocation.OutputC;
        bool TravelReleased()
        {
            var runs=(IDictionary)typeof(CellProductTracker).GetField("factoryRuns",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(t);var run=runs[id];
            return (bool)run.GetType().GetField("Released").GetValue(run); // Read retained transport evidence only.
        }
        void SetSlots(Transform[] values)
        {
            int index=l.Branches.ToList().FindIndex(branch=>branch.Kind==k);var fields=new SerializedObject(l);
            var array=fields.FindProperty("branches").GetArrayElementAtIndex(index).FindPropertyRelative("storageSlots");array.arraySize=values.Length;
            for(int i=0;i<values.Length;i++)array.GetArrayElementAtIndex(i).objectReferenceValue=values[i];fields.ApplyModifiedPropertiesWithoutUndo();
        }
        async Task Until(Func<bool> condition,int seconds)
        {
            var start=DateTime.UtcNow;
            while(!condition())
            {Require(!c.IsFaulted && !t.IsFaulted,c.LastError??t.FaultReason);Require((DateTime.UtcNow-start).TotalSeconds<seconds,"Timed out at "+c.Phase+" / "+c.RobotStep);await Task.Delay(1);}
        }
    }
    private static void Require(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
}
