using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using LineWatch;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UIElements;

public static class VerifyFactoryServer
{
    public static object Prepare()
    {
        var scene=UnityEngine.SceneManagement.SceneManager.GetActiveScene();Require(!EditorApplication.isPlaying && !scene.isDirty && scene.path=="Assets/01.Scenes/LineWatch.unity","Clean main scene required.");
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var l=c.GetComponent<FactoryProcessLayout>();var fields=new SerializedObject(c);var p=c.GetComponent<CellStatePublisher>();
        Require(fields.FindProperty("runOnPlay").boolValue && fields.FindProperty("batchMode").boolValue && l.InitialStock.Count==9 && c.GetComponent<FactoryMaterialDemo>().enabled && p!=null && c.GetComponent<CellCommandClient>()!=null && c.GetComponent<CellRunController>()==null,"Defaults/new process components required.");
        fields.FindProperty("runOnPlay").boolValue=false;fields.ApplyModifiedPropertiesWithoutUndo();var layout=new SerializedObject(l);layout.FindProperty("initialStock").arraySize=3;layout.ApplyModifiedPropertiesWithoutUndo();
        var publisher=new SerializedObject(p);publisher.FindProperty("serverUrl").stringValue="http://127.0.0.1:5198";publisher.ApplyModifiedPropertiesWithoutUndo();return new {prepared=true,stock=3};
    }
    public static object Restore()
    {
        Require(!EditorApplication.isPlaying,"Stop Play first.");EditorSceneManager.OpenScene("Assets/01.Scenes/LineWatch.unity",OpenSceneMode.Single);
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var f=new SerializedObject(c);var p=c.GetComponent<CellStatePublisher>();
        Require(f.FindProperty("runOnPlay").boolValue && f.FindProperty("batchMode").boolValue && f.FindProperty("trainingEnabled").boolValue && c.GetComponent<FactoryMaterialDemo>().enabled &&
            c.GetComponent<FactoryProcessLayout>().InitialStock.Count==9 && p.ServerUrl=="http://127.0.0.1:5080" && p.CellId=="LineWatchFactory" && c.GetComponent<CellCommandClient>()!=null && c.GetComponent<CellRunController>()==null,"Defaults not restored.");return new {restored=true};
    }
    public static async Task<object> Run()
    {
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var t=c.GetComponent<CellProductTracker>();var p=c.GetComponent<CellStatePublisher>();var client=c.GetComponent<CellCommandClient>();
        string url=p.ServerUrl+"/api/cells/"+p.CellId;var receipts=new List<JToken>();
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused && Time.timeScale==1 && !c.Started && t.Count==0,"Fresh fixture required.");
        await Until(()=>p.CommandsReady && p.SuccessfulPosts>=2,()=>"Publisher not ready: "+p.LastError);
        var initial=await Http("GET",url+"/state");Require((string)initial["snapshot"]["factory"]["model"]=="SingleProcessV1" && ((JArray)initial["snapshot"]["robots"]).Count==5,"Five-robot state missing.");
        var robots=(JArray)initial["snapshot"]["robots"];
        Require(robots.Sum(r=>((JArray)r["kinematics"]["joints"]).Count)==22 && robots.All(r=>r["kinematics"]["error"].Type==JTokenType.Null),"Existing joint/TCP diagnostics not received.");
        await Command("Start");string id=t.Snapshot().First().Id;
        await Until(()=>c.RobotStep==4 && c.RobotHeldProductId("S01")==id,()=>"Actual S01 hold not reached.");Require(c.TryExecute(CellRunCommand.Pause,out var error),error);
        var held=await State(s=>(string)s["state"]=="Paused" && (string)s["robots"].First(r=>(string)r["id"]=="S01")["heldProductId"]==id);
        Require((string)held["products"]["scaraProductId"]==id && ((JArray)held["factory"]["currentProductIds"]).Count==3,"Actual held ID/logical source/current scenario not received.");
        await Command("Resume");await Command("Pause");Require(c.State==CellRunState.Paused,"Remote pause did not preserve state.");
        var frozen=t.Snapshot().ToArray();double clock=c.TotalRunningSeconds;await Task.Delay(180);Require(t.Snapshot().SequenceEqual(frozen) && c.TotalRunningSeconds==clock,"Remote pause advanced products/time.");
        await Command("Stop");Require(c.State==CellRunState.Stopped,"Remote stop failed.");await Command("Start");Require(t.Count==3,"Remote restart re-registered products.");
        Require(c.TryTriggerTrainingIncident(FactoryProcessController.TrainingIncidentKind.ServoTemperature,"S03",out error),error);
        var fault=await State(s=>(string)s["state"]=="Faulted" && ((JArray)s["factory"]["trainingHistory"]).Count==1);
        Require((bool)fault["factory"]["alarms"][0]["isTraining"] && (bool)fault["factory"]["trainingHistory"][0]["causePresent"] &&
            (string)fault["factory"]["trainingHistory"][0]["equipmentId"]=="S03","Training/alarm telemetry missing.");
        var faultRecords=t.Snapshot().ToArray();await Command("Resume",false);Require(c.IsFaulted && t.Snapshot().SequenceEqual(faultRecords),"Remote request bypassed fault or changed products.");
        Require(c.TryApplyTrainingRemedy(c.CurrentTraining.Number,"가상 S03 냉각·서보 점검",out error),error);Require(c.TryAcknowledgeFault("원인 조치와 모든 원본/작업 확인",out error),error);
        Require(c.State==CellRunState.Paused,"Local acknowledgement auto-resumed.");await Command("Resume");await Until(()=>c.Completed,()=>c.LastError??t.FaultReason??"Production did not complete.",110);
        var final=await State(s=>(int)s["factory"]["completedCount"]==3 && (string)s["state"]=="Stopped");
        Require(((JArray)final["products"]["records"]).Select(r=>(string)r["destination"]).ToHashSet().SetEquals(new[]{"A","B","C"}) &&
            ((JArray)final["factory"]["mainIds"]).Count==0 && ((JArray)final["factory"]["branches"]).All(b=>((JArray)b["queueIds"]).Count==0) &&
            ((JArray)final["factory"]["storageSlots"]).Count==3 && ((JArray)final["factory"]["uncertainIds"]).Count==0 && (int)final["factory"]["lostCount"]==0 &&
            final["factory"]["trainingHistory"][0]["resolvedUtc"].Type!=JTokenType.Null && final["factory"]["alarms"][0]["acknowledgedUtc"].Type!=JTokenType.Null,"Final three-kind FIFO/slot/history state invalid.");
        await Task.Delay(200);Require(c.GetComponent<UIDocument>().rootVisualElement.Q<Label>("connection-status").text.Contains("ONLINE") && p.CommandsReady &&
            p.FailedPosts==0 && client.ExecutionAttempts==7 && client.ReportedResults==7 && t.FactoryCompletedCount==3 && t.FactoryResidentCount==0 && t.FactoryUncertainCount==0,"Connection/command/conservation checks failed.");
        var report=new {passed=true,robots=5,scara=4,fanuc=1,joints=22,kinds=new[]{"A","B","C"},registered=3,completed=3,resident=0,uncertain=0,slots=3,
            remoteAttempts=client.ExecutionAttempts,remoteReports=client.ReportedResults,successfulCommands=6,rejectedFaultedResume=1,commands=receipts,
            actualHeldIdReceived=id,trainingAndAlarmHistoryReceived=true,newProcessControllerOnly=true,failedStatePosts=p.FailedPosts,successfulStatePosts=p.SuccessfulPosts,
            normalIntegratedFlowOnly=true,reconnectMatrixRun=false,legacyRegressionRun=false,uiStateReadOnly=true,uiInputInjected=false};
        Directory.CreateDirectory("Logs/SingleProcess");File.WriteAllText("Logs/SingleProcess/server-verification.json",JsonConvert.SerializeObject(report,Formatting.Indented));
        File.WriteAllText("Logs/SingleProcess/server-final-state.json",final.ToString(Formatting.Indented));return report;

