using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LineWatch;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;

public static class VerifyFactoryMaterialRecovery
{
    public static async Task<object> Run()
    {
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused && Time.timeScale==1,"Use fresh single A fixture.");
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var t=c.GetComponent<CellProductTracker>();var l=c.GetComponent<FactoryProcessLayout>();
        Require(!c.Started && !c.IsBatch && t.Count==0,"Use untouched single A fixture.");
        Require(!c.CanAcknowledgeMaterialFault(out _) && !c.TryAcknowledgeMaterialFault("not faulted",out _),"Acknowledged healthy process.");
        Require(c.TryExecute(CellRunCommand.Start,out var error),error);await Until(()=>c.Completed,65);
        string id=t.Snapshot().Single().Id;Require(t.TryGetItem(id,out var item),"Completed original missing.");var slot=t.FactoryStorageSlot(id);
        Require(c.TryRequestShipment(ProductDestination.A,out error),error);
        await Until(()=>Vector3.Distance(item.Body.position,slot.position)>.04f,4);
        Require(c.TryExecute(CellRunCommand.Pause,out error),error);await Task.Delay(60);
        var frozen=item.Body.position;var rotation=item.Body.rotation;
        item.gameObject.SetActive(false);await Task.Delay(120);
        Require(c.IsFaulted && t.IsFaulted && t.FactoryUncertainCount==1 && t.FactoryCompletedCount==0,"Lost shipment did not fault separately from normal completion.");
        string fault=c.LastError;int transfers=t.FactoryTransfers.Count;
        Require(!c.CanAcknowledgeMaterialFault(out _) && !c.TryAcknowledgeMaterialFault("original not restored",out _),"Accepted missing original.");
        Require(!c.TryExecute(CellRunCommand.Resume,out _),"Resumed before explicit acknowledgement.");
        item.gameObject.SetActive(true);item.Body.position=frozen+Vector3.up*.03f;await Task.Delay(70);
        Require(!c.CanAcknowledgeMaterialFault(out _) && !c.TryAcknowledgeMaterialFault("wrong pose",out _),"Accepted original outside retained pose.");
        item.Body.position=frozen;item.Body.rotation=rotation;t.enabled=false;t.enabled=true;c.enabled=false;c.enabled=true;await Task.Delay(100);
        Require(c.IsFaulted && t.IsFaulted && t.FactoryUncertainCount==1,"Restore/re-enable cleared the fault automatically.");
        Require(c.CanAcknowledgeMaterialFault(out error),error);
        for(int i=0;i<30;i++)Require(c.CanAcknowledgeMaterialFault(out error),error);
        Require(c.IsFaulted && t.IsFaulted && t.FactoryUncertainCount==1 && c.LastRecoveryUtc==null && c.LastError==fault &&
            t.FactoryStorageSlot(id)==slot && t.FactoryTransfers.Count==transfers && t.FactoryMaterialReceipts.Count==0 && item.Body.position==frozen,"Readiness query mutated recovery/product history.");
        Require(!c.TryAcknowledgeMaterialFault("  ",out _) && c.IsFaulted && t.IsFaulted,"Accepted missing recovery reason.");
        // A changed delivery marker cannot silently redirect the retained material job.
        var endpoint=l.GetBranch(FactoryProductKind.Carton).ShippingExit;var endpointPosition=endpoint.position;
        endpoint.position+=Vector3.right*.05f;
        try{Require(!c.CanAcknowledgeMaterialFault(out _) && !c.TryAcknowledgeMaterialFault("changed destination",out _),"Accepted changed retained endpoint.");}
        finally{endpoint.position=endpointPosition;}
        const string reason="원래 A 상품을 복원하고 ID·보유·보존 위치·출하 기준점 확인";
        Require(c.TryAcknowledgeMaterialFault(reason,out error),error);await Task.Delay(200);
        Require(c.State==CellRunState.Paused && !c.IsFaulted && !t.IsFaulted && t.FactoryUncertainCount==0 && t.FactoryCompletedCount==1 && t.FactoryShippedCount==0,
            "Acknowledgement failed to enter Paused with explicitly reconciled product.");
        Require(item.Body.position==frozen && RobotGripper.RotationError(item.Body.rotation,rotation)<.001f && item.Owner==null &&
            t.FactoryStorageSlot(id)==slot && t.FactoryTransfers.Count==transfers && t.FactoryMaterialReceipts.Count==0 && t.FactoryMaterialActive && t.WaitingSnapshot().Count==0 &&
            c.LastAcknowledgedFaultReason==fault && t.LastAcknowledgedFaultProductId==id && c.LastRecoveryReason==reason && c.LastRecoveryUtc!=null,"Acknowledgement moved cargo/changed state history or lost its evidence.");
        Require(!c.TryAcknowledgeMaterialFault("duplicate",out _) && !c.TryExecute(CellRunCommand.Start,out _) && c.CanExecute(CellRunCommand.Resume,out _),"Duplicate acknowledgement/implicit Start accepted.");
        Require(c.TryExecute(CellRunCommand.Resume,out error),error);await Until(()=>c.Completed,12);await Task.Delay(80);
        Require(t.Count==1 && t.FactoryCompletedCount==1 && t.FactoryShippedCount==1 && t.FactoryOnsiteCompletedCount==0 && t.FactoryResidentCount==0 && t.FactoryUncertainCount==0 &&
            item==null && t.FactoryStorageSlot(id)==null && t.FactoryMaterialReceipts.Count==1 && t.FactoryMaterialReceipts.Single().Id==id && t.FactoryMaterialReceipts.Single().Operation=="Shipped" &&
            t.FactoryMaterialReceipts.Single().PositionErrorMetres<.00001f && t.FactoryTransfers.Count==transfers,"Retained shipment did not finish exactly once.");
        var report=new {passed=true,registered=1,completed=1,onsite=0,shipped=1,resident=0,uncertain=0,id,restorationAloneStayedFaulted=true,readinessHasNoSideEffects=true,
            missingOrWrongPoseRejected=true,changedEndpointRejected=true,reasonRequired=true,acknowledgedToPaused=true,duplicateAcknowledgementRejected=true,
            resumedSameShipmentOnce=true,c.LastAcknowledgedFaultReason,c.LastRecoveryReason,c.LastRecoveryUtc,uiCallbacksInvoked=false,inputInjected=false};
        Directory.CreateDirectory("Logs/SingleProcess");File.WriteAllText("Logs/SingleProcess/material-recovery-verification.json",JsonConvert.SerializeObject(report,Formatting.Indented));return report;

        async Task Until(Func<bool> condition,int seconds)
        {
            var start=DateTime.UtcNow;
            while(!condition())
            {Require(!c.IsFaulted && !t.IsFaulted,c.LastError??t.FaultReason);Require((DateTime.UtcNow-start).TotalSeconds<seconds,"Timed out.");await Task.Delay(15);}
        }
    }
    private static void Require(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
}
