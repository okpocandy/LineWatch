using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using LineWatch;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

public static class VerifyFactoryControls
{
    public static async Task<object> Run()
    {
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused && Time.timeScale==1,"Use fresh normal-clock control fixture.");
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var t=c.GetComponent<CellProductTracker>();var demo=c.GetComponent<FactoryMaterialDemo>();
        Require(!c.Started && !c.IsBatch && demo.enabled && !demo.ManualControl,"Use untouched single A fixture.");
        int frame=Time.frameCount;await Task.Delay(250);Require(Time.frameCount>frame,"Play is not advancing.");
        var root=c.GetComponent<UIDocument>().rootVisualElement;var states=new List<object>();
        ReadState("ready");
        Require(root.Q<Button>("run-Start").enabledInHierarchy && !root.Q<Button>("run-Resume").enabledInHierarchy,"Initial command availability failed.");
        Require(!c.CanExecute(CellRunCommand.Reset,out _) && !c.CanExecute((CellRunCommand)999,out _) && !c.CanRequestShipment((ProductDestination)999,out _),"Unsupported command/destination accepted.");
        Require(c.TryExecute(CellRunCommand.Start,out var error),error);await Task.Delay(250);ReadState("running");
        Require(demo.ManualControl && !demo.IsAutomatic && !c.TryExecute(CellRunCommand.Start,out _),"Explicit command did not cancel remaining automatic logistics or duplicate Start accepted.");
        Require(c.TryExecute(CellRunCommand.Pause,out error),error);await Task.Delay(200);ReadState("paused");
        Require(root.Q<Button>("run-Resume").enabledInHierarchy && !root.Q<Button>("run-Start").enabledInHierarchy,"Paused command availability failed.");
        var waiting=t.WaitingSnapshot().ToArray();int count=t.Count,receipts=t.FactoryTransfers.Count;var id=t.Snapshot().Single().Id;
        Require(t.TryGetItem(id,out var item),"Original item missing.");var pose=item.Body.position;var slot=t.FactoryStorageSlot(id);
        for(int i=0;i<30;i++)foreach(var d in new[]{ProductDestination.A,ProductDestination.B,ProductDestination.C})
        {c.CanRequestShipment(d,out _);c.CanRequestRefill((FactoryProductKind)d,out _);}
        Require(c.State==CellRunState.Paused && !t.IsFaulted && t.Count==count && t.FactoryTransfers.Count==receipts && waiting.SequenceEqual(t.WaitingSnapshot()) &&
            item.Body.position==pose && t.FactoryStorageSlot(id)==slot,"Availability query changed the process.");
        Directory.CreateDirectory("Logs/SingleProcess");ScreenCapture.CaptureScreenshot("Logs/SingleProcess/controls-paused.png");await Task.Delay(80);
        Require(c.TryExecute(CellRunCommand.Resume,out error),error);Require(c.TryExecute(CellRunCommand.Stop,out error),error);await Task.Delay(200);ReadState("stopped");
        Require(root.Q<Button>("run-Start").enabledInHierarchy && !root.Q<Button>("run-Stop").enabledInHierarchy && !c.TryExecute(CellRunCommand.Stop,out _),"Stopped command availability failed.");
        Require(c.TryExecute(CellRunCommand.Start,out error),error);await Until(()=>c.Completed,65);await Task.Delay(200);ReadState("completed");
        Require(t.Count==1 && t.FactoryCompletedCount==1 && t.FactoryResidentCount==0 && t.FactoryUncertainCount==0,"Single item did not finish.");
        Require(root.Q<Button>("ship-A").enabledInHierarchy && !root.Q<Button>("ship-B").enabledInHierarchy && !root.Q<Button>("ship-C").enabledInHierarchy &&
            root.Q<Button>("refill-A").enabledInHierarchy && root.Q<Button>("refill-B").enabledInHierarchy && root.Q<Button>("refill-C").enabledInHierarchy,"Completed material availability failed.");
        Require(root.Q<Label>("control-mode").text.Contains("수동"),"Manual mode was not displayed.");
        ScreenCapture.CaptureScreenshot("Logs/SingleProcess/controls-completed.png");await Task.Delay(100);
        Require(c.TryRequestShipment(ProductDestination.A,out error),error);await Task.Delay(200);ReadState("shipping");
        Require(!root.Q<Button>("ship-A").enabledInHierarchy && !root.Q<Button>("refill-A").enabledInHierarchy && !c.TryRequestShipment(ProductDestination.A,out _),"In-flight material buttons/rejection failed.");
        await Until(()=>c.Completed,12);await Task.Delay(200);ReadState("shipped");
        Require(t.FactoryShippedCount==1 && t.FactoryCompletedCount==1 && t.FactoryOnsiteCompletedCount==0 && !root.Q<Button>("ship-A").enabledInHierarchy,"Shipment status/count mismatch.");
        Require(c.TryRequestRefill(FactoryProductKind.Carton,out error),error);await Task.Delay(200);ReadState("receiving");
        var incoming=t.Snapshot().Single(r=>r.Location==ProductLocation.Receiving);Require(t.TryGetItem(incoming.Id,out var missing),"Missing physical incoming item.");
        missing.gameObject.SetActive(false);await Task.Delay(200);ReadState("faulted");
        Require(c.IsFaulted && t.IsFaulted && t.FactoryUncertainCount==1 && root.Query<Button>().ToList().All(b=>!b.enabledInHierarchy),"Fault did not lock all controls.");
        Require(root.Q<Label>(className:"factory-title").ClassListContains("status-fault"),"Fault color missing.");
        var report=new {passed=true,states,queryHasNoSideEffects=true,manualTakeover=true,normalCompleted=1,shipped=1,receivingFaultLocked=true,uiCallbacksInvoked=false,inputInjected=false};
        File.WriteAllText("Logs/SingleProcess/controls-verification.json",JsonConvert.SerializeObject(report,Formatting.Indented));return report;

