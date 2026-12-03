using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LineWatch;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

public static class VerifyFactoryClassifierRecovery
{
    public static async Task<object> Run()
    {
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused && Time.timeScale==1,"Use fresh single A fixture.");
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var t=c.GetComponent<CellProductTracker>();var l=c.GetComponent<FactoryProcessLayout>();
        var g=l.Classifier.GetComponent<RobotGripper>();var root=c.GetComponent<UIDocument>().rootVisualElement;
        Require(!c.Started && !c.IsBatch && t.Count==0,"Use untouched single A fixture.");
        Require(c.TryExecute(CellRunCommand.Start,out var error),error);await FaultAt(2,28);
        string id=t.Snapshot().Single().Id;Require(t.TryGetItem(id,out var item),"Original missing.");var slot=t.FactoryStorageSlot(id);
        var slots=l.GetBranch(FactoryProductKind.Carton).StorageSlots.ToArray();Require(slot!=null && slots.Contains(slot),"No original destination reservation.");
        var position=item.Body.position;var rotation=item.Body.rotation;var joints=Joints();int receipts=t.FactoryTransfers.Count;
        var main=t.FactoryMainSnapshot();var branch=t.FactoryBranchSnapshot(ProductDestination.A);var waiting=t.WaitingSnapshot().ToArray();
        Require(c.CanAcknowledgeFault(out error),error);
        SetSlots(slots.Where(s=>s!=slot).ToArray());
        try{Require(!c.CanAcknowledgeFault(out _) && !c.TryAcknowledgeFault("reservation disconnected",out _) && t.FactoryStorageSlot(id)==slot,"Disconnected reservation accepted or reassigned.");}
        finally{SetSlots(slots);}
        var pick=l.ClassifierPickup.position;l.ClassifierPickup.position+=Vector3.right*.04f;
        try{Require(!c.CanAcknowledgeFault(out _) && !c.TryAcknowledgeFault("changed pickup",out _),"Changed FIFO pickup marker accepted.");}
        finally{l.ClassifierPickup.position=pick;}
        Require(!c.TryAcknowledgeFault(" ",out _) && !c.TryAcknowledgeMaterialFault("wrong API",out _),"Required reason/material-only contract bypassed.");
        Require(c.TryAcknowledgeFault("F01 주 FIFO 선두·원래 상품·예약 슬롯·집기 정렬 확인",out error),error);await Task.Delay(200);Preserved(2,ProductLocation.Handoff,false);
        Require(c.TryExecute(CellRunCommand.Resume,out error),error);await FaultAt(4,10);
        position=item.Body.position;rotation=item.Body.rotation;joints=Joints();receipts=t.FactoryTransfers.Count;main=t.FactoryMainSnapshot();branch=t.FactoryBranchSnapshot(ProductDestination.A);
        Require(main.Length==0 && branch.Length==0 && g.HeldItem==item && item.Owner==g,"F01 grip did not remove original from main FIFO.");
        Require(c.CanAcknowledgeFault(out error),error);
        var drop=l.GetBranch(FactoryProductKind.Carton).SortDrop;var dropPosition=drop.position;drop.position+=Vector3.right*.04f;
        try{Require(!c.CanAcknowledgeFault(out _) && !c.TryAcknowledgeFault("changed branch",out _) && g.HeldItem==item && item.Owner==g,"Changed classification branch accepted or released item.");}
        finally{drop.position=dropPosition;}
        Require(c.TryAcknowledgeFault("F01 실제 보유·분기 목적지·예약 슬롯·남은 IK 확인",out error),error);await Task.Delay(200);Preserved(4,ProductLocation.Fanuc,true);
        Require(c.TryExecute(CellRunCommand.Resume,out error),error);await FaultAt(8,10);
        position=item.Body.position;rotation=item.Body.rotation;joints=Joints();receipts=t.FactoryTransfers.Count;main=t.FactoryMainSnapshot();branch=t.FactoryBranchSnapshot(ProductDestination.A);
        Require(main.Length==0 && branch.SequenceEqual(new[]{id}) && t.FactoryTransfers.Count(r=>r.Id==id && r.Location==ProductLocation.OutfeedA)==1,"Branch FIFO/release receipt duplicated.");
        Require(c.CanAcknowledgeFault(out error),error);
        Require(c.TryAcknowledgeFault("F01 놓기1회·분기 FIFO·이송 잠금·실제 퇴피 도착 확인",out error),error);await Task.Delay(200);Preserved(8,ProductLocation.OutfeedA,false);
        Require(c.TryExecute(CellRunCommand.Resume,out error),error);await Until(()=>c.Completed,65);
        Require(t.Count==1 && t.FactoryCompletedCount==1 && t.FactoryResidentCount==0 && t.FactoryUncertainCount==0 && t.FactoryMainCount==0 && t.FactoryBranchSnapshot(ProductDestination.A).Length==0 &&
            t.FactoryTransfers.Count(r=>r.Id==id && r.Location==ProductLocation.Fanuc)==1 && t.FactoryTransfers.Count(r=>r.Id==id && r.Location==ProductLocation.OutfeedA)==1 &&
            t.FactoryTransfers.Count(r=>r.Id==id && r.Location==ProductLocation.PackingA)==1 && t.FactoryTransfers.Count(r=>r.Id==id && r.Location==ProductLocation.OutputA)==1 &&
            t.FactoryStorageSlot(id)==slot && item.Owner==null && Vector3.Distance(item.Body.position,slot.position)<=RobotGripper.PositionToleranceMetres,"Classifier recovery changed reservation or duplicated grip/release/completion.");
        var report=new {passed=true,registered=1,completed=1,resident=0,uncertain=0,id,slot=slot.name,checkpoints=new[]{2,4,8},reservedSlotDisconnectRejected=true,
            changedPickupRejected=true,changedBranchRejected=true,pausedSixJointsProductFifoAndReservationPreserved=true,originalClassificationOnce=true,
            uiCallbacksInvoked=false,inputInjected=false,buttonClicked=false};
        Directory.CreateDirectory("Logs/SingleProcess");File.WriteAllText("Logs/SingleProcess/classifier-recovery-verification.json",JsonConvert.SerializeObject(report,Formatting.Indented));return report;

