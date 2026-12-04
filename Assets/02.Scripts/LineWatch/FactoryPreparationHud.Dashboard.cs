using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace LineWatch
{
    public sealed partial class FactoryPreparationHud
    {
        private VisualElement equipmentHost,alarmHost,recoveryHost,controlsHost,eventsHost,advancedHost,logisticsHost,viewport;
        private Label clock,alarmTitle,alarmDevice,alarmChip;
        private readonly Label[] metricValues=new Label[4],metricDetails=new Label[4];
        private ScrollView traceList;
        private readonly Dictionary<string,Label[]> traceRows=new Dictionary<string,Label[]>();
        private Camera dashboardCamera;
        private Rect originalCameraRect;
        private Vector3 originalCameraPosition;
        private Quaternion originalCameraRotation;
        private float originalCameraSize;

        private void BuildDashboardLayout()
        {
            foreach(var area in new[]{"top","bottom","left","right"})
            {var plate=Panel(boundRoot,"factory-backplate");plate.AddToClassList("factory-back-"+area);plate.pickingMode=PickingMode.Ignore;}
            var header=Panel(boundRoot,"factory-header");
            var brand=Panel(header,"factory-brand");Text(brand,"factory-brand-mark","LW");
            var wordmark=Panel(brand,"factory-wordmark");Text(wordmark,"factory-brand-title","LINEWATCH");Text(wordmark,"factory-eyebrow","FACTORY OPERATIONS  /  DIGITAL TWIN");
            title=Text(header,"factory-state", "정지");title.name="factory-state";
            Text(header,"factory-simulation-badge","가상 설비 · 운영 모드");clock=Text(header,"factory-clock", "");

            var left=ScrollPanel(boundRoot,"factory-sidebar","factory-equipment");
            Text(left,"factory-eyebrow","ASSET HEALTH");Text(left,"factory-section-title","설비 상태");Text(left,"factory-muted","단일 공정 · 로봇 5대 · A / B / C");
            equipmentHost=Panel(left,"factory-equipment-list");
            var connection=Panel(left,"factory-divider-section");Text(connection,"factory-eyebrow","DATA CONNECTION");
            connectionStatus=Text(connection,"factory-small", "");connectionStatus.name="connection-status";
            legend=Text(left,"factory-legend", "");
            var logistics=new Foldout{text="입고·출하 / 품목별 재고",value=false,name="logistics-panel"};logistics.AddToClassList("factory-foldout");left.Add(logistics);logisticsHost=logistics;

            var metrics=Panel(boundRoot,"factory-kpis");
            string[] captions={"COMPLETED / 누적 적재","WORK IN PROGRESS","OUTPUT / 운전 분당 적재","MAINTENANCE / 복구"};
            for(int i=0;i<4;i++)
            {
                var card=Panel(metrics,"factory-metric");Text(card,"factory-eyebrow",captions[i]);
                metricValues[i]=Text(card,"factory-metric-value","00");metricValues[i].name="metric-"+i;
                metricDetails[i]=Text(card,"factory-muted", "");
            }
            viewport=Panel(boundRoot,"factory-world-viewport");viewport.name="world-viewport";viewport.pickingMode=PickingMode.Ignore;
            viewport.RegisterCallback<GeometryChangedEvent>(_=>UpdateDashboardCamera());
            var tools=Panel(boundRoot,"factory-camera-tools");Text(tools,"factory-live-tag","LIVE 3D");
            cameraSelection=new DropdownField(CameraLabels.ToList(),0){name="camera-selection"};tools.Add(cameraSelection);
            cameraSelection.RegisterValueChangedCallback(e=>SetCameraView(cameraSelection.index));
            detail=Text(boundRoot,"factory-viewport-caption", "");

            var products=Panel(boundRoot,"factory-products");products.name="product-trace";
            var productHead=Panel(products,"factory-section-row");Text(productHead,"factory-eyebrow","PRODUCT TRACE / A · B · C");
            progress=Text(productHead,"factory-muted", "");progress.name="monitoring-products";
            var columns=Panel(products,"factory-table-head");
            Text(columns,"factory-col-id","상품 ID");Text(columns,"factory-col-kind","품목 / 목적지");Text(columns,"factory-col-stage","현재 위치 / 처리 상태");
            traceList=new ScrollView(ScrollViewMode.Vertical){name="product-rows"};products.Add(traceList);traceRows.Clear();

            var right=ScrollPanel(boundRoot,"factory-right","factory-alarms");
            alarmHost=Panel(right,"factory-alarm-core");
            var alarmHead=Panel(alarmHost,"factory-section-row");Text(alarmHead,"factory-eyebrow","ALARM CENTER");alarmChip=Text(alarmHead,"factory-alarm-chip","NORMAL");
            alarmTitle=Text(alarmHost,"factory-alarm-title", "현재 알람 없음");alarmTitle.name="alarm-title";
            alarmDevice=Text(alarmHost,"factory-accent", "");alarmDevice.name="alarm-device";
            controlsHost=Panel(right,"factory-controls");
            eventsHost=Panel(right,"factory-events");advancedHost=Panel(right,"factory-advanced");
            BuildEquipmentWindow();
            if(dashboardCamera==null)
            {
                dashboardCamera=Camera.main;
                if(dashboardCamera!=null){originalCameraRect=dashboardCamera.rect;originalCameraPosition=dashboardCamera.transform.position;originalCameraRotation=dashboardCamera.transform.rotation;originalCameraSize=dashboardCamera.orthographicSize;}
            }
            selectedCameraView=0;cameraNeedsFit=true;
        }
        private static ScrollView ScrollPanel(VisualElement parent,string style,string name)
        {var panel=new ScrollView(ScrollViewMode.Vertical){name=name};panel.AddToClassList(style);parent.Add(panel);return panel;}
        private void RefreshDashboard()
        {
            clock.text=DateTime.UtcNow.AddHours(9).ToString("HH:mm:ss")+" KST";
            metricValues[0].text=tracker.FactoryCompletedCount.ToString("D3");
            metricDetails[0].text="현장 "+tracker.FactoryOnsiteCompletedCount+" · 반출 "+tracker.FactoryShippedCount+" · 손실 "+tracker.FactoryCompletedLostCount;
            metricValues[1].text=tracker.FactoryResidentCount.ToString("D2");metricDetails[1].text="대기 "+tracker.WaitingSnapshot().Count+" · 미확정 "+tracker.FactoryUncertainCount;
            metricValues[2].text=controller.CompletedPerRunningMinute.ToString("F1");metricDetails[2].text="실제 최종 적재 기준";
            metricValues[3].text=controller.FactoryAlarms.Count(a=>a.AcknowledgedUtc.HasValue).ToString("D2");metricDetails[3].text="누적 운전 "+Duration(controller.TotalRunningSeconds);
            var records=tracker.Snapshot();
            foreach(var id in traceRows.Keys.Where(id=>!records.Any(r=>r.Id==id)).ToArray()){traceRows[id][0].parent.RemoveFromHierarchy();traceRows.Remove(id);}
            var ordered=records.OrderBy(r=>!tracker.IsFactoryProductUncertain(r.Id) && (r.Location==ProductLocation.Lost || ProductRegistry.IsOutput(r.Location) && tracker.FactoryStorageSlot(r.Id)==null)?1:0);
            int rowIndex=0;
            foreach(var record in ordered)
            {
                if(!traceRows.TryGetValue(record.Id,out var cells))
                {
                    var row=Panel(traceList,"factory-product-row");row.name="product-"+record.Id;
                    cells=new[]{Text(row,"factory-col-id",record.Id),Text(row,"factory-col-kind",record.Destination.ToString()),Text(row,"factory-col-stage", "")};traceRows.Add(record.Id,cells);
                }
                cells[2].text=ProductStage(record);cells[2].tooltip=ProductDescription(record);
                var element=cells[0].parent;
                if(traceList.contentContainer.IndexOf(element)!=rowIndex){element.RemoveFromHierarchy();traceList.Insert(rowIndex,element);}rowIndex++;
                cells[2].EnableInClassList("status-fault",tracker.IsFactoryProductUncertain(record.Id));
                cells[2].EnableInClassList("status-running",!tracker.IsFactoryProductUncertain(record.Id) && ProductRegistry.IsOutput(record.Location));
            }
        }
        private void LateUpdate()=>UpdateDashboardCamera();
        private void UpdateDashboardCamera()
        {
            if(dashboardCamera==null || viewport==null || boundRoot==null)return;
            var root=boundRoot.worldBound;var view=viewport.worldBound;
            if(root.width>0 && root.height>0 && view.width>0 && view.height>0)
            {
                var rect=new Rect((view.x-root.x)/root.width,(root.yMax-view.yMax)/root.height,view.width/root.width,view.height/root.height);
                if(dashboardCamera.rect!=rect){dashboardCamera.rect=rect;cameraNeedsFit=true;}
                if(cameraNeedsFit && TryGetCameraShot(selectedCameraView,view.width/view.height,out var position,out var rotation,out var size))
                {dashboardCamera.transform.SetPositionAndRotation(position,rotation);dashboardCamera.orthographicSize=size;cameraNeedsFit=false;}
            }
        }
        private void OnDisable()
        {
            if(dashboardCamera!=null){dashboardCamera.rect=originalCameraRect;dashboardCamera.transform.SetPositionAndRotation(originalCameraPosition,originalCameraRotation);dashboardCamera.orthographicSize=originalCameraSize;dashboardCamera=null;}
        }
        private void OnEnable(){if(boundRoot!=null)Bind();}
    }
}
