using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using LineWatch;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;

public static class VerifyFactoryBatch
{
    public static async Task<object> Run()
    {
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused && Time.timeScale==1,"Use fresh normal-clock batch fixture.");
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var l=c.GetComponent<FactoryProcessLayout>();var t=c.GetComponent<CellProductTracker>();
        Require(!c.Started && c.IsBatch && t.Count==0,"Batch already started or fixture is single-product mode.");
        var stock=l.InitialStock.ToArray();Require(stock.Length==9,"Use the authored nine original products.");
        for(int i=0;i<stock.Length;i++)for(int j=i+1;j<stock.Length;j++)
            Require(!stock[i].GetComponent<BoxCollider>().bounds.Intersects(stock[j].GetComponent<BoxCollider>().bounds),"Initial stock colliders overlap.");
        var fullSlots=l.GetBranch(FactoryProductKind.Carton).StorageSlots.ToArray();
        var started=DateTime.UtcNow;bool capacityRestored=false;
        SetASlots(l,fullSlots.Take(2).ToArray());
        try
        {
            Require(c.TryExecute(CellRunCommand.Start,out var error),error);
            var ids=stock.Select((p,i)=>p.Destination+"-"+(i+1).ToString("000000")).ToArray();
            Require(t.Count==9 && t.WaitingSnapshot().SequenceEqual(ids),"Finite stock registration/FIFO order failed.");
            Require(!c.TryExecute(CellRunCommand.Start,out _) && !c.TrySelectSampleKind(FactoryProductKind.Can,out _),"Duplicate start/kind switch accepted.");
            Require(!l.SupplyRobot.Axis1.MoveTo(l.SupplyRobot.Axis1.CurrentPosition),"External manual axis command accepted.");
            int maxJobs=0,maxMoving=0,maxHeld=0,maxMain=0;bool paused=false,storageWait=false;
            while(!c.Completed)
            {
                Healthy();
                maxJobs=Math.Max(maxJobs,c.ActiveJobCount);maxHeld=Math.Max(maxHeld,t.Snapshot().Count(r=>t.TryGetItem(r.Id,out var item) && item.Owner!=null));
                int moving=(l.Classifier.IsTcpMoving?1:0)+(l.SupplyRobot.IsTrajectoryMoving?1:0)+l.Branches.Count(b=>b.Robot.IsTrajectoryMoving);
                maxMoving=Math.Max(maxMoving,moving);maxMain=Math.Max(maxMain,t.FactoryMainCount);
                if(!paused && c.ActiveJobCount>=2 && maxHeld>0 && t.WaitingSnapshot().Count>0)
                {
                    Require(c.TryExecute(CellRunCommand.Pause,out error),error);await Task.Delay(100);
                    var before=t.Snapshot().ToDictionary(r=>r.Id,r=>{t.TryGetItem(r.Id,out var item);return new {r.Location,position=item.Body.position,rotation=item.Body.rotation,owner=item.Owner,slot=t.FactoryStorageSlot(r.Id)};});
                    var waiting=t.WaitingSnapshot().ToArray();var main=t.FactoryMainSnapshot();var a=t.FactoryBranchSnapshot(ProductDestination.A);var b=t.FactoryBranchSnapshot(ProductDestination.B);var cc=t.FactoryBranchSnapshot(ProductDestination.C);int receipts=t.FactoryTransfers.Count;
                    Require(c.TryExecute(CellRunCommand.Resume,out error),error);Require(c.TryExecute(CellRunCommand.Stop,out error),error);await Task.Delay(300);
                    foreach(var pair in before)
                    {
                        Require(t.TryGetItem(pair.Key,out var item) && t.TryGet(pair.Key,out var record) && record.Location==pair.Value.Location &&
                            Vector3.Distance(item.Body.position,pair.Value.position)<.00001f && RobotGripper.RotationError(item.Body.rotation,pair.Value.rotation)<.001f && item.Owner==pair.Value.owner && t.FactoryStorageSlot(pair.Key)==pair.Value.slot,"Pause/Stop changed product pose/owner/record/slot.");
                    }
                    Require(waiting.SequenceEqual(t.WaitingSnapshot()) && main.SequenceEqual(t.FactoryMainSnapshot()) && a.SequenceEqual(t.FactoryBranchSnapshot(ProductDestination.A)) && b.SequenceEqual(t.FactoryBranchSnapshot(ProductDestination.B)) && cc.SequenceEqual(t.FactoryBranchSnapshot(ProductDestination.C)) && receipts==t.FactoryTransfers.Count,"Pause/Stop changed FIFO/receipts.");
                    Require(c.TryExecute(CellRunCommand.Start,out error),error);paused=true;
                }
                if(!storageWait && c.ClassifierWaitReason!=null && c.ClassifierWaitReason.Contains("A 적재 슬롯"))
                {
                    var main=t.FactoryMainSnapshot();Require(main.Length>0,"No FIFO head for capacity wait.");
                    string head=main[0];Require(t.TryGetItem(head,out var item),"Waiting original missing.");var position=item.Body.position;
                    int picks=t.FactoryTransfers.Count(r=>r.Location==ProductLocation.Fanuc);
                    await Task.Delay(350);Healthy();
                    Require(c.State==CellRunState.Running && t.FactoryMainSnapshot()[0]==head && Vector3.Distance(item.Body.position,position)<.00001f && t.FactoryTransfers.Count(r=>r.Location==ProductLocation.Fanuc)==picks,
                        "Full storage faulted, bypassed FIFO, or moved its waiting head.");
                    SetASlots(l,fullSlots);capacityRestored=true;storageWait=true;
                }
                Require((DateTime.UtcNow-started).TotalSeconds<140,"Finite batch did not drain within the bounded verification.");await Task.Delay(10);
            }
            Healthy();
            Require(paused && storageWait && c.MainBackpressureSeconds>0 && c.DestinationBackpressureSeconds>0 && maxMoving>=2 && maxJobs>=2,"Missing real overlap or representative buffer/storage wait.");
            Require(t.Count==9 && t.FactoryCompletedCount==9 && t.FactoryResidentCount==0 && t.FactoryUncertainCount==0 && c.ActiveJobCount==0,"Final batch conservation/drain failed.");
            Require(t.FactoryTransfers.Where(r=>r.Location==ProductLocation.Input).Select(r=>r.Id).SequenceEqual(ids) &&
                t.FactoryTransfers.Where(r=>r.Location==ProductLocation.Fanuc).Select(r=>r.Id).SequenceEqual(ids),"Supply/classifier FIFO changed.");
            var records=t.Snapshot();var occupied=records.Select(r=>t.FactoryStorageSlot(r.Id)).ToArray();Require(occupied.Distinct().Count()==9,"Two products own the same terminal slot.");
            var terminal=new List<object>();
            foreach(var d in new[]{ProductDestination.A,ProductDestination.B,ProductDestination.C})
            {
                var branch=l.Branches.Single(b=>FactoryProduct.DestinationFor(b.Kind)==d);
                var branchRecords=records.Where(r=>r.Destination==d).ToArray();Require(branchRecords.Length==3,"Wrong destination count.");
                var expectedPacking=d==ProductDestination.A?ProductLocation.PackingA:d==ProductDestination.B?ProductLocation.PackingB:ProductLocation.PackingC;
                Require(t.FactoryTransfers.Where(r=>r.Location==expectedPacking).Select(r=>r.Id).SequenceEqual(ids.Where(id=>id.StartsWith(d+"-"))),"Branch packing FIFO changed.");
                foreach(var r in branchRecords)
                {
                    Require(t.TryGetItem(r.Id,out var item) && item.Owner==null && item.IsReady,"Completed original body missing/held.");var slot=t.FactoryStorageSlot(r.Id);
                    Require(branch.StorageSlots.Contains(slot) && Vector3.Distance(item.Body.position,slot.position)<=RobotGripper.PositionToleranceMetres,"Product is outside its reserved destination slot.");
                    Require(t.FactoryTransfers.Count(e=>e.Id==r.Id)==8 && t.FactoryTransfers.Last(e=>e.Id==r.Id).RobotId==branch.Robot.name,"Missing/double-counted physical hand-off receipt.");
                }
                terminal.Add(new {destination=d.ToString(),completed=3,robot=branch.Robot.name,slots=branchRecords.Select(r=>t.FactoryStorageSlot(r.Id).name).ToArray()});
            }
            await Task.Delay(100);Directory.CreateDirectory("Logs/SingleProcess");ScreenCapture.CaptureScreenshot("Logs/SingleProcess/batch-completed.png");await Task.Delay(100);
            var normal=new {registered=9,completed=9,resident=0,uncertain=0,terminal,maxJobs,maxMoving,maxHeld,maxMain,c.MainBackpressureSeconds,c.DestinationBackpressureSeconds};
            // One physical mismatch after the batch: only the missing ID becomes uncertain, while other completed goods remain confirmed.
            var lost=records.Last(r=>r.Destination==ProductDestination.C);Require(t.TryGetItem(lost.Id,out var missing),"Missing final probe item.");
            missing.gameObject.SetActive(false);await Task.Delay(120);
            Require(t.IsFaulted && c.IsFaulted && t.FactoryUncertainCount==1 && t.FactoryCompletedCount==8 && t.FactoryResidentCount==0,"A single missing body corrupted the whole-batch conservation.");
            missing.gameObject.SetActive(true);t.enabled=false;t.enabled=true;c.enabled=false;c.enabled=true;await Task.Delay(100);
            Require(t.IsFaulted && c.IsFaulted && t.FactoryUncertainCount==1 && !c.TryExecute(CellRunCommand.Start,out _),"Return/re-enable auto-cleared a batch fault.");
            var report=new {passed=true,normal,pausedWithNonemptyFifo=paused,storageWaitAndResume=storageWait,perIdFaultConservation=new {registered=9,completed=8,resident=0,uncertain=1},buttonInputInjected=false,
                receipts=t.FactoryTransfers.Select(r=>new {r.Id,location=r.Location.ToString(),r.RobotId}).ToArray()};
            File.WriteAllText("Logs/SingleProcess/batch-verification.json",JsonConvert.SerializeObject(report,Formatting.Indented));
            return new {passed=true,normal,pausedWithNonemptyFifo=paused,storageWaitAndResume=storageWait,faultRemainsLatched=true,receipts=t.FactoryTransfers.Count,buttonInputInjected=false};

            void Healthy()
            {
                Require(!c.IsFaulted && !t.IsFaulted,c.LastError??t.FaultReason);
                Require(t.Count==9 && t.FactoryCompletedCount+t.FactoryResidentCount+t.FactoryUncertainCount==9 && t.FactoryUncertainCount==0,"Running conservation failed.");
                Require(t.FactoryMainCount<=CellProductTracker.FactoryMainCapacity,"Main capacity exceeded.");
                foreach(var d in new[]{ProductDestination.A,ProductDestination.B,ProductDestination.C})Require(t.FactoryBranchSnapshot(d).Length<=CellProductTracker.FactoryBranchCapacity,"Branch capacity exceeded.");
                var slots=t.Snapshot().Select(r=>t.FactoryStorageSlot(r.Id)).Where(slot=>slot!=null).ToArray();Require(slots.Distinct().Count()==slots.Length,"Reserved slot occupancy duplicated.");
                foreach(var r in t.Snapshot())
                {
                    Require(t.TryGetItem(r.Id,out var item) && item.IsReady && item.ProductId==r.Id && item.ProductTracker==t,"Original ID/body binding lost.");
                    var expected=r.Location==ProductLocation.Scara?l.SupplyRobot.GetComponent<RobotGripper>():r.Location==ProductLocation.Fanuc?l.Classifier.GetComponent<RobotGripper>():
                        r.Location==ProductLocation.PackingA?l.GetBranch(FactoryProductKind.Carton).Robot.GetComponent<RobotGripper>():r.Location==ProductLocation.PackingB?l.GetBranch(FactoryProductKind.PlasticBox).Robot.GetComponent<RobotGripper>():r.Location==ProductLocation.PackingC?l.GetBranch(FactoryProductKind.Can).Robot.GetComponent<RobotGripper>():null;
                    Require(item.Owner==expected && (expected==null || expected.HeldItem==item),"Logical and physical holding differ.");
                }
            }
        }
        finally {if(l!=null && EditorApplication.isPlaying && !capacityRestored)SetASlots(l,fullSlots);}
    }
    private static void SetASlots(FactoryProcessLayout l,Transform[] slots)
    {
        int index=l.Branches.ToList().FindIndex(b=>b.Kind==FactoryProductKind.Carton);var fields=new SerializedObject(l);
        var a=fields.FindProperty("branches").GetArrayElementAtIndex(index).FindPropertyRelative("storageSlots");a.arraySize=slots.Length;
        for(int i=0;i<slots.Length;i++)a.GetArrayElementAtIndex(i).objectReferenceValue=slots[i];fields.ApplyModifiedPropertiesWithoutUndo();
    }
    private static void Require(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
}
