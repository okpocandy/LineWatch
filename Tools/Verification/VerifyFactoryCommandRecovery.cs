using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LineWatch;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

public static class VerifyFactoryCommandRecovery
{
    public static async Task<object> Run()
    {
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused && Time.timeScale==1,"Use fresh single A fixture.");
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var t=c.GetComponent<CellProductTracker>();var l=c.GetComponent<FactoryProcessLayout>();
        var g=l.SupplyRobot.GetComponent<RobotGripper>();var root=c.GetComponent<UIDocument>().rootVisualElement;
        Require(!c.Started && !c.IsBatch && t.Count==0,"Use untouched single A fixture.");
        Require(c.TryExecute(CellRunCommand.Start,out var error),error);await FaultAt(2,10);
        string id=t.Snapshot().Single().Id;Require(t.TryGetItem(id,out var item),"Original missing.");
        Require(item.Owner==null && g.HeldItem==null && t.TryGet(id,out var input) && input.Location==ProductLocation.Input && t.FactoryTransfers.Count(r=>r.Location==ProductLocation.Scara)==0,"Grip command already ran.");
        Require(c.CanAcknowledgeFault(out error),error);
        var contact=g.Contact.localPosition;g.Contact.localPosition+=Vector3.right*.03f;
        try{Require(!c.CanAcknowledgeFault(out _) && !c.TryAcknowledgeFault("contact mismatch",out _) && item.Owner==null && g.HeldItem==null,"Unaligned grip accepted or claimed item.");}
        finally{g.Contact.localPosition=contact;}
        Require(!c.TryAcknowledgeFault(" ",out _) && !c.TryAcknowledgeMaterialFault("wrong API",out _),"Required reason/material-only contract bypassed.");
        var position=item.Body.position;var rotation=item.Body.rotation;var joints=Joints();int receipts=t.FactoryTransfers.Count;
        Require(c.TryAcknowledgeFault("집기 전 원래 상품·실제 접촉 정렬·FK/IK 확인",out error),error);await Task.Delay(180);
        Preserved(2,ProductLocation.Input,false);
        Require(c.TryExecute(CellRunCommand.Resume,out error),error);await FaultAt(6,14);
        Require(item.Owner==g && g.HeldItem==item && t.TryGet(id,out var held) && held.Location==ProductLocation.Scara &&
            t.FactoryTransfers.Count(r=>r.Id==id && r.Location==ProductLocation.Scara)==1 && t.FactoryTransfers.Count(r=>r.Id==id && r.Location==ProductLocation.MainConveyor)==0,"Grip duplicated or release already ran.");
        Require(c.CanAcknowledgeFault(out error),error);
        // Same pose mismatch with intact ownership must block release acknowledgement.
        contact=g.Contact.localPosition;g.Contact.localPosition+=Vector3.right*.03f;
        try{Require(!c.CanAcknowledgeFault(out _) && !c.TryAcknowledgeFault("bad held contact",out _) && item.Owner==g && g.HeldItem==item,"Broken held contact accepted or released item.");}
        finally{g.Contact.localPosition=contact;}
        var endpoint=l.MainEntry.position;l.MainEntry.position+=Vector3.right*.04f;
        try{Require(!c.CanAcknowledgeFault(out _) && !c.TryAcknowledgeFault("changed endpoint",out _),"Changed release endpoint accepted.");}
        finally{l.MainEntry.position=endpoint;}
        position=item.Body.position;rotation=item.Body.rotation;joints=Joints();receipts=t.FactoryTransfers.Count;
        Require(c.TryAcknowledgeFault("놓기 전 원래 상품 보유·실제 놓기 위치·주 레일·퇴피 경로 확인",out error),error);await Task.Delay(180);
        Preserved(6,ProductLocation.Scara,true);
        Require(t.FactoryMainCount==0 && t.FactoryTransfers.Count(r=>r.Id==id && r.Location==ProductLocation.MainConveyor)==0,"Acknowledgement released before Resume.");
        Require(c.TryExecute(CellRunCommand.Resume,out error),error);await Until(()=>c.Completed,65);
        Require(t.Count==1 && t.FactoryCompletedCount==1 && t.FactoryResidentCount==0 && t.FactoryUncertainCount==0 && item.Owner==null && g.HeldItem==null &&
            t.FactoryTransfers.Count(r=>r.Id==id && r.Location==ProductLocation.Input)==1 && t.FactoryTransfers.Count(r=>r.Id==id && r.Location==ProductLocation.Scara)==1 &&
            t.FactoryTransfers.Count(r=>r.Id==id && r.Location==ProductLocation.MainConveyor)==1 && t.FactoryTransfers.Count(r=>r.Id==id && r.Location==ProductLocation.OutputA)==1,"Command recovery duplicated registration/grip/release/completion.");
        var report=new {passed=true,registered=1,completed=1,resident=0,uncertain=0,id,gripStep2Recovered=true,releaseStep6Recovered=true,
            realAlignmentRequired=true,changedReleasePointRejected=true,pausedBeforeEachAction=true,originalGripAndReleaseOnce=true,uiCallbacksInvoked=false,inputInjected=false,buttonClicked=false};
        Directory.CreateDirectory("Logs/SingleProcess");File.WriteAllText("Logs/SingleProcess/command-recovery-verification.json",JsonConvert.SerializeObject(report,Formatting.Indented));return report;

        void Preserved(int step,ProductLocation location,bool holding)
        {
            Require(c.State==CellRunState.Paused && c.RobotStep==step && c.ActiveJobCount==1 && !t.IsFaulted && t.TryGet(id,out var record) && record.Location==location &&
                item.Body.position==position && RobotGripper.RotationError(item.Body.rotation,rotation)<.001f && Joints().SequenceEqual(joints) && t.FactoryTransfers.Count==receipts &&
                (holding?item.Owner==g && g.HeldItem==item:item.Owner==null && g.HeldItem==null) && t.WaitingSnapshot().Count==0 && t.FactoryStorageSlot(id)==null,"Acknowledgement changed stage/pose/ownership/FIFO/slot or executed command.");
            Require(root.Q<Label>("recovery-status").text.Contains("명시 해제 완료") && root.Q<Button>("run-Resume").enabledInHierarchy,"UI did not reflect acknowledged command step.");
        }
        async Task FaultAt(int step,int seconds)
        {
            await Until(()=>c.Phase==FactoryProcessController.ProcessPhase.Supply && c.RobotStep==step,seconds);
            c.enabled=false;await Task.Delay(70);c.enabled=true;await Task.Delay(160);
            Require(c.IsFaulted && c.RobotStep==step,"Did not retain the command checkpoint.");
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
