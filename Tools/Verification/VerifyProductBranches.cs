using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LineWatch;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

public static class VerifyProductBranches
{
    public static Task<object> RunB()=>Run(FactoryProductKind.PlasticBox);
    public static Task<object> RunC()=>Run(FactoryProductKind.Can);
    private static async Task<object> Run(FactoryProductKind kind)
    {
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused && Time.timeScale==1,"Use fresh normal-clock Play with test automatic start disabled.");
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var l=c.GetComponent<FactoryProcessLayout>();var t=c.GetComponent<CellProductTracker>();
        Require(!c.Started && t.Count==0,"Fixture already started.");
        if(kind==FactoryProductKind.PlasticBox)Require(!c.TrySelectSampleKind((FactoryProductKind)99,out _) && !c.Started && t.Count==0,"Undefined kind altered registration.");
        Require(c.TrySelectSampleKind(kind,out var error),error);
        var selected=l.Branches.Single(b=>b.Kind==kind);var original=l.InitialStock.First(p=>p.Kind==kind).Item;
        var idle=l.Branches.Where(b=>b.Kind!=kind).ToArray();var idleVersions=idle.Select(b=>b.Robot.CommandVersion).ToArray();
        Require(c.TryExecute(CellRunCommand.Start,out error),error);
        string destination=kind==FactoryProductKind.PlasticBox?"B":"C";string id=destination+"-000001";
        var output=kind==FactoryProductKind.PlasticBox?ProductLocation.OutputB:ProductLocation.OutputC;
        var belt=kind==FactoryProductKind.PlasticBox?ProductLocation.OutfeedB:ProductLocation.OutfeedC;
        var packing=kind==FactoryProductKind.PlasticBox?ProductLocation.PackingB:ProductLocation.PackingC;
        Require(!c.TrySelectSampleKind(FactoryProductKind.Carton,out _) && c.SampleKind==kind && c.ProductId==id,"Running kind switch changed the active product.");
        bool sawBelt=false,sawPacking=false;var started=DateTime.UtcNow;
        while(!c.Completed)
        {
            Require(!c.IsFaulted && !t.IsFaulted,c.LastError??t.FaultReason);
            Require(t.Count==1 && c.ProductId==id && original.ProductId==id && original.ProductTracker==t,"Single ID/body changed.");
            Require(t.TryGet(id,out var record) && record.Destination.ToString()==destination,"Product destination mismatch.");
            Require(t.FactoryCompletedCount==(record.Location==output?1:0),"Counted completion before the matching terminal robot release.");
            var expected=record.Location==ProductLocation.Scara?l.SupplyRobot.GetComponent<RobotGripper>():record.Location==ProductLocation.Fanuc?l.Classifier.GetComponent<RobotGripper>():record.Location==packing?selected.Robot.GetComponent<RobotGripper>():null;
            Require(original.Owner==expected && (expected==null || expected.HeldItem==original),"Recorded/actual role ownership mismatch.");
            if(record.Location==belt)sawBelt=true;if(record.Location==packing)sawPacking=true;
            Require(idleVersions.SequenceEqual(idle.Select(b=>b.Robot.CommandVersion)) && idle.All(b=>b.Robot.GetComponent<RobotGripper>().HeldItem==null),"A different terminal robot moved or took the product.");
            Require((DateTime.UtcNow-started).TotalSeconds<65,"Selected branch timed out.");await Task.Delay(10);
        }
        Require(sawBelt && sawPacking,"Missing actual conveyor/terminal grip observation.");
        var expectedRoute=new[]{ProductLocation.Input,ProductLocation.Scara,ProductLocation.Handoff,ProductLocation.Fanuc,belt,packing,output};
        Require(t.FactoryTransfers.Select(r=>r.Location).SequenceEqual(expectedRoute) && t.FactoryTransfers.All(r=>r.Id==id),"Same-ID branch receipts failed.");
        Require(t.FactoryTransfers.Last().RobotId==selected.Robot.name && original.Owner==null && original.gameObject.activeInHierarchy,"Final matching robot release/body failed.");
        float finalError=Vector3.Distance(original.Body.position,selected.StorageSlots[0].position);
        Require(finalError<=RobotGripper.PositionToleranceMetres && t.FactoryCompletedCount==1 && t.FactoryResidentCount==0 && t.FactoryUncertainCount==0,"Final slot/conservation failed.");
        await Task.Delay(80);
        var ui=l.GetComponent<UIDocument>().rootVisualElement.Query<Label>().ToList();
        Require(ui.Any(label=>label.text.Contains(destination+" · ")) && ui.Any(label=>label.text.Contains(selected.Robot.name.Split('_')[0]+" 적재")),"Selected branch UI text missing.");
        Directory.CreateDirectory("Logs/SingleProcess");ScreenCapture.CaptureScreenshot("Logs/SingleProcess/product-"+destination.ToLowerInvariant()+"-completed.png");await Task.Delay(100);
        var normal=new {registered=t.Count,completed=t.FactoryCompletedCount,resident=t.FactoryResidentCount,uncertain=t.FactoryUncertainCount,finalErrorMetres=finalError,
            terminalRobot=selected.Robot.name,slot=selected.StorageSlots[0].name,transfers=t.FactoryTransfers.Select(r=>new {r.Id,location=r.Location.ToString(),r.RobotId}).ToArray()};
        bool? restoredFaultLatched=null;
        if(kind==FactoryProductKind.Can)
        {
            original.gameObject.SetActive(false);await Task.Delay(100);
            Require(t.IsFaulted && c.IsFaulted && t.FactoryUncertainCount==1 && t.FactoryCompletedCount==0,"OutputC disappearance was counted as normal completion.");
            original.gameObject.SetActive(true);await Task.Delay(100);
            Require(t.IsFaulted && c.IsFaulted && !c.TryExecute(CellRunCommand.Start,out _),"Restored C product auto-cleared the fault.");restoredFaultLatched=true;
        }
        var report=new {passed=true,kind=kind.ToString(),productId=id,normal,kindSwitchRejected=true,otherTerminalRobotsIdle=true,restoredFaultLatched,buttonInputInjected=false};
        File.WriteAllText("Logs/SingleProcess/product-"+destination.ToLowerInvariant()+"-verification.json",JsonConvert.SerializeObject(report,Formatting.Indented));return report;
    }
    private static void Require(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
}
