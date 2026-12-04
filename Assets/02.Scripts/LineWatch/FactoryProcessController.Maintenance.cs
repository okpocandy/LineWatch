using System;
using System.Collections.Generic;
using UnityEngine;

namespace LineWatch
{
    public sealed partial class FactoryProcessController
    {
        public enum MaintenanceAction { CleanLens, IsolateDrive, OpenGuide, RemoveJam, CloseGuide, EnableCooling, TestEquipment }
        public static string MaintenanceActionName(MaintenanceAction action)=>new[]{"렌즈 세척","분기 구동 차단","가이드 개방","걸림 제거","가이드 닫기","냉각 팬 가동","복귀 시험"}[(int)action];
        public sealed partial class FactoryTrainingIncident
        {
            public bool DiagnosisCompleted {get;internal set;}
            public float Contamination {get;internal set;}=.7f;
            public float SensorAlignment {get;internal set;}=.2f;
            public float SensorSignal=>(1-Contamination)*Mathf.Max(0,1-Mathf.Abs(SensorAlignment-.7f)/.7f)*100;
            public bool DriveIsolated {get;internal set;}
            public bool GuideOpen {get;internal set;}
            public bool JamPresent {get;internal set;}=true;
            public bool CoolingOn {get;internal set;}
            public float Temperature {get;internal set;}=94;
            public bool TestPassed {get;internal set;}
            private readonly List<string> repairs=new List<string>();
            public IReadOnlyList<string> Repairs=>repairs.AsReadOnly();
            internal void LogRepair(string action)=>repairs.Add(DateTime.UtcNow.ToString("O")+" · "+action);
        }
        public string LastInspectionEquipment {get;private set;}
        public string LastInspectionReading {get;private set;}
        public int InspectionCount {get;private set;}
        public static readonly string[] MaintenanceEquipment={"S01","F01","S02","S03","S04","MAIN","BRANCH-A","BRANCH-B","BRANCH-C"};
        public readonly struct EquipmentCondition
        {
            public readonly TrainingIncidentKind Kind;
            public readonly string Source;
            public readonly float Contamination,Alignment,Signal,Temperature;
            public readonly bool CoolingOn,DriveIsolated,GuideOpen,JamPresent,HasIncident,DiagnosisCompleted,TestPassed,CausePresent;
            internal EquipmentCondition(TrainingIncidentKind kind,FactoryTrainingIncident incident,bool current)
            {
                Kind=kind;Source=incident==null?"정상 기준값":current?"현재 장애 모델":"최근 보전값";
                Contamination=incident?.Contamination??.02f;Alignment=incident?.SensorAlignment??.7f;
                Signal=(1-Contamination)*Mathf.Max(0,1-Mathf.Abs(Alignment-.7f)/.7f)*100;
                Temperature=incident?.Temperature??38;CoolingOn=incident?.CoolingOn??false;
                DriveIsolated=incident?.DriveIsolated??false;GuideOpen=incident?.GuideOpen??false;JamPresent=incident?.JamPresent??false;
                HasIncident=incident!=null;DiagnosisCompleted=incident?.DiagnosisCompleted??false;TestPassed=incident?.TestPassed??false;CausePresent=incident?.CausePresent??false;
            }
        }
        // Read-only condition monitoring. Opening a window never performs a diagnosis or repair.
        public bool TryGetEquipmentCondition(string equipment,out EquipmentCondition condition)
        {
            condition=default;
            TrainingIncidentKind kind;
            if(equipment=="MAIN")kind=TrainingIncidentKind.PhotoeyeObstructed;
            else if(equipment=="BRANCH-A" || equipment=="BRANCH-B" || equipment=="BRANCH-C")kind=TrainingIncidentKind.OutfeedBlocked;
            else if(equipment=="S01" || equipment=="F01" || equipment=="S02" || equipment=="S03" || equipment=="S04")kind=TrainingIncidentKind.ServoTemperature;
            else return false;
            var i=trainingHistory.FindLast(h=>h.EquipmentId==equipment && h.Kind==kind);
            condition=new EquipmentCondition(kind,i,ReferenceEquals(i,CurrentTraining));return true;
        }
        public string EquipmentConditionReading(string equipment)
        {
            if(!TryGetEquipmentCondition(equipment,out var c))return "입출하 상태는 위 재고·슬롯 정보에서 확인합니다.\n이 지점에는 별도 고장 진단 센서가 구성되지 않았습니다.";
            string reading=c.Kind==TrainingIncidentKind.PhotoeyeObstructed?SensorCondition(c.Contamination,c.Alignment):
                c.Kind==TrainingIncidentKind.ServoTemperature?ServoCondition(c.Temperature,c.CoolingOn):JamCondition(c.DriveIsolated,c.GuideOpen,c.JamPresent);
            return "가상 진단값 · "+c.Source+"\n"+reading;
        }
        private static string SensorCondition(float contamination,float alignment)
        {
            float signal=(1-contamination)*Mathf.Max(0,1-Mathf.Abs(alignment-.7f)/.7f)*100;
            return "렌즈 오염 "+(contamination*100).ToString("F0")+"% / 수신 신호 "+signal.ToString("F0")+"% (정상 80% 이상)\n광축 "+(alignment*100).ToString("F0")+"%";
        }
        private static string ServoCondition(float temperature,bool cooling)=>"서보 온도 "+temperature.ToString("F1")+"°C (복귀 60°C 이하) / 냉각 팬 "+(cooling?"가동":"정지");
        private static string JamCondition(bool isolated,bool guide,bool jam)=>(isolated?"구동 차단":"구동 허용")+" / "+(guide?"가이드 열림":"가이드 닫힘")+" / "+(jam?"걸림 감지":"통로 확보");
        private bool MaintenanceReady(int expected,string equipment,out string error)
        {
            error=null;
            if(!Application.isPlaying || !isActiveAndEnabled || !IsFaulted || CurrentTraining==null || CurrentTraining.Number!=expected || Time.timeScale<=0)
            {error="현재 고장과 점검 대상 번호를 다시 확인하세요.";return false;}
#if UNITY_EDITOR
            if(UnityEditor.EditorApplication.isPaused){error="에디터 일시정지를 해제하세요.";return false;}
#endif
            if(Array.IndexOf(MaintenanceEquipment,equipment)<0){error="점검할 설비를 선택하세요.";return false;}
            return true;
        }
        public bool TryInspectEquipment(int expected,string equipment,out string reading,out string error)
        {
            reading=null;if(!MaintenanceReady(expected,equipment,out error))return false;
            LastInspectionEquipment=equipment;InspectionCount++;
            if(equipment!=CurrentTraining.EquipmentId)reading=equipment+" · 현재 진단 정상. 알람 대상 "+CurrentTraining.EquipmentId+"를 확인하세요.";
            else {CurrentTraining.DiagnosisCompleted=true;reading=MaintenanceReading();CurrentTraining.LogRepair("설비 진단 · "+reading);RecordFactoryEvent("설비 점검",equipment+" · "+reading);}
            LastInspectionReading=reading;return true;
        }
        public string MaintenanceReading()
        {
            var i=CurrentTraining;if(i==null || !i.DiagnosisCompleted)return "설비를 선택해 진단을 실행하세요.";
            if(i.Kind==TrainingIncidentKind.PhotoeyeObstructed)return SensorCondition(i.Contamination,i.SensorAlignment);
            if(i.Kind==TrainingIncidentKind.OutfeedBlocked)return JamCondition(i.DriveIsolated,i.GuideOpen,i.JamPresent);
            return ServoCondition(i.Temperature,i.CoolingOn);
        }
        public bool CanMaintenanceAction(int expected,string equipment,MaintenanceAction action,out string error)
        {
            if(!MaintenanceReady(expected,equipment,out error))return false;var i=CurrentTraining;
            if(equipment!=i.EquipmentId || !i.DiagnosisCompleted || !i.CausePresent){error="해당 설비의 진단 결과와 남은 원인을 확인하세요.";return false;}
            bool ready=false;
            if(i.Kind==TrainingIncidentKind.PhotoeyeObstructed)
                ready=action==MaintenanceAction.CleanLens && i.Contamination>.05f || action==MaintenanceAction.TestEquipment && i.SensorSignal>=80;
            else if(i.Kind==TrainingIncidentKind.OutfeedBlocked)
                ready=action==MaintenanceAction.IsolateDrive && !i.DriveIsolated || action==MaintenanceAction.OpenGuide && i.DriveIsolated && !i.GuideOpen ||
                    action==MaintenanceAction.RemoveJam && i.DriveIsolated && i.GuideOpen && i.JamPresent || action==MaintenanceAction.CloseGuide && i.GuideOpen && !i.JamPresent ||
                    action==MaintenanceAction.TestEquipment && i.DriveIsolated && !i.GuideOpen && !i.JamPresent;
            else ready=action==MaintenanceAction.EnableCooling && !i.CoolingOn || action==MaintenanceAction.TestEquipment && i.CoolingOn && i.Temperature<=60;
            if(!ready)error="진단값과 조작 순서를 확인하세요: "+i.Remedy;return ready;
        }
        public bool TryMaintenanceAction(int expected,string equipment,MaintenanceAction action,out string error)
        {
            if(!CanMaintenanceAction(expected,equipment,action,out error))return false;var i=CurrentTraining;
            switch(action)
            {
                case MaintenanceAction.CleanLens:i.Contamination=.02f;break;
                case MaintenanceAction.IsolateDrive:i.DriveIsolated=true;break;
                case MaintenanceAction.OpenGuide:i.GuideOpen=true;break;
                case MaintenanceAction.RemoveJam:i.JamPresent=false;break;
                case MaintenanceAction.CloseGuide:i.GuideOpen=false;break;
                case MaintenanceAction.EnableCooling:i.CoolingOn=true;break;
                case MaintenanceAction.TestEquipment:
                    i.TestPassed=true;i.DriveIsolated=false;i.ApplyRemedy(i.EquipmentId+" · 수리 후 복귀 시험 통과 · "+MaintenanceReading());break;
            }
            i.LogRepair(MaintenanceActionName(action)+" · "+MaintenanceReading());RecordFactoryEvent("설비 수리",equipment+" · "+MaintenanceActionName(action));NotifyOperatorCommand();return true;
        }
        public bool TryAdjustSensorAlignment(int expected,string equipment,float alignment,out string error)
        {
            if(!MaintenanceReady(expected,equipment,out error))return false;var i=CurrentTraining;
            if(equipment!=i.EquipmentId || !i.DiagnosisCompleted || !i.CausePresent || i.Kind!=TrainingIncidentKind.PhotoeyeObstructed || float.IsNaN(alignment) || alignment<0 || alignment>1)
            {error="진단한 센서의 광축을 0~100% 범위에서 조정하세요.";return false;}
            i.SensorAlignment=alignment;i.LogRepair("광축 조정 "+(alignment*100).ToString("F0")+"%");return true;
        }
        private void UpdateMaintenance(float seconds)
        {if(CurrentTraining!=null && IsFaulted && CurrentTraining.CoolingOn && Time.timeScale>0)CurrentTraining.Temperature=Mathf.Max(35,CurrentTraining.Temperature-seconds*8);}
    }
}
