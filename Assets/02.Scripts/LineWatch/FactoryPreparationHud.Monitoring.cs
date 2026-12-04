using System;
using System.Linq;
using UnityEngine.UIElements;

namespace LineWatch
{
    public sealed partial class FactoryPreparationHud
    {
        private static readonly string[] RobotIds={"S01","F01","S02","S03","S04"};
        private Label alarmStatus,alarmHistory,eventHistory,connectionStatus;
        private void BindMonitoring()
        {
            for(int i=0;i<EquipmentIds.Length;i++)
            {
                string id=EquipmentIds[i];equipmentRows[i]=ActionButton(equipmentHost,"equipment-"+id,"",()=>OpenEquipment(id));
                equipmentRows[i].AddToClassList("factory-equipment-row");
            }
            alarmStatus=Text(alarmHost,"factory-alarm-detail", "");alarmStatus.name="alarm-status";
            openAlarmEquipment=ActionButton(alarmHost,"open-alarm-equipment","알람 설비 점검 창 열기",()=>OpenEquipment(FaultEquipment()));
            BindTrainingUi(maintenanceHost);
            var history=new Foldout{text="알람 발생·해제 이력",value=false,name="alarm-history-panel"};history.AddToClassList("factory-foldout");advancedHost.Add(history);
            alarmHistory=Text(history,"factory-small", "");alarmHistory.name="alarm-history";
            Text(eventsHost,"factory-eyebrow","RECENT EVENTS");
            eventHistory=Text(eventsHost,"factory-event", "");eventHistory.name="event-history";
        }
        private void RefreshMonitoring()
        {
            if(alarmStatus==null)return;
            var alarm=controller.ActiveAlarm;
            RefreshEquipment();
            bool waiting=controller.State==CellRunState.Running && (controller.SupplyWaitReason!=null || controller.ClassifierWaitReason!=null);
            alarmTitle.text=alarm!=null?(controller.CurrentTraining!=null && controller.CurrentTraining.DiagnosisCompleted?controller.CurrentTraining.Title:"설비 이상 감지"):waiting?"버퍼 정체 대기":"현재 알람 없음";
            alarmDevice.text=alarm!=null?"알람 #"+alarm.Number+" / "+alarm.EquipmentId+" · "+(alarm.ProductId??"공정 전체"):"단일 공정 / 5대 설비 상태 감시";
            alarmChip.text=alarm!=null?"▲ FAULT":waiting?"◆ WAIT":"● NORMAL";
            alarmChip.EnableInClassList("status-fault",alarm!=null);alarmChip.EnableInClassList("status-wait",alarm==null && waiting);
            alarmStatus.text=alarm!=null?alarm.Reason+"\n발생 "+LocalTime(alarm.OccurredUtc)+" · 명시 해제 대기":
                waiting?"◆ 정체 대기 · "+(controller.ClassifierWaitReason??controller.SupplyWaitReason):"● 현재 고장 없음 · "+(controller.State==CellRunState.Paused?"일시정지":controller.State==CellRunState.Running?"운전":"정지");
            alarmStatus.EnableInClassList("status-fault",alarm!=null);
            alarmStatus.EnableInClassList("status-wait",alarm==null && waiting);
            alarmStatus.EnableInClassList("status-running",alarm==null && !waiting);
            alarmHistory.text=controller.FactoryAlarms.Count==0?"발생 이력 없음":string.Join("\n\n",controller.FactoryAlarms.Reverse().Take(4).Select(a=>
                "#"+a.Number+" / 시나리오 "+a.Scenario+" · "+a.EquipmentId+" · "+(a.ProductId??"전체")+"\n"+a.Reason+"\n발생 "+LocalTime(a.OccurredUtc)+
                (a.AcknowledgedUtc.HasValue?" → 명시 해제 "+LocalTime(a.AcknowledgedUtc.Value)+"\n조치: "+a.RecoveryReason:" · 미해제")));
            eventHistory.text=controller.FactoryEvents.Count==0?"운전 이벤트 없음":string.Join("\n",controller.FactoryEvents.Reverse().Take(5).Select(e=>
                LocalTime(e.ObservedUtc)+" #"+e.Scenario+" "+e.Action+(string.IsNullOrEmpty(e.Detail)?"":" · "+e.Detail)));
            RefreshTraining();
            var publisher=GetComponent<CellStatePublisher>();
            var client=GetComponent<CellCommandClient>();
            bool online=publisher!=null && publisher.CommandsReady && publisher.IsLastAcknowledgedStateStale==false;
            connectionStatus.text=(online?"● ONLINE · 서버 연결":"◆ OFFLINE · 로컬 운전")+
                (publisher!=null?"\n"+publisher.CellId+"\n마지막 성공 "+(publisher.LastSuccessUtc.HasValue?LocalTime(publisher.LastSuccessUtc.Value):"없음")+"\n"+(publisher.LastError??"상태 전송 "+publisher.SuccessfulPosts+"회"):"")+
                (client!=null?"\n원격 명령 보고 "+client.ReportedResults+"회"+(client.LastError!=null?" · "+client.LastError:""):"");
            connectionStatus.EnableInClassList("status-running",online);
            connectionStatus.EnableInClassList("status-wait",!online);
        }
        private string ProductDescription(ProductRecord record)
        {
            string owner=tracker.TryGetItem(record.Id,out var item) && item.Owner!=null?item.Owner.name:"없음";
            var slot=tracker.FactoryStorageSlot(record.Id);
            return record.Id+" · "+ProductStage(record)+"\n실제 보유 "+owner+(slot!=null?" · "+slot.name:"");
        }
        private string ProductStage(ProductRecord record)
        {
            string stage=record.Location.ToString();
            if(tracker.IsFactoryProductUncertain(record.Id))stage="미확정 · 실물/보유 확인 필요";
            else if(record.Location==ProductLocation.Lost)stage="공정 손실 확정";
            else if(ProductRegistry.IsOutput(record.Location))stage=tracker.FactoryMaterialReceipts.Any(r=>r.Id==record.Id && r.Operation=="CompletedLost")?"완료품 손실":
                tracker.FactoryMaterialReceipts.Any(r=>r.Id==record.Id && r.Operation=="Shipped")?"출하 완료":"최종 적재 완료";
            else if(record.Location==ProductLocation.Waiting)stage="입고 재고";
            else if(record.Location==ProductLocation.Receiving)stage="실물 입고 중";
            else if(record.Location==ProductLocation.Input || record.Location==ProductLocation.Scara)stage="S01 공급";
            else if(record.Location==ProductLocation.MainConveyor || record.Location==ProductLocation.Handoff)stage="주 레일";
            else if(record.Location==ProductLocation.Fanuc)stage="F01 분류";
            else if(ProductRegistry.IsOutfeed(record.Location))stage=record.Destination+" 분기 레일";
            else if(ProductRegistry.IsPacking(record.Location))stage=record.Destination+" 최종 적재 중";
            return stage;
        }
        private static string Duration(double seconds)=>TimeSpan.FromSeconds(Math.Max(0,seconds)).ToString(@"hh\:mm\:ss");
        private static string LocalTime(DateTime utc)=>utc.ToLocalTime().ToString("HH:mm:ss")+" (로컬)";
    }
}
