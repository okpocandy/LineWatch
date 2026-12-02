using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LineWatch;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;

public static class VerifySingleProductA
{
    public static async Task<object> Run()
    {
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused && Time.timeScale==1,"Use fresh normal-clock A demo.");
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var l=c.GetComponent<FactoryProcessLayout>();var t=c.GetComponent<CellProductTracker>();
        Require(c.Started && !c.IsFaulted,c.LastError??"A demo did not start.");
        string id=c.ProductId;Require(id=="A-000001" && t.Count==1,"Single ID registration failed.");
        Require(!c.TryExecute(CellRunCommand.Start,out _),"Duplicate start accepted.");
        var version=l.SupplyRobot.CommandVersion;
        Require(!l.SupplyRobot.Axis1.MoveTo(l.SupplyRobot.Axis1.CurrentPosition) && version==l.SupplyRobot.CommandVersion,"Manual/automatic command conflict allowed.");
        Require(t.TryGetItem(id,out var item),"Original product missing.");
        bool paused=false; string pausedOwner=null; var started=DateTime.UtcNow;
        while(!c.Completed)
        {
            Require(!c.IsFaulted && !t.IsFaulted,c.LastError??t.FaultReason);
            Require(t.Count==1 && c.ProductId==id && item.ProductId==id && item.ProductTracker==t,"Product identity changed.");
            Require(t.TryGet(id,out var record),"Logical record missing.");
            Require(t.FactoryCompletedCount==(record.Location==ProductLocation.OutputA?1:0),"Counted completion before terminal robot release.");
            var expected=record.Location==ProductLocation.Scara?l.SupplyRobot.GetComponent<RobotGripper>():record.Location==ProductLocation.Fanuc?l.Classifier.GetComponent<RobotGripper>():record.Location==ProductLocation.PackingA?l.Branches[0].Robot.GetComponent<RobotGripper>():null;
            Require(item.Owner==expected && (expected==null || expected.HeldItem==item),"Actual ownership differs from the record.");
            if(!paused && item.Owner!=null)
            {
                pausedOwner=item.Owner.name;
                Require(c.TryExecute(CellRunCommand.Pause,out var error),error);await Task.Delay(80);
                var position=item.Body.position;var rotation=item.Body.rotation;var owner=item.Owner;var fifo=t.WaitingSnapshot().ToArray();var receipts=t.FactoryTransfers.Count;var location=record.Location;
                Require(c.TryExecute(CellRunCommand.Resume,out error),error);
                Require(c.TryExecute(CellRunCommand.Stop,out error),error);await Task.Delay(250);
                Require(Vector3.Distance(position,item.Body.position)<.00001f && RobotGripper.RotationError(rotation,item.Body.rotation)<.001f && item.Owner==owner && owner.HeldItem==item,"Pause/Stop changed held product.");
                Require(t.TryGet(id,out record) && record.Location==location && t.FactoryTransfers.Count==receipts && fifo.SequenceEqual(t.WaitingSnapshot()),"Pause/Stop changed ID/slot/FIFO/receipts.");
                Require(c.TryExecute(CellRunCommand.Start,out error),error);paused=true;
            }
            Require((DateTime.UtcNow-started).TotalSeconds<65,"A full route timed out.");
            await Task.Delay(10);
        }
        Require(paused,"No held-product interruption was exercised.");
        Require(t.Count==1 && t.FactoryCompletedCount==1 && t.FactoryResidentCount==0 && t.FactoryUncertainCount==0 && item.Owner==null,"Normal conservation/ownership failed.");
        var expectedRoute=new[]{ProductLocation.Input,ProductLocation.Scara,ProductLocation.Handoff,ProductLocation.Fanuc,ProductLocation.OutfeedA,ProductLocation.PackingA,ProductLocation.OutputA};
        Require(t.FactoryTransfers.Select(r=>r.Location).SequenceEqual(expectedRoute) && t.FactoryTransfers.All(r=>r.Id==id),"Same-ID route/terminal release receipts failed.");
        float finalError=Vector3.Distance(item.Body.position,l.Branches[0].StorageSlots[0].position);
        Require(finalError<=RobotGripper.PositionToleranceMetres && !c.TryExecute(CellRunCommand.Start,out _),"Final slot evidence or one-shot protection failed.");
        var normal=new {registered=t.Count,completed=t.FactoryCompletedCount,resident=t.FactoryResidentCount,uncertain=t.FactoryUncertainCount,finalErrorMetres=finalError,visible=item.gameObject.activeInHierarchy,
            transfers=t.FactoryTransfers.Select(r=>new {r.Id,location=r.Location.ToString(),r.RobotId}).ToArray()};
        Directory.CreateDirectory("Logs/SingleProcess");await Task.Delay(80);
        ScreenCapture.CaptureScreenshot("Logs/SingleProcess/product-a-completed.png");await Task.Delay(100);
        // Representative physical mismatch: the retained final product disappears, then returns. Its fault must stay latched.
        item.gameObject.SetActive(false);await Task.Delay(100);
        Require(t.IsFaulted && c.IsFaulted && t.FactoryUncertainCount==1 && t.FactoryCompletedCount==0,"Missing retained product was counted as normal completion.");
        item.gameObject.SetActive(true);t.enabled=false;t.enabled=true;c.enabled=false;c.enabled=true;await Task.Delay(100);
        Require(t.IsFaulted && c.IsFaulted && !c.TryExecute(CellRunCommand.Start,out _) && !c.TryExecute(CellRunCommand.Reset,out _),"Return/re-enable cleared a fault or allowed unimplemented recovery.");
        var report=new {passed=true,productId=id,normal,pausedOwner,pauseResumeStopStartPreserved=true,duplicateStartRejected=true,manualCommandRejected=true,
            restoredObjectRemainsFaulted=true,uncertainAfterMismatch=t.FactoryUncertainCount,buttonInputInjected=false};
        Directory.CreateDirectory("Logs/SingleProcess");File.WriteAllText("Logs/SingleProcess/product-a-verification.json",JsonConvert.SerializeObject(report,Formatting.Indented));
        return report;
    }
    private static void Require(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
}