        void ReadState(string name)
        {
            foreach(var command in new[]{CellRunCommand.Start,CellRunCommand.Pause,CellRunCommand.Resume,CellRunCommand.Stop})
                Require(root.Q<Button>("run-"+command).enabledInHierarchy==c.CanExecute(command,out _),"UI/API disagree: "+name+" / "+command);
            for(int i=0;i<3;i++)
            {
                var d=(ProductDestination)i;
                Require(root.Q<Button>("ship-"+d).enabledInHierarchy==c.CanRequestShipment(d,out _) &&
                    root.Q<Button>("refill-"+d).enabledInHierarchy==c.CanRequestRefill((FactoryProductKind)i,out _),"UI/material API disagree: "+name+" / "+d);
            }
            var buttons=root.Query<Button>().ToList().Where(b=>b.name!="acknowledge-material-fault").ToList();Require(buttons.Count==10,"Unexpected control count.");
            foreach(var button in buttons)
                Require(button.worldBound.width>50 && button.worldBound.height>=30 && root.worldBound.Contains(button.worldBound.min) && root.worldBound.Contains(button.worldBound.max) && !string.IsNullOrEmpty(button.tooltip),"Clipped/small/unexplained button: "+button.name);
            for(int i=0;i<buttons.Count;i++)for(int j=i+1;j<buttons.Count;j++)Require(!buttons[i].worldBound.Overlaps(buttons[j].worldBound),"Overlapping buttons.");
            states.Add(new {name,enabled=buttons.Where(b=>b.enabledInHierarchy).Select(b=>b.name).ToArray(),rootSize=new[]{root.layout.width,root.layout.height}});
        }
        async Task Until(Func<bool> condition,int seconds)
        {
            var start=DateTime.UtcNow;
            while(!condition())
            {Require(!c.IsFaulted && !t.IsFaulted,c.LastError??t.FaultReason);Require((DateTime.UtcNow-start).TotalSeconds<seconds,"Timed out.");await Task.Delay(15);}
        }
    }
    private static void Require(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
}
