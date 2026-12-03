using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LineWatch;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

public static class VerifyFactoryRecoveryUi
{
    public static async Task<object> Run()
    {
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused && Time.timeScale==1,"Use fresh single A fixture.");
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var t=c.GetComponent<CellProductTracker>();var l=c.GetComponent<FactoryProcessLayout>();
        var root=c.GetComponent<UIDocument>().rootVisualElement;
        var panel=root.Q("material-recovery");var input=root.Q<TextField>("recovery-reason");var button=root.Q<Button>("acknowledge-material-fault");
        Require(!c.Started && !c.IsBatch,"Use untouched single A fixture.");
        await Task.Delay(200);
        Require(panel.resolvedStyle.display==DisplayStyle.None && input.value==string.Empty,"Recovery panel visible or prefilled before fault.");
        Require(c.TryExecute(CellRunCommand.Start,out var error),error);await Until(()=>c.Completed,65);
        string id=t.Snapshot().Single().Id;Require(t.TryGetItem(id,out var item),"Missing original completed item.");var slot=t.FactoryStorageSlot(id);
        Require(c.TryRequestShipment(ProductDestination.A,out error),error);
        await Until(()=>Vector3.Distance(item.Body.position,slot.position)>.04f,4);
        Require(c.TryExecute(CellRunCommand.Pause,out error),error);await Task.Delay(70);
        var position=item.Body.position;var rotation=item.Body.rotation;int transfers=t.FactoryTransfers.Count;
        // Domain lifecycle fault, no UI input: deactivate only the manager, preserving all physical goods.
        c.enabled=false;await Task.Delay(220);
        Require(c.IsFaulted && panel.resolvedStyle.display==DisplayStyle.Flex && !button.enabledInHierarchy,"Disabled manager was recoverable or no panel shown.");
        Require(root.Q<Label>("recovery-status").text.Contains("복구 불가") && !string.IsNullOrEmpty(button.tooltip),"Readiness rejection was not explained.");
        Layout();Directory.CreateDirectory("Logs/SingleProcess");ScreenCapture.CaptureScreenshot("Logs/SingleProcess/recovery-ui-blocked.png");await Task.Delay(80);
        c.enabled=true;await Task.Delay(220);
        Require(c.IsFaulted && c.CanAcknowledgeMaterialFault(out error),error??"Re-enable auto-cleared fault.");
        Require(root.Q<Label>("recovery-status").text.Contains("준비됨") && input.enabledInHierarchy && input.value==string.Empty && !button.enabledInHierarchy,"Blank reason was accepted or ready state not displayed.");
        Require(!c.CanAcknowledgeMaterialFault(input.value,out _) && !c.TryAcknowledgeMaterialFault(input.value,out _) && c.IsFaulted,"Empty input bypassed shared domain reason policy.");
        const string reason="물류 중 관리자 재활성화 후 원래 상품·정지·보유·위치 확인";
        Require(c.CanAcknowledgeMaterialFault(reason,out error),error);
        Require(input.value==string.Empty && !button.enabledInHierarchy && c.LastRecoveryUtc==null && c.IsFaulted,"Availability query injected text or acknowledged fault.");
        Layout();ScreenCapture.CaptureScreenshot("Logs/SingleProcess/recovery-ui-ready-empty.png");await Task.Delay(80);
        Require(c.TryAcknowledgeMaterialFault(reason,out error),error);await Task.Delay(220);
        Require(c.State==CellRunState.Paused && panel.resolvedStyle.display==DisplayStyle.Flex && input.value==string.Empty && !button.enabledInHierarchy &&
            root.Q<Label>("recovery-status").text.Contains("명시 해제 완료") && root.Q<Label>("recovery-record").text.Contains(reason) &&
            root.Q<Button>("run-Resume").enabledInHierarchy,"API acknowledgement did not update recovery record/Paused/Resume UI.");
        Require(!t.IsFaulted && t.Count==1 && t.FactoryCompletedCount==1 && t.FactoryUncertainCount==0 && t.FactoryMaterialActive && t.FactoryShippedCount==0 &&
            item.Body.position==position && RobotGripper.RotationError(item.Body.rotation,rotation)<.001f && item.Owner==null && t.FactoryStorageSlot(id)==slot &&
            t.FactoryTransfers.Count==transfers && t.FactoryMaterialReceipts.Count==0,"Recovery UI/update resumed or changed cargo/history/slot.");
        ScreenCapture.CaptureScreenshot("Logs/SingleProcess/recovery-ui-acknowledged.png");await Task.Delay(80);
        var report=new {passed=true,id,managerFaultStayedLatchedAfterReenable=true,blockedAndReadyReasonDisplayed=true,emptyReasonDisabled=true,
            nonemptyReasonDomainAllowed=true,pausedAndRecordObserved=true,cargoAndSlotPreserved=true,viewport=new[]{Screen.width,Screen.height},
            textInputInjected=false,uiCallbacksInvoked=false,buttonClicked=false,nonemptyInputAndButtonPath="user check pending"};
        File.WriteAllText("Logs/SingleProcess/recovery-ui-verification.json",JsonConvert.SerializeObject(report,Formatting.Indented));return report;

        void Layout()
        {
            Require(input.worldBound.width>=300 && input.worldBound.height>=30 && button.worldBound.height>=30 &&
                root.worldBound.Contains(input.worldBound.min) && root.worldBound.Contains(input.worldBound.max) &&
                root.worldBound.Contains(button.worldBound.min) && root.worldBound.Contains(button.worldBound.max) &&
                !input.worldBound.Overlaps(button.worldBound),"Recovery controls clipped/overlapping/small.");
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
