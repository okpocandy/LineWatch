using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.TextCore.Text;
using UnityEngine.UIElements;

namespace LineWatch
{
    [DefaultExecutionOrder(1000)]
    [DisallowMultipleComponent]
    public sealed class FactoryOperationsHud : MonoBehaviour
    {
        [SerializeField] private FontAsset interfaceFont;
        private CellRunController cell;
        private CellProductTracker tracker;
        private CellIncidentDirector director;
        private CellStatePublisher publisher;
        private LineWatchCellLayout layout;
        private UIDocument document;
        private VisualElement root;
        private VisualElement viewport;
        private Camera cameraView;
        private Rect originalRect;
        private Vector3 originalCameraPosition;
        private float originalCameraSize;
        private double nextRefresh;
        private string message;
        private LineWatchCellLayout[] cells;
        private FactoryIncidentScheduler scheduler;
        private int selectedCell;
        public int SelectedCell => selectedCell;
        private readonly Dictionary<string, VisualElement> devices = new Dictionary<string, VisualElement>();
        public UIDocument Document => document;
        private static readonly Color Green = new Color(.29f,.82f,.65f), Amber = new Color(.94f,.72f,.30f), Red = new Color(.98f,.39f,.43f);

        private void Start()
        {
            cells = FindObjectsByType<LineWatchCellLayout>(FindObjectsSortMode.None).OrderBy(l => l.name).ToArray();
            scheduler = FindFirstObjectByType<FactoryIncidentScheduler>();
            SetCellReferences(0); document = GetComponent<UIDocument>();
            cameraView = Camera.main;
            if (cameraView != null) { originalRect = cameraView.rect; originalCameraPosition = cameraView.transform.position; originalCameraSize = cameraView.orthographicSize; }
            BindDocument();
        }
        private void BindDocument()
        {
            root = document.rootVisualElement;
            RebuildDevices();
            if (interfaceFont != null) root.style.unityFontDefinition = FontDefinition.FromSDFFont(interfaceFont);
            var selector = root.Q("cell-selector"); selector.Clear();
            for (int i = 0; i < cells.Length; i++)
            {
                int index = i; var button = new Button(() => SelectCell(index)) { name = "select-cell-" + i };
                selector.Add(button);
            }
            Bind("start", () => Control(cell.State == CellRunState.Paused ? CellRunCommand.Resume : CellRunCommand.Start));
            Bind("pause", () => Control(CellRunCommand.Pause)); Bind("stop", () => Control(CellRunCommand.Stop));
            Bind("remedy", () => { director.TryApplyRemedy(out var error); message = error ?? "원인 조치 완료. 고장은 아직 유지 중입니다."; Refresh(); });
            Bind("recover", () => { bool ok = director.Current != null ? director.TryRecoverAndResume(out var error) : cell.TryExecute(CellRunCommand.Reset, out error); message = ok ? "명시 복구 요청 반영 · 운전 상태를 확인하세요." : error; Refresh(); });
            Bind("view-overview", () => SetView(0)); Bind("view-cell", () => SetView(1)); Bind("view-output", () => SetView(2));
            if (cameraView != null)
            {
                viewport = root.Q("world-viewport"); viewport.RegisterCallback<GeometryChangedEvent>(_ => UpdateViewport());
                UpdateViewport(); SetView(0);
            }
            Refresh();
        }
        private void SetCellReferences(int index)
        {
            selectedCell = index; layout = cells[index]; cell = layout.GetComponent<CellRunController>();
            tracker = layout.GetComponent<CellProductTracker>(); director = layout.GetComponent<CellIncidentDirector>(); publisher = layout.GetComponent<CellStatePublisher>();
        }
        private void RebuildDevices()
        {
            devices.Clear(); root.Q("equipment-list").Clear();
            AddDevice(layout.ScaraId, "SCARA / 4축 피킹"); AddDevice(layout.FanucId, "FANUC / 6축 분류");
            AddDevice("INFEED-01", "투입 컨베이어"); AddDevice("OUTFEED-A", "출구 A / 수거 포트"); AddDevice("OUTFEED-B", "출구 B / 수거 포트");
        }
        public void SelectCell(int index)
        {
            if (cells == null || index < 0 || index >= cells.Length) return;
            SetCellReferences(index); message = null; RebuildDevices(); SetView(1); Refresh();
        }
        private void Bind(string name, Action action) => root.Q<Button>(name).clicked += action;
        private void Control(CellRunCommand command) { bool ok = cell.TryExecute(command, out var error); message = ok ? "조작 요청 반영: " + command : error; Refresh(); }
        private void AddDevice(string id, string title)
        {
            var row = new VisualElement { name = "device-" + id }; row.AddToClassList("equipment");
            var head = new VisualElement(); head.AddToClassList("equipment-head");
            var led = new VisualElement { name = "led" }; led.AddToClassList("led"); head.Add(led);
            var name = new Label(id); name.AddToClassList("equipment-name"); head.Add(name); row.Add(head);
            var detail = new Label(title) { name = "detail" }; detail.AddToClassList("equipment-detail"); row.Add(detail);
            root.Q("equipment-list").Add(row); devices.Add(id, row);
        }
        private void Update()
        {
            if (document != null && document.rootVisualElement != root) BindDocument();
            if (root != null && Time.realtimeSinceStartupAsDouble >= nextRefresh) { nextRefresh = Time.realtimeSinceStartupAsDouble + .25; Refresh(); }
        }
        private void SetText(string name, string value) => root.Q<Label>(name).text = value;
        private static string Clock(double seconds) => TimeSpan.FromSeconds(Math.Max(0, seconds)).ToString(@"mm\:ss");
        private void Refresh()
        {
            UpdateViewport();
            var records = tracker.Snapshot(); var incident = director.Current;
            int a = records.Count(r => r.Location == ProductLocation.OutputA), b = records.Count(r => r.Location == ProductLocation.OutputB);
            var all = cells.SelectMany(l => l.GetComponent<CellProductTracker>().Snapshot()).ToArray();
            int totalA = all.Count(r => r.Location == ProductLocation.OutputA), totalB = all.Count(r => r.Location == ProductLocation.OutputB);
            int running = cells.Count(l => l.GetComponent<CellRunController>().State == CellRunState.Running);
            int faults = cells.Count(l => l.GetComponent<CellRunController>().IsFaulted);
            double runningTime = cells.Max(l => l.GetComponent<CellIncidentDirector>().RunningSeconds);
            SetText("factory-summary", "공통 입고 / 작업 구역 " + cells.Length + "곳 / 로봇 " + cells.Length*2 + "대");
            SetText("selected-summary", "작업 구역 " + (selectedCell+1).ToString("00") + " 선택 · 조작/알람/상품 적용");
            SetText("viewport-caption", "ONE FACTORY · SHARED INFEED · 6 ROBOTS · MOTION 6×");
            for (int i = 0; i < cells.Length; i++)
            {
                var c = cells[i].GetComponent<CellRunController>(); var button = root.Q<Button>("select-cell-"+i);
                button.text = (selectedCell == i ? "▶ " : "") + (i+1).ToString("00") + " " + (c.IsFaulted ? "▲ 고장" : c.State == CellRunState.Running ? "● 운전" : "◆ 정지");
                button.style.color = c.IsFaulted ? Red : c.State == CellRunState.Running ? Green : Amber;
            }
            SetText("clock", DateTime.UtcNow.AddHours(9).ToString("HH:mm:ss") + " KST");
            SetText("cell-state", "공장 운전 " + running + "/" + cells.Length + " · 고장 " + faults);
            root.Q("cell-led").style.backgroundColor = faults > 0 ? Red : running > 0 ? Green : Amber;
            SetText("kpi-completed", (totalA+totalB).ToString("000")); SetText("kpi-destinations", "전체 A " + totalA + " / B " + totalB);
            SetText("kpi-wip", cells.Sum(l => l.GetComponent<CellProductTracker>().ResidentProductCount).ToString("00"));
            SetText("kpi-waiting", "전체 대기 " + cells.Sum(l => l.GetComponent<CellProductTracker>().WaitingSnapshot().Count));
            SetText("kpi-rate", (runningTime > 0 ? (totalA+totalB)*60/runningTime : 0).ToString("F1"));
            SetText("kpi-repairs", cells.Sum(l => l.GetComponent<CellIncidentDirector>().ResolvedCount).ToString("00")); SetText("kpi-uptime", "공장 운전 경과 " + Clock(runningTime));
            string faultId = incident?.EquipmentId ?? (cell.ActiveFault.HasValue ? cell.ActiveFault.Value.EquipmentId : null);
            foreach (var pair in devices)
            {
                bool affected = cell.IsFaulted && (pair.Key == faultId || faultId == null);
                Color color = affected ? Red : cell.IsFaulted || cell.State != CellRunState.Running ? Amber : Green;
                pair.Value.Q("led").style.backgroundColor = color;
                string detail = affected ? "▲ 고장 · " + (incident?.Title ?? "상태 검증 오류") : cell.IsFaulted ? "◆ 인터록 대기" : cell.State != CellRunState.Running ? "◆ 정지 / 준비" : "● 정상 · 대기";
                if (!cell.IsFaulted && cell.State == CellRunState.Running)
                {
                    if (pair.Key == layout.ScaraId && cell.AutomaticPhase == CellRunController.AutomaticTransferPhase.Scara) detail = "● 정상 · " + layout.Scara.GetComponent<RobotWaypointSequence>().StepName;
                    if (pair.Key == layout.FanucId && cell.AutomaticPhase == CellRunController.AutomaticTransferPhase.Fanuc) detail = "● 정상 · " + layout.Fanuc.GetComponent<RobotWaypointSequence>().StepName;
                    if (pair.Key == "INFEED-01") detail = "● 정상 · 대기 " + tracker.WaitingSnapshot().Count + "개";
                    if (pair.Key.StartsWith("OUTFEED")) detail = "● 정상 · 이송 " + records.Count(r => r.Location == (pair.Key == "OUTFEED-A" ? ProductLocation.OutfeedA : ProductLocation.OutfeedB)) + "개";
                }
                pair.Value.Q<Label>("detail").text = detail;
            }
            bool online = publisher != null && publisher.ConnectionState == CellStatePublisher.LinkState.Online;
            SetText("connection", online ? "● ONLINE" : "◆ OFFLINE · 로컬 운전"); root.Q<Label>("connection").style.color = online ? Green : Amber;
            SetText("connection-detail", online ? "실제 서버 상태 전송 확인" : "서버 연결 없이 시뮬레이션 중입니다.\n실제 PLC/현장 데이터는 사용하지 않습니다.");
            SetText("alarm-chip", cell.IsFaulted ? "▲ FAULT" : "● 정상"); root.Q<Label>("alarm-chip").style.color = cell.IsFaulted ? Red : Green;
            SetText("alarm-title", incident?.Title ?? (cell.IsFaulted ? "설비 상태 검증 오류" : "진행 중인 알람이 없습니다"));
            SetText("alarm-device", incident != null ? "가상 훈련 #" + incident.Number + " · " + incident.EquipmentId : "가상 훈련 / 셀 인터록 감시");
            SetText("alarm-detail", incident?.Detail ?? (cell.IsFaulted ? cell.FaultReason : "설비 상태 감시 중입니다. 약 2분마다 임의의 훈련 장애가 발생합니다."));
            double nextIncident = scheduler != null ? scheduler.SecondsToNext : director.SecondsToNext;
            SetText("next-incident", incident != null ? "선택 셀 정지 · 조치 대기" : "공장 다음 훈련   " + Clock(nextIncident));
            root.Q("timer-fill").style.width = Length.Percent((float)(nextIncident / director.IntervalSeconds * 100));
            SetText("repair-step", incident == null ? "센서 오염 / 출구 막힘 / 서보 온도" : incident.CausePresent ? "1단계: 원인 조치가 필요합니다." : "2단계: 원인 조치 완료 · 명시 해제 대기");
            root.Q<Button>("remedy").text = "1. " + (incident?.Remedy ?? "원인 조치");
            root.Q<Button>("remedy").SetEnabled(incident != null && incident.CausePresent && cell.IsFaulted);
            root.Q<Button>("recover").text = incident != null ? "2. 고장 해제 · 운전 재개" : "고장 해제 · 기록 유지";
            root.Q<Button>("recover").SetEnabled(incident != null ? !incident.CausePresent : cell.CanExecute(CellRunCommand.Reset, out _));
            SetText("action-result", message ?? director.LastError ?? "");
            root.Q<Button>("start").SetEnabled(cell.CanExecute(cell.State == CellRunState.Paused ? CellRunCommand.Resume : CellRunCommand.Start, out _));
            root.Q<Button>("pause").SetEnabled(cell.CanExecute(CellRunCommand.Pause, out _)); root.Q<Button>("stop").SetEnabled(cell.CanExecute(CellRunCommand.Stop, out _));
            SetText("product-summary", "등록 " + records.Count + " · 배출 " + (a+b) + " · 공정 내 " + tracker.ResidentProductCount);
            var rows = root.Q<ScrollView>("product-rows"); rows.Clear();
            var visible = records.Where(r => r.Location != ProductLocation.OutputA && r.Location != ProductLocation.OutputB)
                .Concat(records.Where(r => r.Location == ProductLocation.OutputA || r.Location == ProductLocation.OutputB).Reverse().Take(3)).Take(14);
            foreach (var r in visible)
            {
                var row = new VisualElement(); row.AddToClassList("product-row");
                AddColumn(row,r.Id,"col-id"); AddColumn(row,r.Destination.ToString(),"col-destination"); AddColumn(row,LocationName(r.Location),"col-state"); rows.Add(row);
            }
            var events = root.Q<ScrollView>("event-list"); events.Clear();
            if (director.History.Count == 0) AddEvent(events,"모니터링 시작\n정상 공급과 실제 출구 배출을 추적합니다.");
            foreach (var e in director.History.Reverse().Take(5)) AddEvent(events,e.OccurredUtc.AddHours(9).ToString("HH:mm") + "  " + e.EquipmentId + "\n" + e.Title + (e.ResolvedUtc.HasValue ? " · 복구 완료" : " · 조치 중"));
        }
        private static void AddColumn(VisualElement row, string text, string style) { var l = new Label(text); l.AddToClassList(style); row.Add(l); }
        private static void AddEvent(VisualElement row, string text) { var l = new Label(text); l.AddToClassList("event"); row.Add(l); }
        public static string LocationName(ProductLocation p)
        {
            switch(p) { case ProductLocation.Waiting:return "공급 / 대기"; case ProductLocation.Input:return "투입 정지점"; case ProductLocation.Scara:return "SCARA 보유"; case ProductLocation.Handoff:return "인계대";
                case ProductLocation.Fanuc:return "FANUC 보유"; case ProductLocation.OutfeedA:return "출구 A 이송 중"; case ProductLocation.OutfeedB:return "출구 B 이송 중";
                case ProductLocation.OutputA:case ProductLocation.OutputB:return "배출 완료"; case ProductLocation.Removed:return "명시 제거"; default:return "손실 확정"; }
        }
        public void SetView(int view)
        {
            if (cameraView == null) return;
            Vector3 focus = view == 2 ? (layout.OutputAExit.position + layout.OutputBExit.position)*.5f :
                (layout.Scara.transform.position + layout.Fanuc.transform.position)*.5f + Vector3.up*.5f;
            cameraView.transform.position = view == 0 ? originalCameraPosition : focus - cameraView.transform.forward * 10;
            cameraView.orthographicSize = view == 0 ? originalCameraSize : 2.8f;
        }
        private void UpdateViewport()
        {
            if (cameraView == null || viewport == null || root.worldBound.width <= 0 || root.worldBound.height <= 0) return;
            var r = root.worldBound; var b = viewport.worldBound;
            if (b.width > 0 && b.height > 0) cameraView.rect = new Rect((b.x-r.x)/r.width, (r.yMax-b.yMax)/r.height, b.width/r.width, b.height/r.height);
        }
        private void OnDisable()
        {
            if (cameraView != null) { cameraView.rect = originalRect; cameraView.transform.position = originalCameraPosition; cameraView.orthographicSize = originalCameraSize; }
        }
    }
}
