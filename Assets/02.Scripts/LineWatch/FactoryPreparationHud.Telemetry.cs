using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace LineWatch
{
    public sealed partial class FactoryPreparationHud
    {
        private sealed class ConditionSample
        {
            public float Time;
            public float[] Values;
        }
        private readonly Dictionary<string,List<ConditionSample>> conditionHistory=new Dictionary<string,List<ConditionSample>>();
        private readonly VisualElement[] conditionCards=new VisualElement[3];
        private readonly Label[] conditionNames=new Label[3],conditionValues=new Label[3],conditionLimits=new Label[3],conditionLegend=new Label[3];
        private readonly ProgressBar[] conditionGauges=new ProgressBar[3];
        private static readonly Color[] ConditionColors={new Color(.35f,.85f,.96f),new Color(1,.73f,.35f),new Color(.74f,.6f,1)};
        private Label conditionSource,conditionAxis;
        private VisualElement conditionDashboard,conditionPlot;
        private FactoryProcessController.EquipmentCondition displayedCondition;
        private float nextConditionSample;

        private void BuildConditionDashboard(VisualElement host)
        {
            conditionHistory.Clear();nextConditionSample=0;
            conditionDashboard=Panel(host,"factory-condition-dashboard");conditionDashboard.name="condition-dashboard";
            Text(conditionDashboard,"factory-eyebrow","CONDITION / 상시 진단·최근 30초");
            conditionSource=Text(conditionDashboard,"factory-small","");conditionSource.name="equipment-condition";
            var grid=Panel(conditionDashboard,"factory-condition-grid");
            for(int i=0;i<3;i++)
            {
                var card=Panel(grid,"factory-condition-card");conditionCards[i]=card;card.name="condition-card-"+i;
                conditionNames[i]=Text(card,"factory-eyebrow","");conditionNames[i].style.color=ConditionColors[i];
                conditionValues[i]=Text(card,"factory-condition-number","");conditionValues[i].name="condition-value-"+i;
                conditionGauges[i]=new ProgressBar{lowValue=0,highValue=100,name="condition-gauge-"+i};conditionGauges[i].AddToClassList("factory-condition-gauge");card.Add(conditionGauges[i]);
                conditionGauges[i].Q(className:"unity-progress-bar__progress").style.backgroundColor=ConditionColors[i];
                conditionLimits[i]=Text(card,"factory-condition-limit","");
            }
            var legendRow=Panel(conditionDashboard,"factory-condition-legend");
            for(int i=0;i<3;i++){conditionLegend[i]=Text(legendRow,"factory-condition-limit","");conditionLegend[i].style.color=ConditionColors[i];}
            conditionAxis=Text(conditionDashboard,"factory-condition-limit","");
            conditionPlot=Panel(conditionDashboard,"factory-condition-plot");conditionPlot.name="condition-plot";
            conditionPlot.pickingMode=PickingMode.Ignore;conditionPlot.generateVisualContent+=DrawConditionPlot;
            var times=Panel(conditionDashboard,"factory-section-row");Text(times,"factory-condition-limit","−30초");Text(times,"factory-condition-limit","−15초");Text(times,"factory-condition-limit","현재");
            Text(conditionDashboard,"factory-condition-limit","가상 설비 모델 · 0.5초 간격 관측\n정상 기준값은 일정하며 수리·냉각 시 실제 모델 변화가 표시됩니다.");
        }
        private static float[] ConditionValues(FactoryProcessController.EquipmentCondition c)
        {
            if(c.Kind==FactoryProcessController.TrainingIncidentKind.PhotoeyeObstructed)return new[]{c.Contamination*100,c.Signal,c.Alignment*100};
            if(c.Kind==FactoryProcessController.TrainingIncidentKind.ServoTemperature)return new[]{c.Temperature,c.CoolingOn?1f:0f};
            return new[]{c.DriveIsolated?1f:0f,c.GuideOpen?1f:0f,c.JamPresent?1f:0f};
        }
        private static float ConditionMaximum(FactoryProcessController.TrainingIncidentKind kind,int series)=>kind==FactoryProcessController.TrainingIncidentKind.PhotoeyeObstructed?100:kind==FactoryProcessController.TrainingIncidentKind.ServoTemperature && series==0?120:1;
        private void SampleConditions()
        {
            if(Time.unscaledTime<nextConditionSample)return;nextConditionSample=Time.unscaledTime+.5f;
            foreach(string id in FactoryProcessController.MaintenanceEquipment)
            {
                if(!controller.TryGetEquipmentCondition(id,out var c))continue;
                if(!conditionHistory.TryGetValue(id,out var samples)){samples=new List<ConditionSample>();conditionHistory.Add(id,samples);}
                samples.Add(new ConditionSample{Time=Time.unscaledTime,Values=ConditionValues(c)});
                while(samples.Count>61 || samples.Count>0 && samples[0].Time<Time.unscaledTime-30)samples.RemoveAt(0);
            }
        }
        private void RefreshConditionDashboard()
        {
            bool available=controller.TryGetEquipmentCondition(selectedEquipment,out var c);
            conditionDashboard.style.display=available?DisplayStyle.Flex:DisplayStyle.None;
            if(!available)return;
            displayedCondition=c;
            conditionSource.text="가상 진단값 · "+c.Source+(c.HasIncident?"\n진단 "+(c.DiagnosisCompleted?"완료":"대기")+"  ·  복귀 시험 "+(c.TestPassed?"통과":"미통과")+"  ·  원인 "+(c.CausePresent?"남아 있음":"조치됨"):"\n정상 감시 · 고장 진단/복귀 시험 대상 없음");
            bool sensor=c.Kind==FactoryProcessController.TrainingIncidentKind.PhotoeyeObstructed,servo=c.Kind==FactoryProcessController.TrainingIncidentKind.ServoTemperature;
            string[] names=sensor?new[]{"렌즈 오염도","수신 신호","광축 위치"}:servo?new[]{"서보 온도","냉각 팬"}:new[]{"구동 차단","가이드 개방","걸림 감지"};
            string[] limits=sensor?new[]{"세척 후 2%","복귀 기준 ≥ 80%","기준 위치 70%"}:servo?new[]{"복귀 기준 ≤ 60°C","0 정지 / 1 가동"}:new[]{"0 허용 / 1 차단","0 닫힘 / 1 열림","0 확보 / 1 걸림"};
            var values=ConditionValues(c);
            for(int i=0;i<3;i++)
            {
                bool visible=i<values.Length;conditionCards[i].style.display=visible?DisplayStyle.Flex:DisplayStyle.None;conditionLegend[i].style.display=visible?DisplayStyle.Flex:DisplayStyle.None;
                if(!visible)continue;
                conditionNames[i].text=names[i];conditionLimits[i].text=limits[i];conditionLegend[i].text="● "+names[i];
                conditionValues[i].text=values[i].ToString(servo && i==0?"F1":"F0")+(sensor?"%":servo && i==0?"°C":"");
                conditionGauges[i].value=values[i]/ConditionMaximum(c.Kind,i)*100;conditionGauges[i].title="";
                bool abnormal=sensor?i==1 && values[i]<80:servo?i==0 && values[i]>60:i==2 && c.JamPresent;
                conditionValues[i].EnableInClassList("status-fault",abnormal);
            }
            conditionAxis.text=sensor?"세로축 0–100% · 점선 기준: 수신 80%":
                servo?"온도 0–120°C / 팬 0·1 · 점선 기준: 60°C":"세로축 0·1 · 상태 변화는 계단선으로 표시";
            conditionPlot.MarkDirtyRepaint();
        }
        private void DrawConditionPlot(MeshGenerationContext context)
        {
            var rect=conditionPlot.contentRect;if(rect.width<1 || rect.height<1)return;
            var painter=context.painter2D;float left=6,right=rect.width-6,top=6,bottom=rect.height-6;
            painter.lineWidth=1;painter.strokeColor=new Color(.2f,.29f,.38f);
            for(int n=0;n<3;n++){float y=Mathf.Lerp(bottom,top,n*.5f);painter.BeginPath();painter.MoveTo(new Vector2(left,y));painter.LineTo(new Vector2(right,y));painter.Stroke();}
            bool sensor=displayedCondition.Kind==FactoryProcessController.TrainingIncidentKind.PhotoeyeObstructed;
            bool servo=displayedCondition.Kind==FactoryProcessController.TrainingIncidentKind.ServoTemperature;
            if(sensor || servo)
            {
                float y=Mathf.Lerp(bottom,top,sensor?.8f:.5f);painter.strokeColor=new Color(.7f,.76f,.8f);
                for(float x=left;x<right;x+=10){painter.BeginPath();painter.MoveTo(new Vector2(x,y));painter.LineTo(new Vector2(Mathf.Min(x+5,right),y));painter.Stroke();}
            }
            if(selectedEquipment==null || !conditionHistory.TryGetValue(selectedEquipment,out var samples) || samples.Count==0)return;
            for(int series=0;series<samples[0].Values.Length;series++)
            {
                painter.lineWidth=2;painter.strokeColor=ConditionColors[series];painter.BeginPath();Vector2 previous=Vector2.zero;
                for(int n=0;n<samples.Count;n++)
                {
                    var sample=samples[n];var point=new Vector2(Mathf.Lerp(left,right,Mathf.Clamp01((sample.Time-(Time.unscaledTime-30))/30)),Mathf.Lerp(bottom,top,Mathf.Clamp01(sample.Values[series]/ConditionMaximum(displayedCondition.Kind,series))));
                    if(n==0)painter.MoveTo(point);
                    else {if(!sensor && (!servo || series==1))painter.LineTo(new Vector2(point.x,previous.y));painter.LineTo(point);}previous=point;
                }
                if(samples.Count==1)painter.LineTo(previous+Vector2.left*2);painter.Stroke();
            }
        }
    }
}
