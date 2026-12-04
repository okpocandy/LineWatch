using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LineWatch;
using Newtonsoft.Json;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UIElements;

public static class VerifyFactoryDashboard
{
    public static object Overflow()
    {
        var root=Controller().GetComponent<UIDocument>().rootVisualElement;var panel=root.Q<ScrollView>("factory-alarms");
        return new {panel=panel.worldBound.ToString(),viewport=panel.contentViewport.worldBound.ToString(),content=panel.contentContainer.worldBound.ToString(),
            horizontal=panel.horizontalScroller.resolvedStyle.display.ToString(),children=panel.contentContainer.Children().Select(e=>new{name=e.name,classes=string.Join(" ",e.GetClasses()),bounds=e.worldBound.ToString()}).ToArray(),
            remedy=root.Q<TextField>("training-reason").worldBound.ToString(),recovery=root.Q<TextField>("recovery-reason").worldBound.ToString()};
    }
    public static object Prepare()
    {
        var scene=UnityEngine.SceneManagement.SceneManager.GetActiveScene();Require(!EditorApplication.isPlaying && !scene.isDirty && scene.path=="Assets/01.Scenes/LineWatch.unity","Clean main scene required.");
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var l=c.GetComponent<FactoryProcessLayout>();var f=new SerializedObject(c);
        Require(f.FindProperty("runOnPlay").boolValue && f.FindProperty("batchMode").boolValue && l.InitialStock.Count==9 && c.GetComponent<FactoryMaterialDemo>().enabled,"Defaults required.");
        f.FindProperty("runOnPlay").boolValue=false;f.ApplyModifiedPropertiesWithoutUndo();var fields=new SerializedObject(l);fields.FindProperty("initialStock").arraySize=3;fields.ApplyModifiedPropertiesWithoutUndo();return new {prepared=true,stock=3};
    }
    public static async Task<object> Normal()
    {
        var c=Controller();Require(EditorApplication.isPlaying && !c.Started,"Fresh Play required.");Require(c.TryExecute(CellRunCommand.Start,out var error),error);
        await Until(()=>c.RobotStep==4 && c.RobotHeldProductId("S01")!=null);Require(c.TryExecute(CellRunCommand.Pause,out error),error);await Task.Delay(250);
        return Layout();
    }
    public static async Task<object> Fault()
    {
        var c=Controller();Require(c.TryExecute(CellRunCommand.Resume,out var error),error);
        Require(c.TryTriggerTrainingIncident(FactoryProcessController.TrainingIncidentKind.ServoTemperature,"F01",out error),error);await Task.Delay(250);
        var root=c.GetComponent<UIDocument>().rootVisualElement;
        Require(root.Q<Label>("alarm-title").text=="로봇 서보 온도 점검" && root.Q<Label>("equipment-F01").ClassListContains("status-fault") && root.Q<Label>("equipment-S01").ClassListContains("status-wait"),"Fault target/interlock display invalid.");
        Require(root.Q<Button>("apply-training-remedy")!=null && root.Q<Button>("acknowledge-material-fault")!=null && root.Q<TextField>("recovery-reason")!=null,"Recovery controls missing.");return Layout();
    }
    public static object Layout()
    {
        var c=Controller();var root=c.GetComponent<UIDocument>().rootVisualElement;var r=root.worldBound;
        var left=root.Q("factory-equipment").worldBound;var right=root.Q("factory-alarms").worldBound;var viewport=root.Q("world-viewport").worldBound;var products=root.Q("product-trace").worldBound;
        Require(left.width>0 && right.width>0 && viewport.width>0 && viewport.height>0 && products.height>0,"Panels have no layout.");
        Require(left.xMax<=viewport.x && viewport.xMax<=right.x && viewport.yMax<=products.y && left.y>=r.y && products.yMax<=r.yMax && right.xMax<=r.xMax,"Main panels overlap or leave screen.");
        Require(root.Query<Label>(className:"factory-metric-value").ToList().Count==4 && root.Query<VisualElement>(className:"factory-product-row").ToList().Count==3,"Four KPIs/three product rows missing.");
        foreach(var id in new[]{"S01","F01","S02","S03","S04"})Require(root.Q<Label>("equipment-"+id)!=null,"Robot row missing.");
        foreach(var command in new[]{"Start","Pause","Resume","Stop"})Require(root.Q<Button>("run-"+command)!=null,"Run control missing.");
        foreach(var d in new[]{"A","B","C"})Require(root.Q<Button>("refill-"+d)!=null && root.Q<Button>("ship-"+d)!=null,"Logistics control missing.");
        var expected=new Rect((viewport.x-r.x)/r.width,(r.yMax-viewport.yMax)/r.height,viewport.width/r.width,viewport.height/r.height);var actual=Camera.main.rect;
        Require(Math.Abs(expected.x-actual.x)<.0001f && Math.Abs(expected.y-actual.y)<.0001f && Math.Abs(expected.width-actual.width)<.0001f && Math.Abs(expected.height-actual.height)<.0001f,"Camera does not match central viewport.");
        return new {state=c.State.ToString(),screen=new[]{Screen.width,Screen.height},root=new[]{r.width,r.height},viewport=new[]{viewport.x,viewport.y,viewport.width,viewport.height},panelBoundsPassed=true,kpis=4,robots=5,productRows=3};
    }
    public static async Task<object> Finish()
    {
        var c=Controller();var t=c.GetComponent<CellProductTracker>();Require(c.TryApplyTrainingRemedy(c.CurrentTraining.Number,"가상 냉각/서보 확인",out var error),error);
        Require(c.TryAcknowledgeFault("원인 조치와 원래 보유/상품 확인",out error),error);Require(c.State==CellRunState.Paused,"Separate resume required.");Require(c.TryExecute(CellRunCommand.Resume,out error),error);await Until(()=>c.Completed);await Task.Delay(200);
        var root=c.GetComponent<UIDocument>().rootVisualElement;
        Require(t.Count==3 && t.FactoryCompletedCount==3 && t.FactoryUncertainCount==0 && t.FactoryResidentCount==0 && root.Q<Label>("metric-0").text=="003","Completion/KPI failed.");
        var hud=c.GetComponent<FactoryPreparationHud>();hud.enabled=false;Require(Camera.main.rect==new Rect(0,0,1,1) && Camera.main.orthographicSize==4.65f,"HUD disable did not restore camera.");hud.enabled=true;await Task.Delay(200);Layout();
        var report=new {passed=true,registered=3,completed=3,resident=0,uncertain=0,kpis=4,robots=5,productRows=3,normalAndFaultLayoutRead=true,cameraViewportMatched=true,cameraRestoredOnHudDisable=true,
            existingOperationControlsKept=true,domainRecoveryFlowPassed=true,uiInputInjected=false,allAspectRatiosTested=false};
        Directory.CreateDirectory("Logs/SingleProcess");File.WriteAllText("Logs/SingleProcess/dashboard-verification.json",JsonConvert.SerializeObject(report,Formatting.Indented));return report;
    }
    public static object Restore()
    {
        Require(!EditorApplication.isPlaying,"Stop Play first.");EditorSceneManager.OpenScene("Assets/01.Scenes/LineWatch.unity",OpenSceneMode.Single);var c=Controller();var f=new SerializedObject(c);
        Require(f.FindProperty("runOnPlay").boolValue && f.FindProperty("batchMode").boolValue && f.FindProperty("trainingEnabled").boolValue && c.GetComponent<FactoryMaterialDemo>().enabled && c.GetComponent<FactoryProcessLayout>().InitialStock.Count==9,"Defaults not restored.");return new {restored=true};
    }
    private static FactoryProcessController Controller()=>UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();
    private static async Task Until(Func<bool> condition){var start=DateTime.UtcNow;while(!condition()){var c=Controller();Require(!c.IsFaulted,c.LastError);Require((DateTime.UtcNow-start).TotalSeconds<110,"Dashboard flow timeout.");await Task.Delay(1);}}
    private static void Require(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
}
