using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LineWatch;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

public static class VerifyFactoryPreGripRecovery
{
    public static async Task<object> Run()
    {
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused && Time.timeScale==1,"Use fresh single A fixture.");
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var t=c.GetComponent<CellProductTracker>();var l=c.GetComponent<FactoryProcessLayout>();
        Require(!c.Started && !c.IsBatch && t.Count==0,"Use untouched single A fixture.");
        Require(c.TryExecute(CellRunCommand.Start,out var error),error);
        await Until(()=>c.ActiveJobCount==1 && c.RobotStep==1 && l.SupplyRobot.IsTrajectoryMoving,8);
        c.enabled=false;await Task.Delay(80);c.enabled=true;await Task.Delay(120);
        Require(c.IsFaulted && c.RobotStep==1 && c.ActiveJobCount==1,"Re-enable cleared fault or discarded retained descent.");
        var record=t.Snapshot().Single();string id=record.Id;Require(t.TryGetItem(id,out var item),"Original missing.");
        Require(record.Location==ProductLocation.Input && item.Owner==null,"Probe was already held.");
        var position=item.Body.position;var rotation=item.Body.rotation;var joints=Joints();int receipts=t.FactoryTransfers.Count;
        var waiting=t.WaitingSnapshot().ToArray();var slot=t.FactoryStorageSlot(id);string fault=c.LastError;
        Require(c.CanAcknowledgeFault(out error),error);
        Require(!c.CanAcknowledgeMaterialFault(out _) && !c.TryAcknowledgeMaterialFault("robot fault",out _),"Material-only API widened its contract.");
        Require(!c.TryAcknowledgeFault("  ",out _) && c.IsFaulted,"Accepted blank reason.");
        var entry=l.MainEntry.position;l.MainEntry.position+=Vector3.right*.04f;
        try{Require(!c.CanAcknowledgeFault(out _) && !c.TryAcknowledgeFault("changed drop",out _),"Accepted changed retained drop station.");}
        finally{l.MainEntry.position=entry;}
        Require(c.CanAcknowledgeFault(out error),error);
        Require(c.IsFaulted && c.LastRecoveryUtc==null && c.RobotStep==1 && item.Body.position==position && Joints().SequenceEqual(joints),"Readiness moved robot/cargo or cleared fault.");
        const string reason="S01 집기 전 하강 중 관리자 복원, 원래 상품·기준점·IK·빈 집게 확인";
        Require(c.TryAcknowledgeFault(reason,out error),error);await Task.Delay(220);
        Require(c.State==CellRunState.Paused && !t.IsFaulted && c.RobotStep==1 && c.ActiveJobCount==1 && item.Owner==null &&
            item.Body.position==position && RobotGripper.RotationError(item.Body.rotation,rotation)<.001f && Joints().SequenceEqual(joints) &&
            t.FactoryTransfers.Count==receipts && t.FactoryStorageSlot(id)==slot && t.WaitingSnapshot().SequenceEqual(waiting) && t.TryGet(id,out var retained) && retained.Location==ProductLocation.Input &&
            c.LastAcknowledgedFaultReason==fault && c.LastRecoveryReason==reason,"Acknowledgement changed retained descent/product/slot/FIFO or auto-resumed.");
        var root=c.GetComponent<UIDocument>().rootVisualElement;
        Require(root.Q<Label>("recovery-status").text.Contains("명시 해제 완료") && root.Q<Button>("run-Resume").enabledInHierarchy && root.Q<Label>("recovery-record").text.Contains(reason),"Recovery UI did not follow common robot recovery API.");
        Require(c.TryExecute(CellRunCommand.Resume,out error),error);await Until(()=>c.Completed,65);
        Require(t.Count==1 && t.FactoryCompletedCount==1 && t.FactoryResidentCount==0 && t.FactoryUncertainCount==0 && t.FactoryTransfers.Count(r=>r.Id==id && r.Location==ProductLocation.Input)==1 &&
            t.FactoryTransfers.Count(r=>r.Id==id && r.Location==ProductLocation.Scara)==1 && t.FactoryTransfers.Count(r=>r.Id==id && r.Location==ProductLocation.OutputA)==1,"Resumed descent duplicated registration/grip/completion or did not finish.");
        var normal=new {registered=1,completed=1,resident=0,uncertain=0,id,retainedStep=1};
        // Consistent holding is now supported and is covered by VerifyFactoryHeldRecovery.
        var report=new {passed=true,normal,pausedAndRetainedDescent=true,dropChangeRejected=true,materialOnlyApiStillRestricted=true,reasonRequired=true,
            resumedOriginalOnce=true,buttonClicked=false,inputInjected=false,uiCallbacksInvoked=false};
        Directory.CreateDirectory("Logs/SingleProcess");File.WriteAllText("Logs/SingleProcess/pregrip-recovery-verification.json",JsonConvert.SerializeObject(report,Formatting.Indented));return report;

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
