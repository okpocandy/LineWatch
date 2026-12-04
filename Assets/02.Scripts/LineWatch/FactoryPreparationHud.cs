using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.TextCore.Text;
using UnityEngine.UIElements;

namespace LineWatch
{
    [RequireComponent(typeof(UIDocument), typeof(FactoryProcessLayout))]
    public sealed partial class FactoryPreparationHud : MonoBehaviour
    {
        [SerializeField] private FontAsset interfaceFont;
        [SerializeField] private StyleSheet controlStyles;
        private FactoryProcessController controller;
        private CellProductTracker tracker;
        private FactoryMaterialDemo demo;
        private VisualElement boundRoot;
        private Label title,detail,progress,legend,mode,result;
        private VisualElement recoveryPanel,recoveryActions;
        private Label recoveryStatus,recoveryRecord;
        private TextField recoveryReason;
        private Button acknowledge;
        private string recoveryDraft=string.Empty;
        private DateTime? observedRecoveryUtc;
        private Label scenarioStatus,scenarioRecord;
        private TextField scenarioReason;
        private Button resetScenario;
        private string scenarioDraft=string.Empty;
        private int draftScenario;
        private readonly Dictionary<CellRunCommand,Button> commands=new Dictionary<CellRunCommand,Button>();
        private readonly Button[] refill=new Button[3],shipment=new Button[3];
        private readonly Label[] stock=new Label[3];
        private float refreshAt;
        private void Start()=>Bind();
        private void Update()
        {
            if(GetComponent<UIDocument>().rootVisualElement!=boundRoot)Bind();
            if(Time.unscaledTime<refreshAt)return;
            refreshAt=Time.unscaledTime+.15f;Refresh();
        }
        private void Bind()
        {
            controller=GetComponent<FactoryProcessController>();tracker=GetComponent<CellProductTracker>();demo=GetComponent<FactoryMaterialDemo>();
            boundRoot=GetComponent<UIDocument>().rootVisualElement;
            boundRoot.Clear();boundRoot.pickingMode=PickingMode.Ignore;boundRoot.AddToClassList("factory-hud");
            if(interfaceFont!=null)boundRoot.style.unityFontDefinition=FontDefinition.FromSDFFont(interfaceFont);
            if(controlStyles!=null && !boundRoot.styleSheets.Contains(controlStyles))boundRoot.styleSheets.Add(controlStyles);
            BuildDashboardLayout();
            BindMonitoring();
            var dock=controlsHost;dock.name="factory-controls";
            Text(dock,"factory-eyebrow","PROCESS CONTROL / 운전 제어");
            var row=Panel(dock,"factory-row");commands.Clear();
            foreach(var command in new[]{CellRunCommand.Start,CellRunCommand.Pause,CellRunCommand.Resume,CellRunCommand.Stop})
            {
                var captured=command;
                commands[command]=ActionButton(row,"run-"+command,CommandName(command),()=>
                {bool ok=controller.TryExecute(captured,out var error);ShowResult(ok,CommandName(captured),error);});
            }
            commands[CellRunCommand.Stop].AddToClassList("factory-stop");
            mode=Text(row,"factory-mode", "");mode.name="control-mode";
            var branches=logisticsHost;
            for(int i=0;i<3;i++)
            {
                int index=i;var kind=(FactoryProductKind)i;var destination=(ProductDestination)i;
                var card=Panel(branches,"factory-card");
                stock[i]=Text(card,"factory-stock", "");stock[i].name="stock-"+destination;
                var actions=Panel(card,"factory-row");
                refill[i]=ActionButton(actions,"refill-"+destination,"입고 +1",()=>
                {bool ok=controller.TryRequestRefill(kind,out var error);ShowResult(ok,KindName(index)+" 입고",error);});
                shipment[i]=ActionButton(actions,"ship-"+destination,"완료품 출하",()=>
                {bool ok=controller.TryRequestShipment(destination,out var error);ShowResult(ok,KindName(index)+" 출하",error);});
            }
            recoveryPanel=Panel(recoveryHost,"factory-recovery");recoveryPanel.name="material-recovery";
            recoveryStatus=Text(recoveryPanel,"factory-recovery-status", "");recoveryStatus.name="recovery-status";
            recoveryActions=Panel(recoveryPanel,"factory-row");
            recoveryReason=new TextField("조치 내용 입력 (필수)"){name="recovery-reason",multiline=true};
            recoveryReason.textEdition.placeholder="예: 렌즈 세척·광축 조정 후 수신 신호 98% 확인";
            recoveryReason.textEdition.hidePlaceholderOnFocus=false;
            recoveryReason.textSelection.cursorColor=new Color(.4f,.9f,1);
            recoveryReason.textSelection.selectionColor=new Color(.15f,.4f,.55f,.7f);
            recoveryReason.AddToClassList("factory-recovery-reason");
            recoveryReason.tooltip="원래 상품과 위치·ID·보유 상태를 확인한 조치 내용을 입력하세요. 실패 시 입력을 보존합니다.";
            recoveryReason.SetValueWithoutNotify(recoveryDraft);
            recoveryReason.RegisterValueChangedCallback(e=>{recoveryDraft=e.newValue;RefreshRecovery(controller.IsFaulted || tracker.IsFaulted);});
            recoveryActions.Add(recoveryReason);
            Text(recoveryActions,"factory-input-help","위 입력칸을 클릭해 수행한 작업을 적으세요.\n사유 입력 → 고장 해제 → 별도 운전 재개");
            acknowledge=ActionButton(recoveryActions,"acknowledge-material-fault","고장 해제 → 일시정지",()=>
            {if(!SelectedFault){ShowResult(false,"공정 고장 해제","현재 알람 설비를 선택하세요.");return;}bool ok=controller.TryAcknowledgeFault(recoveryDraft,out var error);ShowResult(ok,"공정 고장 해제",error);});
            acknowledge.AddToClassList("factory-primary");
            recoveryRecord=Text(recoveryPanel,"factory-recovery-record", "");recoveryRecord.name="recovery-record";
            var scenarioPanel=new Foldout{text="시나리오 초기화 · 누적 이력 보존",value=false,name="scenario-panel"};
            scenarioPanel.AddToClassList("factory-recovery");advancedHost.Add(scenarioPanel);
            scenarioStatus=Text(scenarioPanel,"factory-recovery-status", "");scenarioStatus.name="scenario-status";
            var scenarioActions=Panel(scenarioPanel,"factory-row");
            if(string.IsNullOrEmpty(scenarioDraft))draftScenario=tracker.ScenarioNumber;
            scenarioReason=new TextField("초기화 사유 (필수)"){name="scenario-reason",multiline=false};
            scenarioReason.AddToClassList("factory-recovery-reason");scenarioReason.SetValueWithoutNotify(scenarioDraft);
            scenarioReason.RegisterValueChangedCallback(e=>{scenarioDraft=e.newValue;draftScenario=tracker.ScenarioNumber;RefreshScenario();});
            scenarioActions.Add(scenarioReason);
            resetScenario=ActionButton(scenarioActions,"reset-scenario","이번 시나리오 닫기",()=>
            {
                bool ok=controller.TryResetScenario(draftScenario,scenarioDraft,out var error);
                if(ok){scenarioDraft=string.Empty;draftScenario=tracker.ScenarioNumber;scenarioReason.SetValueWithoutNotify(string.Empty);}
                ShowResult(ok,"시나리오 초기화",error);
            });
            scenarioRecord=Text(scenarioPanel,"factory-recovery-record", "");scenarioRecord.name="scenario-record";
            result=Text(dock,"factory-result", "시작/재개하면 연속 입고·출하를 반복합니다. 정지는 현재 물건과 작업을 보존합니다. 수동 입출하는 자동 물류를 중단합니다.");
            result.name="command-result";Refresh();
        }
        private void Refresh()
        {
            if(controller==null || title==null)return;
            bool fault=controller.IsFaulted || tracker.IsFaulted;
            var current=tracker.CurrentScenarioSnapshot();
            bool currentLoss=current.Any(r=>r.Location==ProductLocation.Lost || tracker.FactoryMaterialReceipts.Any(m=>m.Id==r.Id && m.Operation=="CompletedLost"));
            string state=fault?"고장":controller.Started && current.Length==0?"새 시나리오 준비 · 입고 대기":controller.Completed?(currentLoss?"종료 · 손실 있음":"완료"):controller.State==CellRunState.Running?"운전 중":controller.State==CellRunState.Paused?"일시정지":"정지";
            title.text=fault?"고장 · 인터록 정지":state;
            title.EnableInClassList("status-fault",fault);
            title.EnableInClassList("status-running",!fault && controller.State==CellRunState.Running);
            title.EnableInClassList("status-wait",!fault && controller.State==CellRunState.Paused);
            detail.text="S01 → F01 → S02 / S03 / S04  ·  동시 작업 "+controller.ActiveJobCount+"대  ·  주 레일 "+tracker.FactoryMainCount+"/"+CellProductTracker.FactoryMainCapacity+"  ·  분기 "+tracker.FactoryBranchSnapshot(ProductDestination.A).Length+" / "+tracker.FactoryBranchSnapshot(ProductDestination.B).Length+" / "+tracker.FactoryBranchSnapshot(ProductDestination.C).Length;
            progress.text="시나리오 #"+tracker.ScenarioNumber+" · 등록 "+tracker.Count+" · 완료 "+tracker.FactoryCompletedCount+" · 공정 손실 "+tracker.FactoryLostCount+" · 미확정 "+tracker.FactoryUncertainCount;
            legend.text="● 정상   ◆ 대기/정지   ▲ 고장\n색상과 상태 문구를 함께 확인하세요.\n가상 설비이며 실제 PLC 데이터는 사용하지 않습니다.";
            mode.text=fault?"설비 점검·수리 대기":demo!=null && demo.ContinuousOperation && demo.IsAutomatic?"연속 운전 · 출하/묶음 입고 반복":demo!=null && demo.IsAutomatic?"자동 물류 시연":"수동 조작 · 상품/작업 보존";
            foreach(var pair in commands)
            {bool enabled=controller.CanExecute(pair.Key,out var reason);Availability(pair.Value,enabled,reason);}
            var records=tracker.Snapshot();
            for(int i=0;i<3;i++)
            {
                var d=(ProductDestination)i;var kind=(FactoryProductKind)i;
                int raw=records.Count(r=>r.Destination==d && !tracker.IsFactoryProductUncertain(r.Id) && (r.Location==ProductLocation.Waiting || r.Location==ProductLocation.Input || r.Location==ProductLocation.Receiving));
                var kindCurrent=current.Where(r=>r.Destination==d).ToArray();
                int pending=kindCurrent.Count(r=>!tracker.IsFactoryProductUncertain(r.Id) && r.Location!=ProductLocation.Lost && !ProductRegistry.IsOutput(r.Location));
                stock[i].text=d+" "+KindName(i)+" · 이번 진행 "+pending+" / 완료 "+kindCurrent.Count(r=>!tracker.IsFactoryProductUncertain(r.Id) && ProductRegistry.IsOutput(r.Location))+" / 공정 손실 "+kindCurrent.Count(r=>r.Location==ProductLocation.Lost)+" / 미확정 "+kindCurrent.Count(r=>tracker.IsFactoryProductUncertain(r.Id))+
                    "\n입고재고 "+raw+" · 분기 "+tracker.FactoryBranchSnapshot(d).Length+"/"+CellProductTracker.FactoryBranchCapacity+" · 슬롯 "+tracker.FactoryClaimedSlots(d)+"/"+GetComponent<FactoryProcessLayout>().GetBranch(kind).StorageSlots.Count;
                bool canRefill=controller.CanRequestRefill(kind,out var refillReason);Availability(refill[i],canRefill,refillReason);
                bool canShip=controller.CanRequestShipment(d,out var shipReason);Availability(shipment[i],canShip,shipReason);
            }
            RefreshRecovery(fault);
            RefreshScenario();
            RefreshMonitoring();
            RefreshDashboard();
        }
        private void RefreshScenario()
        {
            if(resetScenario==null)return;
            bool ready=controller.CanResetScenario(draftScenario,scenarioDraft,out var error);
            Availability(resetScenario,ready,error);
            scenarioStatus.text=ready?"시나리오 #"+draftScenario+" 종료 준비됨 · 이력/ID 보존, 다음 입고는 별도입니다.":error;
            var last=tracker.ScenarioSnapshot().LastOrDefault();
            scenarioRecord.text=last==null?"모든 상품 출하·손실 처리, 작업/이송 종료, 빈 집게·정상 정지 후 가능합니다. 실물 제거·고장 해제는 수행하지 않습니다.":
                "최근 종료 #"+last.Number+" · "+last.ObservedUtc.ToLocalTime().ToString("HH:mm:ss")+" (로컬) · "+last.Reason+" · 등록 "+last.Products.Count;
        }
        private void RefreshRecovery(bool fault)
        {
            if(recoveryPanel==null)return;
            if(observedRecoveryUtc!=controller.LastRecoveryUtc)
            {
                observedRecoveryUtc=controller.LastRecoveryUtc;recoveryDraft=string.Empty;
                recoveryReason.SetValueWithoutNotify(string.Empty);
            }
            recoveryPanel.style.display=SelectedFault?DisplayStyle.Flex:DisplayStyle.None;
            recoveryActions.style.display=fault?DisplayStyle.Flex:DisplayStyle.None;
            recoveryReason.SetEnabled(fault);
            bool ready=controller.CanAcknowledgeFault(out var readinessError);
            bool canSubmit=controller.CanAcknowledgeFault(recoveryDraft,out var submitError);
            acknowledge.SetEnabled(SelectedFault && canSubmit);
            acknowledge.tooltip=ready?(submitError??"원래 실물을 재검사해 해제하며 자동 재개하지 않습니다."):readinessError;
            recoveryStatus.text=fault?(ready?(string.IsNullOrWhiteSpace(recoveryDraft)?"다음: 아래 입력칸에 조치 내용을 적으세요.":"다음: 고장 해제 버튼을 누르고 별도로 운전을 재개하세요."):"복구 대기: "+readinessError):
                "명시 해제 완료 · 자동 재개하지 않습니다. 필요하면 재개 버튼을 누르세요.";
            recoveryStatus.EnableInClassList("status-fault",fault && !ready);
            recoveryStatus.EnableInClassList("status-wait",!fault || ready);
            recoveryRecord.text=controller.LastRecoveryUtc.HasValue?
                "마지막 해제 "+controller.LastRecoveryUtc.Value.ToLocalTime().ToString("HH:mm:ss")+" (로컬) · 원인: "+controller.LastAcknowledgedFaultReason+" · 조치: "+controller.LastRecoveryReason:
                "조치 내용은 복구 이력에 저장됩니다. 고장 해제만으로 운전을 재개하지 않습니다.";
        }
        private void ShowResult(bool ok,string action,string error)
        {
            result.text=ok?action+" 요청을 접수했습니다.":action+" 거부: "+error;
            if(equipmentResult!=null){equipmentResult.text=result.text;equipmentResult.EnableInClassList("status-fault",!ok);}
            result.EnableInClassList("status-fault",!ok);Refresh();
        }
        private static void Availability(Button button,bool enabled,string reason)
        {button.SetEnabled(enabled);button.tooltip=enabled?button.text+" 요청 시 실물·작업점을 다시 확인합니다.":reason;}
        private static string CommandName(CellRunCommand command)=>command==CellRunCommand.Start?"시작":command==CellRunCommand.Pause?"일시정지":command==CellRunCommand.Resume?"재개":"정지";
        private static string KindName(int index)=>new[]{"골판지","플라스틱","캔"}[index];
        private static VisualElement Panel(VisualElement parent,string style)
        {var element=new VisualElement();element.AddToClassList(style);parent.Add(element);return element;}
        private static Label Text(VisualElement parent,string style,string value)
        {var label=new Label(value);label.AddToClassList(style);label.pickingMode=PickingMode.Ignore;parent.Add(label);return label;}
        private static Button ActionButton(VisualElement parent,string name,string text,Action action)
        {var button=new Button(action){name=name,text=text};button.AddToClassList("factory-button");parent.Add(button);return button;}
    }
}
