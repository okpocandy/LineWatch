using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.TextCore.Text;
using UnityEngine.UIElements;

namespace LineWatch
{
    [RequireComponent(typeof(UIDocument), typeof(FactoryProcessLayout))]
    public sealed class FactoryPreparationHud : MonoBehaviour
    {
        [SerializeField] private FontAsset interfaceFont;
        [SerializeField] private StyleSheet controlStyles;
        private FactoryProcessController controller;
        private CellProductTracker tracker;
        private FactoryMaterialDemo demo;
        private VisualElement boundRoot;
        private Label title,detail,progress,legend,mode,result;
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
            var header=Panel(boundRoot,"factory-header");header.pickingMode=PickingMode.Ignore;
            title=Text(header,"factory-title", "LINEWATCH / 단일 공정");
            detail=Text(header,"factory-detail", "S01 공급 → F01 분류 → S02/S03/S04 적재");
            progress=Text(header,"factory-progress", "");legend=Text(header,"factory-legend", "");
            var dock=Panel(boundRoot,"factory-dock");dock.name="factory-controls";
            var row=Panel(dock,"factory-row");commands.Clear();
            foreach(var command in new[]{CellRunCommand.Start,CellRunCommand.Pause,CellRunCommand.Resume,CellRunCommand.Stop})
            {
                var captured=command;
                commands[command]=ActionButton(row,"run-"+command,CommandName(command),()=>
                {bool ok=controller.TryExecute(captured,out var error);ShowResult(ok,CommandName(captured),error);});
            }
            commands[CellRunCommand.Stop].AddToClassList("factory-stop");
            mode=Text(row,"factory-mode", "");mode.name="control-mode";
            var branches=Panel(dock,"factory-row");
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
            result=Text(dock,"factory-result", "조작하면 남은 자동 물류 시연을 중단합니다. 입고는 생산 완료 후, 출하는 빈 집게·정상 정지에서 가능합니다.");
            result.name="command-result";Refresh();
        }
        private void Refresh()
        {
            if(controller==null || title==null)return;
            bool fault=controller.IsFaulted || tracker.IsFaulted;
            string state=fault?"고장":controller.Completed?"완료":controller.State==CellRunState.Running?"운전 중":controller.State==CellRunState.Paused?"일시정지":"정지";
            title.text="LINEWATCH / 공급·분류·적재·물류 · "+state;
            title.EnableInClassList("status-fault",fault);
            title.EnableInClassList("status-running",!fault && controller.State==CellRunState.Running);
            title.EnableInClassList("status-wait",!fault && controller.State==CellRunState.Paused);
            detail.text=controller.LastError??tracker.FaultReason??tracker.FactoryMaterialStatus??demo?.LastError??controller.ClassifierWaitReason??controller.SupplyWaitReason??
                ("동시 작업 "+controller.ActiveJobCount+"대 · 주 레일 "+tracker.FactoryMainCount+"/"+CellProductTracker.FactoryMainCapacity+" · A/B/C 분기 "+tracker.FactoryBranchSnapshot(ProductDestination.A).Length+"/"+tracker.FactoryBranchSnapshot(ProductDestination.B).Length+"/"+tracker.FactoryBranchSnapshot(ProductDestination.C).Length);
            progress.text="등록 "+tracker.Count+" / 완료 "+tracker.FactoryCompletedCount+" (현장 "+tracker.FactoryOnsiteCompletedCount+" · 반출 "+tracker.FactoryShippedCount+") / 공정 중 "+tracker.FactoryResidentCount+" / 미확정 "+tracker.FactoryUncertainCount;
            legend.text="S01 "+controller.RobotStatus("S01")+" · F01 "+controller.RobotStatus("F01")+" · S02 "+controller.RobotStatus("S02")+" · S03 "+controller.RobotStatus("S03")+" · S04 "+controller.RobotStatus("S04");
            mode.text=fault?"고장 정지 · 명시 복구 미연결":demo!=null && demo.IsAutomatic?"자동 물류 시연 · 조작 시 수동 전환":demo!=null && demo.Finished && !demo.ManualControl?"자동 시연 완료 · 추가 입고/출하 가능":"수동 조작 · 상품/작업 보존";
            foreach(var pair in commands)
            {bool enabled=controller.CanExecute(pair.Key,out var reason);Availability(pair.Value,enabled,reason);}
            var records=tracker.Snapshot();
            for(int i=0;i<3;i++)
            {
                var d=(ProductDestination)i;var kind=(FactoryProductKind)i;
                int raw=records.Count(r=>r.Destination==d && (r.Location==ProductLocation.Waiting || r.Location==ProductLocation.Input || r.Location==ProductLocation.Receiving));
                stock[i].text=d+" "+KindName(i)+" · 입고재고 "+raw+" · 슬롯 "+tracker.FactoryClaimedSlots(d)+"/"+GetComponent<FactoryProcessLayout>().GetBranch(kind).StorageSlots.Count;
                bool canRefill=controller.CanRequestRefill(kind,out var refillReason);Availability(refill[i],canRefill,refillReason);
                bool canShip=controller.CanRequestShipment(d,out var shipReason);Availability(shipment[i],canShip,shipReason);
            }
        }
        private void ShowResult(bool ok,string action,string error)
        {
            result.text=ok?action+" 요청을 접수했습니다.":action+" 거부: "+error;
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
