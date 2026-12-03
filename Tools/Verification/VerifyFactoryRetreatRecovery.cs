using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LineWatch;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

public static class VerifyFactoryRetreatRecovery
{
    public static async Task<object> Run()
    {
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused && Time.timeScale==1,"Use fresh single A fixture.");
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var t=c.GetComponent<CellProductTracker>();var l=c.GetComponent<FactoryProcessLayout>();
        var g=l.SupplyRobot.GetComponent<RobotGripper>();var root=c.GetComponent<UIDocument>().rootVisualElement;
        Require(!c.Started && !c.IsBatch && t.Count==0,"Use untouched single A fixture.");
        Require(c.TryExecute(CellRunCommand.Start,out var error),error);await FaultAt(7,12,true);
        string id=t.Snapshot().Single().Id;Require(t.TryGetItem(id,out var item),"Original missing.");
        var position=item.Body.position;var rotation=item.Body.rotation;var joints=Joints();var waiting=t.WaitingSnapshot().ToArray();var main=t.FactoryMainSnapshot();int receipts=t.FactoryTransfers.Count;
        Require(item.Owner==null && g.HeldItem==null && t.TryGet(id,out var record) && record.Location==ProductLocation.MainConveyor && main.SequenceEqual(new[]{id}),"Original was not released once into retained FIFO.");
        Require(c.CanAcknowledgeFault(out error),error);
        item.Body.position=position+Vector3.up*.03f;await Task.Delay(100);
        Require(t.IsFaulted && t.FactoryUncertainCount==1 && !c.CanAcknowledgeFault(out _) && !c.TryAcknowledgeFault("wrong released position",out _),"Moved released original was accepted/counts not uncertain.");
        item.Body.position=position;item.Body.rotation=rotation;await Task.Delay(80);
        Require(t.IsFaulted && t.FactoryUncertainCount==1 && c.IsFaulted,"Returning released original auto-cleared uncertainty.");
        var entry=l.MainEntry.position;l.MainEntry.position+=Vector3.right*.04f;
        try{Require(!c.CanAcknowledgeFault(out _) && !c.TryAcknowledgeFault("changed entry",out _),"Changed retreat station accepted.");}
        finally{l.MainEntry.position=entry;}
        Require(c.CanAcknowledgeFault(out error),error);
        Require(!c.TryAcknowledgeFault(" ",out _) && !c.TryAcknowledgeMaterialFault("wrong API",out _),"Required reason/material-only contract bypassed.");
        Require(c.TryAcknowledgeFault("원래 놓기 상품·FIFO·이송 잠금·남은 퇴피 확인",out error),error);await Task.Delay(220);Preserved(7);
        Require(!t.IsFaulted && t.FactoryUncertainCount==0 && t.FactoryResidentCount==1,"Explicit reconciliation did not restore confirmed physical residual.");
        Require(c.TryExecute(CellRunCommand.Resume,out error),error);await FaultAt(8,6,false);
        position=item.Body.position;rotation=item.Body.rotation;joints=Joints();receipts=t.FactoryTransfers.Count;main=t.FactoryMainSnapshot();
        Require(c.CanAcknowledgeFault(out error),error);
        var contact=g.Contact.localPosition;g.Contact.localPosition+=Vector3.right*.03f;
        try{Require(!c.CanAcknowledgeFault(out _) && !c.TryAcknowledgeFault("retreat TCP not confirmed",out _),"Completion accepted without actual retreat TCP alignment.");}
        finally{g.Contact.localPosition=contact;}
        Require(c.CanAcknowledgeFault(out error),error);
        Require(c.TryAcknowledgeFault("놓기1회·빈 집게·실제 퇴피 도착·주 레일 인계 대기 확인",out error),error);await Task.Delay(220);Preserved(8);
        Require(c.TryExecute(CellRunCommand.Resume,out error),error);await Until(()=>c.Completed,65);
        Require(t.Count==1 && t.FactoryCompletedCount==1 && t.FactoryResidentCount==0 && t.FactoryUncertainCount==0 && t.FactoryMainCount==0 &&
            t.FactoryTransfers.Count(r=>r.Id==id && r.Location==ProductLocation.Scara)==1 && t.FactoryTransfers.Count(r=>r.Id==id && r.Location==ProductLocation.MainConveyor)==1 &&
            t.FactoryTransfers.Count(r=>r.Id==id && r.Location==ProductLocation.Handoff)==1 && t.FactoryTransfers.Count(r=>r.Id==id && r.Location==ProductLocation.OutputA)==1,
            "Retreat recovery regripped/released/enqueued/completed twice or failed to drain.");
        var report=new {passed=true,registered=1,completed=1,resident=0,uncertain=0,id,retreatStep7Recovered=true,completionStep8Recovered=true,
            releasedMismatchLatchedUntilAcknowledgement=true,changedStationRejected=true,actualRetreatTcpRequired=true,pausedCargoFifoAndStepPreserved=true,
            originalReleaseAndHandoffOnce=true,uiCallbacksInvoked=false,inputInjected=false,buttonClicked=false};
        Directory.CreateDirectory("Logs/SingleProcess");File.WriteAllText("Logs/SingleProcess/retreat-recovery-verification.json",JsonConvert.SerializeObject(report,Formatting.Indented));return report;

        void Preserved(int step)
        {
            Require(c.State==CellRunState.Paused && c.RobotStep==step && c.ActiveJobCount==1 && item.Owner==null && g.HeldItem==null &&
                item.Body.position==position && RobotGripper.RotationError(item.Body.rotation,rotation)<.001f && Joints().SequenceEqual(joints) &&
                t.FactoryMainSnapshot().SequenceEqual(main) && t.WaitingSnapshot().SequenceEqual(waiting) && t.FactoryTransfers.Count==receipts &&
                t.TryGet(id,out var record) && record.Location==ProductLocation.MainConveyor && t.FactoryTransfers.Count(r=>r.Id==id && r.Location==ProductLocation.MainConveyor)==1 &&
                root.Q<Label>("recovery-status").text.Contains("명시 해제 완료") && root.Q<Button>("run-Resume").enabledInHierarchy,
                "Acknowledgement moved cargo/robot, released belt early, changed FIFO/history or rewound stage.");
        }
        async Task FaultAt(int step,int seconds,bool moving)
        {
            await Until(()=>c.Phase==FactoryProcessController.ProcessPhase.Supply && c.RobotStep==step && (!moving || l.SupplyRobot.IsTrajectoryMoving),seconds);
            c.enabled=false;await Task.Delay(70);c.enabled=true;await Task.Delay(160);
            Require(c.IsFaulted && c.RobotStep==step,"Did not retain retreat checkpoint.");
        }
        float[] Joints()=>new[]{l.SupplyRobot.Axis1.CurrentPosition,l.SupplyRobot.Axis2.CurrentPosition,l.SupplyRobot.Axis3.CurrentPosition,l.SupplyRobot.Axis4.CurrentPosition};
        async Task Until(Func<bool> condition,int seconds)
        {
            var start=DateTime.UtcNow;
            while(!condition())
            {Require(!c.IsFaulted && !t.IsFaulted,c.LastError??t.FaultReason);Require((DateTime.UtcNow-start).TotalSeconds<seconds,"Timed out at "+c.Phase+" / "+c.RobotStep);await Task.Delay(1);}
        }
    }
    private static void Require(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
}
