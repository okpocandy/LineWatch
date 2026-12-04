using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace LineWatch
{
    public sealed partial class FactoryProcessController
    {
        public enum TrainingIncidentKind { PhotoeyeObstructed, OutfeedBlocked, ServoTemperature }
        public sealed partial class FactoryTrainingIncident
        {
            public int Number {get;}
            public int Scenario {get;}
            public TrainingIncidentKind Kind {get;}
            public string EquipmentId {get;}
            public string Title {get;}
            public string Remedy {get;}
            public DateTime OccurredUtc {get;}
            public bool CausePresent {get;private set;}=true;
            public string RemedyReason {get;private set;}
            public DateTime? RemediedUtc {get;private set;}
            public string RecoveryReason {get;private set;}
            public DateTime? ResolvedUtc {get;private set;}
            internal FactoryTrainingIncident(int number,int scenario,TrainingIncidentKind kind,string equipment,string title,string remedy)
            {
                Number=number;Scenario=scenario;Kind=kind;EquipmentId=equipment;Title=title;Remedy=remedy;OccurredUtc=DateTime.UtcNow;
                Contamination=kind==TrainingIncidentKind.PhotoeyeObstructed?.7f:.02f;
                SensorAlignment=kind==TrainingIncidentKind.PhotoeyeObstructed?.2f:.7f;
                Temperature=kind==TrainingIncidentKind.ServoTemperature?94:38;JamPresent=kind==TrainingIncidentKind.OutfeedBlocked;
            }
            internal void ApplyRemedy(string reason){CausePresent=false;RemedyReason=reason;RemediedUtc=DateTime.UtcNow;}
            internal void Acknowledge(string reason,DateTime utc){RecoveryReason=reason;ResolvedUtc=utc;}
        }
        public const double TrainingIntervalSeconds=120;
        public const double MinimumIncidentIntervalSeconds=30;
        [SerializeField] private bool trainingEnabled=true;
        private double trainingElapsed;
        private double trainingDeadline;
        private readonly System.Random trainingRandom=new System.Random();
        private readonly List<FactoryTrainingIncident> trainingHistory=new List<FactoryTrainingIncident>();
        public bool TrainingEnabled=>trainingEnabled;
        public FactoryTrainingIncident CurrentTraining {get;private set;}
        public IReadOnlyList<FactoryTrainingIncident> TrainingHistory=>trainingHistory.AsReadOnly();
        public double TrainingSecondsToNext=>CurrentTraining==null?Math.Max(0,trainingDeadline-trainingElapsed):0;
        private void ScheduleNextIncident(){trainingElapsed=0;trainingDeadline=MinimumIncidentIntervalSeconds+trainingRandom.NextDouble()*(TrainingIntervalSeconds-MinimumIncidentIntervalSeconds);}

        private bool AdvanceFactoryTraining(float seconds)
        {
            if(!trainingEnabled || CurrentTraining!=null)return false;
            trainingElapsed+=seconds;
            if(trainingElapsed<trainingDeadline)return false;
            var kind=(TrainingIncidentKind)trainingRandom.Next(3);
            var targets=TrainingTargets(kind);
            return TryTriggerTrainingIncident(kind,targets[trainingRandom.Next(targets.Length)],out _);
        }
        private static string[] TrainingTargets(TrainingIncidentKind kind)=>kind==TrainingIncidentKind.PhotoeyeObstructed?new[]{"MAIN"}:
            kind==TrainingIncidentKind.OutfeedBlocked?new[]{"BRANCH-A","BRANCH-B","BRANCH-C"}:new[]{"S01","F01","S02","S03","S04"};

        public bool TryTriggerTrainingIncident(TrainingIncidentKind kind,string equipmentId,out string error)
        {
            error=null;
            if(!AllowsTrackerMutation || !Started || tracker.IsFaulted || CurrentTraining!=null)
            {error="미해결 훈련이 없는 정상 운전에서만 가상 장애를 발생시킵니다.";return false;}
#if UNITY_EDITOR
            if(UnityEditor.EditorApplication.isPaused){error="에디터 일시정지를 해제하세요.";return false;}
#endif
            if(!Enum.IsDefined(typeof(TrainingIncidentKind),kind) || !TrainingTargets(kind).Contains(equipmentId))
            {error="훈련 종류에 연결된 새 공정 설비를 선택하세요.";return false;}
            string title=kind==TrainingIncidentKind.PhotoeyeObstructed?"광센서 수신 신호 저하":kind==TrainingIncidentKind.OutfeedBlocked?"분기 이송 걸림":"서보 과열";
            string remedy=kind==TrainingIncidentKind.PhotoeyeObstructed?"렌즈 세척·광축 조정 후 수신 시험":kind==TrainingIncidentKind.OutfeedBlocked?"구동 차단·가이드 개방·걸림 제거 후 복귀 시험":"냉각 팬 가동 후 온도 재측정";
            // Publish the virtual cause before latching: no release, item move or ownership change.
            CurrentTraining=new FactoryTrainingIncident(trainingHistory.Count+1,tracker.ScenarioNumber,kind,equipmentId,title,remedy);
            LastInspectionEquipment=null;LastInspectionReading=null;
            trainingHistory.Add(CurrentTraining);
            LatchFault(equipmentId+" 설비 응답 이상 · 현장 점검 필요",equipmentId);return true;
        }
        public bool CanApplyTrainingRemedy(int expectedIncident,string reason,out string error)
        {
            error=null;
            error="설비를 점검하고 고장별 수리 조작과 복귀 시험을 수행하세요. 사유 입력만으로 원인을 해제하지 않습니다.";return false;
        }
        public bool TryApplyTrainingRemedy(int expectedIncident,string reason,out string error)
        {
            return CanApplyTrainingRemedy(expectedIncident,reason,out error);
        }
        private void CompleteTrainingRecovery(string reason,DateTime utc)
        {
            if(CurrentTraining==null)return;
            CurrentTraining.Acknowledge(reason,utc);CurrentTraining=null;ScheduleNextIncident();
        }
    }
}
