using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LineWatch;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

public static class VerifyFactoryHeldRecovery
{
    public static async Task<object> Run()
    {
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused && Time.timeScale==1,"Use fresh single A fixture.");
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var t=c.GetComponent<CellProductTracker>();var l=c.GetComponent<FactoryProcessLayout>();
        var g=l.SupplyRobot.GetComponent<RobotGripper>();
        Require(!c.Started && !c.IsBatch && t.Count==0,"Use untouched single A fixture.");
        Require(c.TryExecute(CellRunCommand.Start,out var error),error);
        await Until(()=>c.RobotStep==4 && l.SupplyRobot.IsTrajectoryMoving && g.HeldItem!=null,10);
        c.enabled=false;await Task.Delay(90);c.enabled=true;await Task.Delay(160);
        var item=g.HeldItem;Require(item!=null && item.Owner==g && c.IsFaulted && c.RobotStep==4,"Manager fault lost holding or retained transport step.");
        string id=item.ProductId;var position=item.Body.position;var rotation=item.Body.rotation;var joints=Joints();
        var waiting=t.WaitingSnapshot().ToArray();int receipts=t.FactoryTransfers.Count;int step=c.RobotStep;
        Require(t.TryGet(id,out var record) && record.Location==ProductLocation.Scara,"Holding record mismatch.");
        Require(c.CanAcknowledgeFault(out error),error);
        Require(!c.CanAcknowledgeMaterialFault(out _) && !c.TryAcknowledgeFault("  ",out _),"Material-only contract/required reason bypassed.");
        var contact=g.Contact.localPosition;g.Contact.localPosition+=Vector3.right*.03f;
        try{Require(!c.CanAcknowledgeFault(out _) && !c.TryAcknowledgeFault("bad contact",out _) && item.Owner==g && g.HeldItem==item,"Accepted broken contact alignment or changed holding.");}
        finally{g.Contact.localPosition=contact;}
        var endpoint=l.MainEntry.position;l.MainEntry.position+=Vector3.right*.04f;
        try{Require(!c.CanAcknowledgeFault(out _) && !c.TryAcknowledgeFault("changed endpoint",out _),"Accepted changed retained destination.");}
        finally{l.MainEntry.position=endpoint;}
        Require(c.CanAcknowledgeFault(out error),error);
        Require(c.IsFaulted && c.LastRecoveryUtc==null && c.RobotStep==step && g.HeldItem==item && item.Owner==g && item.Body.position==position && Joints().SequenceEqual(joints),"Readiness/rejection mutated held job.");
        const string reason="S01 원래 상품·실제 보유·접촉 정렬·남은 운반 경로 확인";
        Require(c.TryAcknowledgeFault(reason,out error),error);await Task.Delay(220);
        Require(c.State==CellRunState.Paused && !t.IsFaulted && c.RobotStep==step && c.ActiveJobCount==1 && item.Owner==g && g.HeldItem==item &&
            item.Body.position==position && RobotGripper.RotationError(item.Body.rotation,rotation)<.001f && Joints().SequenceEqual(joints) &&
            t.FactoryTransfers.Count==receipts && t.WaitingSnapshot().SequenceEqual(waiting) && t.TryGet(id,out var pausedRecord) && pausedRecord.Location==ProductLocation.Scara,"Acknowledgement released/regripped/moved held item or rewound program.");
        var root=c.GetComponent<UIDocument>().rootVisualElement;
        Require(root.Q<Label>("recovery-status").text.Contains("명시 해제 완료") && root.Q<Button>("run-Resume").enabledInHierarchy && root.Q<Label>("recovery-record").text.Contains(reason),"Held recovery UI did not follow common API.");
        Require(c.TryExecute(CellRunCommand.Resume,out error),error);await Until(()=>c.Completed,65);
        Require(t.Count==1 && t.FactoryCompletedCount==1 && t.FactoryResidentCount==0 && t.FactoryUncertainCount==0 &&
            t.FactoryTransfers.Count(r=>r.Id==id && r.Location==ProductLocation.Scara)==1 && t.FactoryTransfers.Count(r=>r.Id==id && r.Location==ProductLocation.MainConveyor)==1 &&
            t.FactoryTransfers.Count(r=>r.Id==id && r.Location==ProductLocation.OutputA)==1 && item.Owner==null && g.HeldItem==null,"Resumed held transport duplicated grip/release/completion or failed to drain.");
        var normal=new {registered=1,completed=1,resident=0,uncertain=0,id,retainedStep=step};
        // Short next-item prefix: losing physical ownership cannot be repaired by replacing a reference or re-enabling managers.
        Require(c.TryRequestRefill(FactoryProductKind.Carton,out error),error);await Until(()=>g.HeldItem!=null,14);
        var lost=g.HeldItem;string lostId=lost.ProductId;var lostPosition=lost.Body.position;var lostRotation=lost.Body.rotation;var acknowledgement=c.LastRecoveryUtc;
        lost.gameObject.SetActive(false);await Task.Delay(100);
        Require(c.IsFaulted && t.IsFaulted && t.FactoryUncertainCount==1 && g.HeldItem==null && lost.Owner==null,"Physical unavailability did not invalidate holding.");
        lost.gameObject.SetActive(true);lost.Body.position=lostPosition;lost.Body.rotation=lostRotation;
        c.enabled=false;c.enabled=true;t.enabled=false;t.enabled=true;await Task.Delay(180);
        Require(!c.CanAcknowledgeFault(out error) && error.Contains("보유") && !c.TryAcknowledgeFault("object returned without physical claim",out _) &&
            c.IsFaulted && t.IsFaulted && t.FactoryUncertainCount==1 && g.HeldItem==null && lost.Owner==null && c.LastRecoveryUtc==acknowledgement,
            "Restoration/re-enable accepted a lost physical claim or auto-cleared uncertainty.");
        Require(t.Count==2 && t.FactoryCompletedCount==1 && t.FactoryResidentCount==0 && t.FactoryUncertainCount==1,"Owner-loss probe was counted as normal residual.");
        var report=new {passed=true,normal,contactMismatchRejected=true,changedDestinationRejected=true,pausedHoldingAndStepPreserved=true,resumedOriginalOnce=true,
            lostOwnershipRejected=true,lossProbe=new {registered=2,completed=1,resident=0,uncertain=1,lostId},uiCallbacksInvoked=false,inputInjected=false,buttonClicked=false};
        Directory.CreateDirectory("Logs/SingleProcess");File.WriteAllText("Logs/SingleProcess/held-recovery-verification.json",JsonConvert.SerializeObject(report,Formatting.Indented));return report;

        float[] Joints()=>new[]{l.SupplyRobot.Axis1.CurrentPosition,l.SupplyRobot.Axis2.CurrentPosition,l.SupplyRobot.Axis3.CurrentPosition,l.SupplyRobot.Axis4.CurrentPosition};
        async Task Until(Func<bool> condition,int seconds)
        {
            var start=DateTime.UtcNow;
            while(!condition())
            {Require(!c.IsFaulted && !t.IsFaulted,c.LastError??t.FaultReason);Require((DateTime.UtcNow-start).TotalSeconds<seconds,"Timed out at "+c.Phase+" / "+c.RobotStep);await Task.Delay(10);}
        }
    }
    private static void Require(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
}