        void Preserved(int step,ProductLocation location,bool holding)
        {
            Require(c.State==CellRunState.Paused && c.RobotStep==step && c.ActiveJobCount==1 && !t.IsFaulted && t.TryGet(id,out var r) && r.Location==location &&
                item.Body.position==position && RobotGripper.RotationError(item.Body.rotation,rotation)<.001f && Joints().SequenceEqual(joints) &&
                (holding?item.Owner==g && g.HeldItem==item:item.Owner==null && g.HeldItem==null) && t.FactoryTransfers.Count==receipts && t.FactoryStorageSlot(id)==slot &&
                t.WaitingSnapshot().SequenceEqual(waiting) && t.FactoryMainSnapshot().SequenceEqual(main) && t.FactoryBranchSnapshot(ProductDestination.A).SequenceEqual(branch),"Acknowledgement moved robot/product, rewound stage, changed FIFO/claim or auto-started belt.");
            Require(root.Q<Label>("recovery-status").text.Contains("명시 해제 완료") && root.Q<Button>("run-Resume").enabledInHierarchy,"Common recovery UI did not reflect F01 acknowledgement.");
        }
        void SetSlots(Transform[] values)
        {
            int index=l.Branches.ToList().FindIndex(b=>b.Kind==FactoryProductKind.Carton);var fields=new SerializedObject(l);
            var array=fields.FindProperty("branches").GetArrayElementAtIndex(index).FindPropertyRelative("storageSlots");array.arraySize=values.Length;
            for(int i=0;i<values.Length;i++)array.GetArrayElementAtIndex(i).objectReferenceValue=values[i];fields.ApplyModifiedPropertiesWithoutUndo();
        }
        async Task FaultAt(int step,int seconds)
        {
            await Until(()=>c.Phase==FactoryProcessController.ProcessPhase.Sorting && c.RobotStep==step && c.ActiveJobCount==1,seconds);
            c.enabled=false;await Task.Delay(90);c.enabled=true;await Task.Delay(160);Require(c.IsFaulted && c.RobotStep==step,"Did not retain classifier checkpoint.");
        }
        float[] Joints()=>l.Classifier.Joints.Select(j=>j.CurrentPosition).ToArray();
        async Task Until(Func<bool> condition,int seconds)
        {
            var start=DateTime.UtcNow;
            while(!condition())
            {Require(!c.IsFaulted && !t.IsFaulted,c.LastError??t.FaultReason);Require((DateTime.UtcNow-start).TotalSeconds<seconds,"Timed out at "+c.Phase+" / "+c.RobotStep);await Task.Delay(1);}
        }
    }
    private static void Require(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
}
