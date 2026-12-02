using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LineWatch;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;

public static class VerifyFactoryMaterial
{
    public static async Task<object> Run()
    {
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused && Time.timeScale==1,"Use fresh normal-clock fixture.");
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var l=c.GetComponent<FactoryProcessLayout>();var t=c.GetComponent<CellProductTracker>();
        Require(!c.Started && t.Count==0 && !c.GetComponent<FactoryMaterialDemo>().enabled,"Fixture already started.");
        Require(c.TrySelectSampleKind(FactoryProductKind.Carton,out var error),error);
        Require(c.TryExecute(CellRunCommand.Start,out error),error);
        Require(!c.TryRequestShipment(ProductDestination.A,out _) && !c.TryRequestRefill(FactoryProductKind.Carton,out _),"Accepted logistics during production.");
        await Until(()=>c.Completed,65);
        string oldId=t.Snapshot().Single().Id;var oldSlot=t.FactoryStorageSlot(oldId);Require(t.TryGetItem(oldId,out var oldBody),"Original completion missing.");
        Require(c.TryRequestShipment(ProductDestination.A,out error),error);
        Require(!c.TryRequestShipment(ProductDestination.A,out _) && !c.TryRequestRefill(FactoryProductKind.Carton,out _),"Duplicate/concurrent logistics accepted.");
        await Until(()=>Vector3.Distance(oldBody.Body.position,oldSlot.position)>.03f,4);
        Require(t.FactoryStorageSlot(oldId)==oldSlot && t.FactoryShippedCount==0 && t.FactoryMaterialReceipts.Count==0,"Slot/receipt freed before observed physical arrival.");
        Require(c.TryExecute(CellRunCommand.Pause,out error),error);await Task.Delay(60);
        var stoppedPosition=oldBody.Body.position;var stoppedRotation=oldBody.Body.rotation;var fifo=t.WaitingSnapshot().ToArray();
        await Task.Delay(180);
        CheckStoppedCargo();
        Require(c.TryExecute(CellRunCommand.Resume,out error),error);Require(c.TryExecute(CellRunCommand.Stop,out error),error);await Task.Delay(180);
        CheckStoppedCargo();Require(c.TryExecute(CellRunCommand.Start,out error),error);
        await Until(()=>c.Completed,10);await Task.Delay(80);
        Require(oldBody==null && t.TryGet(oldId,out var oldRecord) && oldRecord.Location==ProductLocation.OutputA && t.FactoryStorageSlot(oldId)==null,"Shipment erased history or retained physical slot/body.");
        var shipment=t.FactoryMaterialReceipts.Single();
        Require(shipment.Id==oldId && shipment.Operation=="Shipped" && shipment.ReleasedSlot==oldSlot.name && shipment.PositionErrorMetres<.00001f,"Shipment lacks observed endpoint/slot receipt.");
        Require(t.Count==1 && t.FactoryCompletedCount==1 && t.FactoryOnsiteCompletedCount==0 && t.FactoryShippedCount==1 && t.FactoryUncertainCount==0,"Shipment conservation failed.");
        Require(!c.TryRequestShipment(ProductDestination.A,out _),"An already shipped original was dispatched again.");
        Require(c.TryRequestRefill(FactoryProductKind.Carton,out error),error);
        string incomingId=t.Snapshot().Single(r=>r.Location==ProductLocation.Receiving).Id;
        Require(incomingId=="A-000002","Refill reused an old ID.");
        Require(t.TryGetItem(incomingId,out var incoming),"Refill original missing.");
        var arrivalStart=incoming.Body.position;
        Require(Vector3.Distance(arrivalStart,l.ReceivingGate.position)<.00001f && !t.WaitingSnapshot().Contains(incomingId) && c.ActiveJobCount==0,"New stock did not start at outer gate or entered raw FIFO early.");
        Require(!c.TryRequestRefill(FactoryProductKind.Carton,out _) && !l.SupplyRobot.Axis1.MoveTo(l.SupplyRobot.Axis1.CurrentPosition),"Duplicate refill/manual robot command accepted.");
        await Until(()=>Vector3.Distance(incoming.Body.position,arrivalStart)>.04f,4);
        Require(t.TryGet(incomingId,out var inTransit) && inTransit.Location==ProductLocation.Receiving && !t.WaitingSnapshot().Contains(incomingId),"Transporting stock became pickable before arrival.");
        await Until(()=>t.FactoryMaterialReceipts.Count==2,12);
        var received=t.FactoryMaterialReceipts.Last();
        Require(received.Id==incomingId && received.Operation=="Received" && received.Endpoint==l.SupplySlots[0].name && received.PositionErrorMetres<.00001f,"Refill lacks physical arrival receipt.");
        await Until(()=>c.Completed,65);
        Require(t.Count==2 && t.FactoryCompletedCount==2 && t.FactoryShippedCount==1 && t.FactoryOnsiteCompletedCount==1 && t.FactoryResidentCount==0 && t.FactoryUncertainCount==0,"Final material conservation failed.");
        Require(t.FactoryStorageSlot(incomingId)==oldSlot && incoming.Owner==null && Vector3.Distance(incoming.Body.position,oldSlot.position)<RobotGripper.PositionToleranceMetres,"Freed slot was not physically reused.");
        Require(t.TryGet(oldId,out oldRecord) && oldRecord.Location==ProductLocation.OutputA && t.FactoryTransfers.Count(r=>r.Id==oldId && r.Location==ProductLocation.OutputA)==1,"Previous completion history changed.");
        Require(!t.IsFaulted && !c.IsFaulted,t.FaultReason??c.LastError);
        await Task.Delay(100);Directory.CreateDirectory("Logs/SingleProcess");ScreenCapture.CaptureScreenshot("Logs/SingleProcess/material-completed.png");await Task.Delay(100);
        var normal=new {registered=2,completed=2,onsite=1,shipped=1,resident=0,uncertain=0,oldId,incomingId,reusedSlot=oldSlot.name};
        var receipts=t.FactoryMaterialReceipts.Select(r=>new {r.Id,r.Operation,r.Endpoint,r.ReleasedSlot,r.PositionErrorMetres,r.ObservedUtc}).ToArray();
        // One representative loss in the newly added Receiving state; restoration cannot acknowledge it.
        Require(c.TryRequestRefill(FactoryProductKind.Carton,out error),error);
        var lost=t.Snapshot().Single(r=>r.Location==ProductLocation.Receiving);Require(t.TryGetItem(lost.Id,out var missing),"Missing loss probe original.");
        missing.gameObject.SetActive(false);await Task.Delay(100);
        Require(c.IsFaulted && t.IsFaulted && t.Count==3 && t.FactoryCompletedCount==2 && t.FactoryResidentCount==0 && t.FactoryUncertainCount==1,"Receiving loss was treated as normal residual.");
        missing.gameObject.SetActive(true);t.enabled=false;t.enabled=true;c.enabled=false;c.enabled=true;await Task.Delay(100);
        Require(c.IsFaulted && t.IsFaulted && t.FactoryUncertainCount==1 && !c.TryExecute(CellRunCommand.Start,out _),"Restore/re-enable auto-cleared material fault.");
        var report=new {passed=true,normal,preservedDuringPauseStop=true,duplicateAndManualRejected=true,receivingLossLatched=true,receipts,buttonInputInjected=false};
        File.WriteAllText("Logs/SingleProcess/material-verification.json",JsonConvert.SerializeObject(report,Formatting.Indented));
        return report;

        async Task Until(Func<bool> condition,int seconds)
        {
            var start=DateTime.UtcNow;
            while(!condition())
            {
                Require(EditorApplication.isPlaying && !c.IsFaulted && !t.IsFaulted,c.LastError??t.FaultReason??"Play ended.");
                Require((DateTime.UtcNow-start).TotalSeconds<seconds,"Timed out waiting for material cycle: "+c.Phase+" / "+c.LastError+" / "+t.FactoryMaterialStatus);
                await Task.Delay(15);
            }
        }
        void CheckStoppedCargo()
        {
            Require(Vector3.Distance(oldBody.Body.position,stoppedPosition)<.00001f && RobotGripper.RotationError(oldBody.Body.rotation,stoppedRotation)<.001f &&
                oldBody.Owner==null && oldBody.ProductId==oldId && t.FactoryStorageSlot(oldId)==oldSlot && t.FactoryMaterialReceipts.Count==0 && t.WaitingSnapshot().SequenceEqual(fifo),"Pause/Stop changed cargo pose/ID/owner/slot/FIFO/receipts.");
        }
    }
    private static void Require(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
}
