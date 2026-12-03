using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using LineWatch;
using Newtonsoft.Json;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class VerifyFactoryPackingHeldLoss
{
    public static object Prepare()
    {
        var scene=UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        Require(!EditorApplication.isPlaying && scene.path=="Assets/01.Scenes/LineWatch.unity" && !scene.isDirty,"Use clean main scene.");
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var l=c.GetComponent<FactoryProcessLayout>();var fields=new SerializedObject(c);
        Require(fields.FindProperty("runOnPlay").boolValue && fields.FindProperty("batchMode").boolValue && l.InitialStock.Count==9 && c.GetComponent<FactoryMaterialDemo>().enabled,"Preserve defaults.");
        fields.FindProperty("runOnPlay").boolValue=false;fields.ApplyModifiedPropertiesWithoutUndo();
        var stock=l.InitialStock.Take(3).ToArray();var layout=new SerializedObject(l);var array=layout.FindProperty("initialStock");array.arraySize=3;
        for(int i=0;i<3;i++)array.GetArrayElementAtIndex(i).objectReferenceValue=stock[i];layout.ApplyModifiedPropertiesWithoutUndo();return new {prepared=true,stock=3};
    }
    public static object Restore()
    {
        Require(!EditorApplication.isPlaying,"Stop fixture first.");EditorSceneManager.OpenScene("Assets/01.Scenes/LineWatch.unity",OpenSceneMode.Single);
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var fields=new SerializedObject(c);
        Require(fields.FindProperty("runOnPlay").boolValue && fields.FindProperty("batchMode").boolValue && c.GetComponent<FactoryMaterialDemo>().enabled && c.GetComponent<FactoryProcessLayout>().InitialStock.Count==9,"Defaults not restored.");return new {restored=true};
    }
    public static async Task<object> Run()
    {
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var t=c.GetComponent<CellProductTracker>();var l=c.GetComponent<FactoryProcessLayout>();var robot=l.GetBranch(FactoryProductKind.Carton).Robot;var g=robot.GetComponent<RobotGripper>();
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused && Time.timeScale==1 && !c.Started && t.Count==0,"Fresh fixture required.");
        Require(c.TryExecute(CellRunCommand.Start,out var error),error);string id=t.Snapshot().First().Id;
        object Job()=>((Array)c.GetType().GetField("packers",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(c)).GetValue(0);
        int Step()=>(int)Job().GetType().GetProperty("Step").GetValue(Job());
        float[] Joints()=>new[]{robot.Axis1.CurrentPosition,robot.Axis2.CurrentPosition,robot.Axis3.CurrentPosition,robot.Axis4.CurrentPosition};
        await Until(()=>t.TryGet(id,out var r) && r.Location==ProductLocation.PackingA && Job()!=null && Step()==4);
        Require(c.TryExecute(CellRunCommand.Pause,out error),error);Require(t.TryGetItem(id,out var item),"Original missing.");Require(t.TryGet(id,out var selected),"Record missing.");
        Require(item.Owner==g && ReferenceEquals(g.HeldItem,item),"Original not actually held.");var slot=t.FactoryStorageSlot(id);var joints=Joints();int receipts=t.FactoryTransfers.Count,jobs=c.ActiveJobCount;
        UnityEngine.Object.Destroy(item.gameObject);await Task.Delay(180);
        Require(item==null && ReferenceEquals(g.HeldItem,null) && c.IsFaulted && t.FactoryUncertainCount==1,"Deletion did not clear actual grip/fault.");
        Require(t.TryConfirmDestroyedLoss(selected,"후단 보유 원본 삭제·빈 집게·미완료·예약 확인",out error),error);
        Require(c.IsFaulted && t.IsFaulted && Job()==null && c.ActiveJobCount==jobs-1 && t.FactoryStorageSlot(id)==null && t.FactoryLostCount==1 && t.FactoryUncertainCount==0 &&
            t.FactoryTransfers.Count==receipts && Joints().SequenceEqual(joints) && c.FactoryJobTerminations.Single().ProductId==id && c.FactoryJobTerminations[0].Step==4,"Loss changed joints/receipts or did not clear only packing job/slot.");
        Require(c.TryAcknowledgeFault("후단 삭제 손실/작업 종료와 남은 실물 확인",out error),error);Require(c.State==CellRunState.Paused,"Acknowledgement auto-resumed.");
        Require(c.TryExecute(CellRunCommand.Resume,out error),error);await Until(()=>c.Completed);
        Require(t.Count==3 && t.FactoryCompletedCount==2 && t.FactoryLostCount==1 && t.FactoryResidentCount==0 && t.FactoryUncertainCount==0 && c.ActiveJobCount==0 &&
            t.FactoryMainCount==0 && Enum.GetValues(typeof(ProductDestination)).Cast<ProductDestination>().All(d=>t.FactoryBranchSnapshot(d).Length==0) &&
            t.TryGet(id,out var lost) && lost.LostFrom==ProductLocation.PackingA && !t.FactoryTransfers.Any(r=>r.Id==id && r.Location==ProductLocation.OutputA) && c.FactoryJobTerminations.Count==1,"Final conservation/history failed.");
        foreach(var r in t.Snapshot().Where(r=>r.Id!=id))
        {Require(t.TryGetItem(r.Id,out var body),"Survivor missing.");var reserved=t.FactoryStorageSlot(r.Id);Require(reserved!=null && body.Owner==null && Vector3.Distance(body.Body.position,reserved.position)<=RobotGripper.PositionToleranceMetres && t.FactoryTransfers.Count(e=>e.Id==r.Id && e.Location==r.Location)==1,"Survivor not completed once at original slot.");}
        var report=new {passed=true,registered=3,completed=2,confirmedLost=1,resident=0,uncertain=0,id,step=4,returnedSlot=slot.name,terminationCount=1,normalFlowOnly=true,negativeScenariosRun=false,branchRecoveryTested="A/S02",branchesBCNotIndividuallyFaulted=true,uiInputInjected=false};
        Directory.CreateDirectory("Logs/SingleProcess");File.WriteAllText("Logs/SingleProcess/packing-held-loss-verification.json",JsonConvert.SerializeObject(report,Formatting.Indented));return report;
        async Task Until(Func<bool> condition)
        {var start=DateTime.UtcNow;while(!condition()){Require(!c.IsFaulted && !t.IsFaulted,c.LastError??t.FaultReason);Require((DateTime.UtcNow-start).TotalSeconds<80,"Normal flow timeout.");await Task.Delay(1);}}
    }
    private static void Require(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
}
