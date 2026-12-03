using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using LineWatch;
using Newtonsoft.Json;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UIElements;

public static class VerifyFactoryMultiRecovery
{
    public static object Prepare()
    {
        var scene=UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        Require(!EditorApplication.isPlaying && scene.path=="Assets/01.Scenes/LineWatch.unity" && !scene.isDirty,"Use clean main scene in Edit Mode.");
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var l=c.GetComponent<FactoryProcessLayout>();var fields=new SerializedObject(c);
        Require(fields.FindProperty("runOnPlay").boolValue && fields.FindProperty("batchMode").boolValue && l.InitialStock.Count==9 && c.GetComponent<FactoryMaterialDemo>().enabled,"Preserve authored finite demo defaults.");
        fields.FindProperty("runOnPlay").boolValue=false;fields.ApplyModifiedPropertiesWithoutUndo();
        var stock=l.InitialStock.Take(4).ToArray();var layout=new SerializedObject(l);var array=layout.FindProperty("initialStock");array.arraySize=stock.Length;
        for(int i=0;i<stock.Length;i++)array.GetArrayElementAtIndex(i).objectReferenceValue=stock[i];layout.ApplyModifiedPropertiesWithoutUndo();
        return new {prepared=true,registeredOnStart=4,sceneSaved=false};
    }
    public static object Restore()
    {
        Require(!EditorApplication.isPlaying,"Stop fixture Play Mode first.");
        EditorSceneManager.OpenScene("Assets/01.Scenes/LineWatch.unity",OpenSceneMode.Single);
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var fields=new SerializedObject(c);
        Require(fields.FindProperty("runOnPlay").boolValue && fields.FindProperty("batchMode").boolValue && c.GetComponent<FactoryMaterialDemo>().enabled && c.GetComponent<FactoryProcessLayout>().InitialStock.Count==9,"Demo defaults not restored.");
        return new {restored=true,runOnPlay=true,batchMode=true,materialDemo=true,initialStock=9};
    }
    public static async Task<object> Run()
    {
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused && Time.timeScale==1,"Use fresh normal-clock four-product fixture.");
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var t=c.GetComponent<CellProductTracker>();var l=c.GetComponent<FactoryProcessLayout>();
        var grippers=new[]{l.SupplyRobot.GetComponent<RobotGripper>(),l.Classifier.GetComponent<RobotGripper>()}.Concat(l.Branches.Select(b=>b.Robot.GetComponent<RobotGripper>())).ToArray();
        var root=c.GetComponent<UIDocument>().rootVisualElement;
        Require(!c.Started && c.IsBatch && t.Count==0 && l.InitialStock.Count==4,"Use untouched four-product fixture.");
        Require(c.TryExecute(CellRunCommand.Start,out var error),error);
        Require(c.GetComponent<FactoryMaterialDemo>().ManualControl,"Explicit start did not cancel automatic logistics demo.");
        var ids=t.Snapshot().Select(r=>r.Id).ToArray();Require(ids.Length==4,"Wrong finite stock count.");
        await Until(()=>ReadJobs(c).Count(j=>j.Step>=3 && j.Step<=6)>=2,50);
        await Fault();var first=ReadJobs(c);
        Require(first.Length>=2 && grippers.Count(g=>g.HeldItem!=null)>=2,"Need multiple original holders.");
        Require(c.CanAcknowledgeFault(out error),error);
        string frozen=Snapshot();var oldRecovery=c.LastRecoveryUtc;var last=first.Last();
        var branch=l.GetBranch(last.Item.GetComponent<FactoryProduct>().Kind);var target=last.Role==FactoryProcessController.ProcessPhase.Packing?t.FactoryStorageSlot(last.Item.ProductId):branch.SortDrop;
        var targetPosition=target.position;target.position+=Vector3.right*.04f;
        try
        {
            Require(!c.TryAcknowledgeFault("later job target changed",out error) && error.Contains(last.Gripper.name) && c.IsFaulted &&
                c.LastRecoveryUtc==oldRecovery && Snapshot()==frozen,"Later-job rejection changed earlier work, cleared fault or lost ownership.");
        }
        finally{target.position=targetPosition;}
        Require(c.IsFaulted && c.CanAcknowledgeFault(out error),error??"Target restoration auto-cleared fault.");
        Require(!c.TryAcknowledgeFault(" ",out _) && !c.TryAcknowledgeMaterialFault("wrong API",out _),"Reason/material-only contract bypassed.");
        await AcknowledgeAndPreserve("복수 보유 로봇별 원래 상품·목표·예약·남은 경로 확인",frozen);
        Require(c.TryExecute(CellRunCommand.Resume,out error),error);
        await Until(()=>{var jobs=ReadJobs(c);return jobs.Length>=2 && jobs.Any(j=>j.Role==FactoryProcessController.ProcessPhase.Packing && j.Step>=7);},60);
        await Fault();var second=ReadJobs(c);var terminal=second.First(j=>j.Role==FactoryProcessController.ProcessPhase.Packing && j.Step>=7);
        Require(t.FactoryCompletedCount>=1 && terminal.Item.Owner==null && !Travel(terminal.Item.ProductId).released,"Final release was not counted/locked before retreat recovery.");
        int completed=t.FactoryCompletedCount;frozen=Snapshot();
        await AcknowledgeAndPreserve("후단 완료1회와 나머지 로봇 작업·FIFO·슬롯·이송 잠금 확인",frozen);
        Require(t.FactoryCompletedCount==completed,"Multi-job acknowledgement recounted terminal completion.");
        Require(c.TryExecute(CellRunCommand.Resume,out error),error);await Until(()=>c.Completed,70);
        Require(t.Count==4 && t.FactoryCompletedCount==4 && t.FactoryResidentCount==0 && t.FactoryUncertainCount==0 && c.ActiveJobCount==0 &&
            t.FactoryMainCount==0 && Enum.GetValues(typeof(ProductDestination)).Cast<ProductDestination>().All(d=>t.FactoryBranchSnapshot(d).Length==0),"Multi-job recovery did not drain the finite run exactly once.");
        var slots=ids.Select(t.FactoryStorageSlot).ToArray();Require(slots.All(s=>s!=null) && slots.Distinct().Count()==4,"Final slot reservations changed or overlapped.");
        foreach(var id in ids)
        {
            Require(t.TryGetItem(id,out var item),"Original missing.");Require(t.TryGet(id,out var record),"Record missing.");var slot=t.FactoryStorageSlot(id);var b=l.GetBranch(item.GetComponent<FactoryProduct>().Kind);
            var packing=record.Destination==ProductDestination.A?ProductLocation.PackingA:record.Destination==ProductDestination.B?ProductLocation.PackingB:ProductLocation.PackingC;
            var output=record.Destination==ProductDestination.A?ProductLocation.OutputA:record.Destination==ProductDestination.B?ProductLocation.OutputB:ProductLocation.OutputC;
            Require(record.Location==output && item.Owner==null && b.StorageSlots.Contains(slot) && Vector3.Distance(item.Body.position,slot.position)<=RobotGripper.PositionToleranceMetres &&
                t.FactoryTransfers.Count(r=>r.Id==id && r.Location==packing)==1 && t.FactoryTransfers.Count(r=>r.Id==id && r.Location==output)==1 && !Travel(id).released,"Duplicated completion, released terminal travel/slot or missed actual storage.");
        }
        Require(t.FactoryTransfers.Where(r=>r.Location==ProductLocation.Input).Select(r=>r.Id).SequenceEqual(ids) &&
            t.FactoryTransfers.Where(r=>r.Location==ProductLocation.Fanuc).Select(r=>r.Id).SequenceEqual(ids),"Recovery changed supply/classifier FIFO order.");
        var report=new {passed=true,registered=4,completed=4,resident=0,uncertain=0,ids,
            simultaneousHolding=first.Select(j=>new {robot=j.Gripper.name,id=j.Item.ProductId,j.Step}).ToArray(),
            terminalWithOtherJobs=second.Select(j=>new {robot=j.Gripper.name,id=j.Item.ProductId,j.Step}).ToArray(),
            laterJobTargetRejected=true,rejectionPreservedAllWork=true,allStagesJointsBodiesOwnersFifosReservationsAndTravelPreserved=true,
            completionOncePerProduct=true,terminalTravelNotReleased=true,slotsRetained=slots.Select(s=>s.name).ToArray(),
            directUiCheck="skipped by user",uiStateRead=true,uiCallbacksInvoked=false,inputInjected=false,buttonClicked=false};
        Directory.CreateDirectory("Logs/SingleProcess");File.WriteAllText("Logs/SingleProcess/multi-recovery-verification.json",JsonConvert.SerializeObject(report,Formatting.Indented));return report;