        async Task Command(string action,bool succeeds=true)
        {
            var context=await Http("GET",url+"/state");var command=Guid.NewGuid();await Http("POST",url+"/commands",new JObject{["commandId"]=command.ToString("D"),["action"]=action,["serverInstanceId"]=context["serverInstanceId"],["sessionId"]=context["snapshot"]["sessionId"]});
            var start=DateTime.UtcNow;JToken result;
            do{result=await Http("GET",url+"/commands/"+command.ToString("D"));if((string)result["status"]!="Pending")break;Require((DateTime.UtcNow-start).TotalSeconds<8,"Command result timed out: "+action);await Task.Delay(30);}while(true);
            Require((string)result["status"]==(succeeds?"Succeeded":"Rejected"),action+" outcome: "+result["resultReason"]);receipts.Add(new JObject{["action"]=action,["commandId"]=command.ToString("D"),["status"]=result["status"],["reason"]=result["resultReason"]});
        }
        async Task<JToken> State(Func<JToken,bool> match)
        {var start=DateTime.UtcNow;while(true){var received=await Http("GET",url+"/state");var snapshot=received["snapshot"];if(match(snapshot))return snapshot;Require((DateTime.UtcNow-start).TotalSeconds<8,"State receipt timeout: "+p.LastError);await Task.Delay(30);}}
    }
    private static async Task<JToken> Http(string method,string url,JObject json=null)
    {
        using(var request=new UnityWebRequest(url,method))
        {
            request.downloadHandler=new DownloadHandlerBuffer();request.timeout=3;
            if(json!=null){request.uploadHandler=new UploadHandlerRaw(Encoding.UTF8.GetBytes(json.ToString(Formatting.None)));request.SetRequestHeader("Content-Type","application/json");}
            var operation=request.SendWebRequest();await Until(()=>operation.isDone,()=>"HTTP timed out.");
            Require(request.result==UnityWebRequest.Result.Success,request.responseCode+" "+request.error+" "+request.downloadHandler.text);return JToken.Parse(request.downloadHandler.text);
        }
    }
    private static async Task Until(Func<bool> condition,Func<string> error,double timeout=10)
    {var start=DateTime.UtcNow;while(!condition()){Require((DateTime.UtcNow-start).TotalSeconds<timeout,error());await Task.Delay(1);}}
    private static void Require(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
}