        async Task Fault()
        {
            c.enabled=false;await Task.Delay(90);c.enabled=true;await Task.Delay(160);
            Require(c.IsFaulted && grippers.All(g=>g.IsStopped),"Manager reactivation cleared fault or resumed robot.");
        }
        async Task AcknowledgeAndPreserve(string reason,string before)
        {
            Require(c.TryAcknowledgeFault(reason,out var message),message);await Task.Delay(200);
            Require(c.State==CellRunState.Paused && !t.IsFaulted && Snapshot()==before,"Acknowledgement changed retained work/product/FIFO/slot/travel or auto-resumed.");
            Require(root.Q<Label>("recovery-status").text.Contains("명시 해제 완료") && root.Q<Button>("run-Resume").enabledInHierarchy,"Recovery UI did not reflect Paused acknowledgement.");
        }
        string Snapshot()=>JsonConvert.SerializeObject(new {
            jobs=ReadJobs(c).Select(j=>new {identity=j.Job.GetHashCode(),j.Step,j.Role,gripper=j.Gripper.GetInstanceID(),id=j.Item.ProductId}),
            robots=grippers.Select(g=>new {identity=g.GetInstanceID(),held=g.HeldItem?.ProductId,g.IsStopped,joints=Joints(g)}),
            products=t.Snapshot().Select(r=>{t.TryGetItem(r.Id,out var item);return new {r.Id,r.Location,body=item.Body.GetInstanceID(),owner=item.Owner?.GetInstanceID(),pose=Pose(item.Body.position,item.Body.rotation),slot=t.FactoryStorageSlot(r.Id)?.GetInstanceID(),travel=Travel(r.Id)};}),
            waiting=t.WaitingSnapshot(),main=t.FactoryMainSnapshot(),branches=Enum.GetValues(typeof(ProductDestination)).Cast<ProductDestination>().Select(t.FactoryBranchSnapshot),
            receipts=t.FactoryTransfers.Select(r=>new {r.Id,r.Location,r.RobotId}),t.FactoryCompletedCount,t.FactoryResidentCount,t.FactoryUncertainCount});
        (bool released,float distance,bool shipped) Travel(string id)
        {
            var runs=(IDictionary)typeof(CellProductTracker).GetField("factoryRuns",BindingFlags.Instance|BindingFlags.NonPublic).GetValue(t);var run=runs[id];var type=run.GetType();
            return ((bool)type.GetField("Released").GetValue(run),(float)type.GetField("Distance").GetValue(run),(bool)type.GetField("Shipped").GetValue(run));
        }
        async Task Until(Func<bool> condition,int seconds)
        {
            var start=DateTime.UtcNow;
            while(!condition())
            {Require(!c.IsFaulted && !t.IsFaulted,c.LastError??t.FaultReason);Require(!c.Completed && (DateTime.UtcNow-start).TotalSeconds<seconds,"Checkpoint not reached: "+JsonConvert.SerializeObject(ReadJobs(c).Select(j=>new {j.Role,j.Step})));await Task.Delay(1);}
        }
    }
    private sealed class JobState
    {
        public object Job;public RobotGripper Gripper;public GrippableItem Item;public int Step;public FactoryProcessController.ProcessPhase Role;
        public JobState(object job)
        {
            Job=job;var type=job.GetType();Gripper=(RobotGripper)type.GetProperty("Gripper").GetValue(job);Item=(GrippableItem)type.GetProperty("Item").GetValue(job);
            Step=(int)type.GetProperty("Step").GetValue(job);Role=(FactoryProcessController.ProcessPhase)type.GetProperty("Role").GetValue(job);
        }
    }
    private static JobState[] ReadJobs(FactoryProcessController c)
    {
        var type=c.GetType();var flags=BindingFlags.Instance|BindingFlags.NonPublic;
        return new[]{type.GetField("supply",flags).GetValue(c),type.GetField("sorter",flags).GetValue(c)}
            .Concat(((Array)type.GetField("packers",flags).GetValue(c)).Cast<object>()).Where(j=>j!=null).Select(j=>new JobState(j)).ToArray();
    }
    private static float[] Joints(RobotGripper g)=>g.Fanuc!=null?g.Fanuc.Joints.Select(j=>j.CurrentPosition).ToArray():new[]{g.Scara.Axis1.CurrentPosition,g.Scara.Axis2.CurrentPosition,g.Scara.Axis3.CurrentPosition,g.Scara.Axis4.CurrentPosition};
    private static float[] Pose(Vector3 p,Quaternion r)=>new[]{p.x,p.y,p.z,r.x,r.y,r.z,r.w};
    private static void Require(bool value,string reason){if(!value)throw new InvalidOperationException(reason);}
}
