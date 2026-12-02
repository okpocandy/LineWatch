using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using LineWatch;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

public static class VerifySingleProcessPreparation
{
    public static object RecheckClassifierDrops()
    {
        var layout=UnityEngine.Object.FindFirstObjectByType<FactoryProcessLayout>();
        uint version=layout.Classifier.CommandVersion;
        string path="Logs/SingleProcess/preparation-verification.json";
        var report=Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(path));
        if(!File.Exists("Logs/SingleProcess/initial-drop-failures.json"))File.Copy(path,"Logs/SingleProcess/initial-drop-failures.json");
        var rows=(Newtonsoft.Json.Linq.JArray)report["rows"];
        foreach(var row in rows.Where(r=>r["target"].ToString().EndsWith("SortDrop")).ToArray())row.Remove();
        foreach(var branch in layout.Branches)
        {
            var item=layout.InitialStock.First(p=>p.Kind==branch.Kind);
            var pose=WorkPose(layout.Classifier.GetComponent<RobotGripper>(),item.Item,branch.SortDrop);
            for(int approach=0;approach<2;approach++)
            {
                bool ok=layout.Classifier.TryPreviewTcp(pose.position+Vector3.up*(approach*.05f),pose.rotation,FanucJointLab.IkSeedPolicy.CurrentThenFixed,out var preview,out var error);
                rows.Add(Newtonsoft.Json.Linq.JObject.FromObject(new {robot=layout.Classifier.name,target=branch.SortDrop.name,kind=branch.Kind.ToString(),approach=approach==1,reachable=ok,error,positionErrorMetres=preview.Result?.PositionErrorMetres}));
            }
        }
        Require(version==layout.Classifier.CommandVersion && !layout.Classifier.IsTcpMoving,"Read-only probes changed a command.");
        var failed=rows.Where(r=>!r["reachable"].ToObject<bool>()).ToArray();
        report["passed"]=failed.Length==0; report["failures"]=Newtonsoft.Json.Linq.JArray.FromObject(failed);
        report["recheckedTargetChecks"]=6;report["retainedEarlierChecks"]=rows.Count-6;
        File.WriteAllText(path,report.ToString(Formatting.Indented));
        return new {passed=failed.Length==0,readOnlyTargetChecks=rows.Count,rechecked=6,retainedEarlier=rows.Count-6,failures=failed,motorCommandsIssued=0};
    }
    public static object ProbeClassifierDrops()
    {
        var l=UnityEngine.Object.FindFirstObjectByType<FactoryProcessLayout>();
        var product=l.InitialStock.First(p=>p.Kind==FactoryProductKind.Carton);
        var node=new GameObject("Temporary_Drop_Probe"); var rows=new List<object>();
        try
        {
            foreach(float z in new[]{-.12f,-.32f,-.52f}) foreach(float x in new[]{.08f,.16f,.24f})
            {
                node.transform.SetPositionAndRotation(l.ClassifierPickup.position+new Vector3(x,0,z),l.ClassifierPickup.rotation);
                var pose=WorkPose(l.Classifier.GetComponent<RobotGripper>(),product.Item,node.transform);
                bool work=l.Classifier.TryPreviewTcp(pose.position,pose.rotation,FanucJointLab.IkSeedPolicy.CurrentThenFixed,out _,out _);
                bool approach=l.Classifier.TryPreviewTcp(pose.position+Vector3.up*.05f,pose.rotation,FanucJointLab.IkSeedPolicy.CurrentThenFixed,out _,out _);
                rows.Add(new {x,z,work,approach});
            }
            return rows;
        }
        finally { UnityEngine.Object.Destroy(node); }
    }
    public static async Task<object> Run()
    {
        Require(EditorApplication.isPlaying && !EditorApplication.isPaused,"Use fresh preparation Play.");
        int frame=Time.frameCount; await Task.Delay(120); Require(Time.frameCount>frame,"Player loop is not advancing.");
        var layout=UnityEngine.Object.FindFirstObjectByType<FactoryProcessLayout>(); Require(layout!=null,"Single process missing.");
        var scaras=new[]{layout.SupplyRobot}.Concat(layout.Branches.Select(b=>b.Robot)).ToArray();
        var fanuc=layout.Classifier;
        Require(scaras.Length==4 && scaras.Distinct().Count()==4 && fanuc!=null && layout.Branches.Count==3,"Role counts/references failed.");
        Require(UnityEngine.Object.FindObjectsByType<LineWatchCellLayout>(FindObjectsSortMode.None).Length==0 &&
            UnityEngine.Object.FindObjectsByType<CellRunController>(FindObjectsSortMode.None).Length==0 &&
            UnityEngine.Object.FindObjectsByType<CellPlayDemo>(FindObjectsSortMode.None).Length==0,"Legacy cells/automatic start remain active.");
        Require(layout.InitialStock.Count==9 && layout.ProductPrefabs.Count==3 && layout.InitialStock.All(p=>p.Item.IsReady && p.Item.Owner==null && !p.Item.IsTracked),"Preparation stock/grip readiness failed.");
        Require(layout.ProductPrefabs.Select(p=>p.Kind).Distinct().Count()==3,"Product categories are not distinct.");
        foreach(var p in layout.ProductPrefabs) Require(p.GetComponentsInChildren<MonoBehaviour>(true).All(c=>c is FactoryProduct || c is GrippableItem),"Vendor automation found in a product.");
        foreach(var s in scaras)
            Require(s.Axis1.SpeedDegreesPerSecond==180 && s.Axis2.SpeedDegreesPerSecond==180 && s.Axis4.SpeedDegreesPerSecond==180 && Mathf.Abs(s.Axis3.SpeedMetresPerSecond-.3f)<.000001f,"SCARA speed changed.");
        Require(fanuc.Joints.All(j=>j.SpeedDegreesPerSecond==120),"FANUC speed changed.");
        uint[] commandVersions = scaras.Select(robot => robot.CommandVersion).ToArray();
        uint fanucVersion = fanuc.CommandVersion;
        var rows = new List<object>();
        var failures = new List<string>();
        var products = layout.InitialStock.GroupBy(p=>p.Kind).ToDictionary(g=>g.Key,g=>g.First());
        foreach (var item in layout.InitialStock) ScaraTarget(layout.SupplyRobot,item,item.transform);
        foreach (var p in products.Values)
        {
            ScaraTarget(layout.SupplyRobot,p,layout.MainEntry);
            FanucTarget(p,layout.ClassifierPickup);
        }
        foreach (var b in layout.Branches)
        {
            var p=products[b.Kind];
            FanucTarget(p,b.SortDrop);
            ScaraTarget(b.Robot,p,b.Pickup);
            ScaraTarget(b.Robot,p,b.StorageSlots[0]);
            ScaraTarget(b.Robot,p,b.StorageSlots[b.StorageSlots.Count-1]);
        }
        Require(commandVersions.SequenceEqual(scaras.Select(s=>s.CommandVersion)) && fanuc.CommandVersion==fanucVersion &&
            scaras.All(s=>!s.IsTrajectoryMoving) && !fanuc.IsTcpMoving,"Read-only IK probes changed a robot command.");
        var original=AssetDatabase.LoadAssetAtPath<GameObject>("Assets/03.Prefabs/FactoryParcel.prefab").GetComponent<GrippableItem>();
        foreach(var p in layout.ProductPrefabs)
            foreach(var type in new[]{RobotWaypointSet.RobotType.Scara,RobotWaypointSet.RobotType.Fanuc})
            {
                var a=original.GetGripPoint(type); var b=p.Item.GetGripPoint(type);
                Require(Vector3.Distance(a.localPosition,b.localPosition)<.000001f && Quaternion.Angle(a.localRotation,b.localRotation)<.005f,"Product grip frame changed.");
            }
        var labels=layout.GetComponent<UIDocument>().rootVisualElement.Query<Label>().ToList();
        Require(labels.Any(l=>l.text.Contains("자동 이송·운전 조작은 아직 연결 전")),"Preparation-only notice missing.");
        var report=new {passed=failures.Count==0,robots=5,scara=4,fanuc=1,productTypes=3,stock=9,storageSlots=18,
            readOnlyTargetChecks=rows.Count,failures,rows,motorCommandsIssued=0,automaticProcessConnected=false,buttonInputInjected=false};
        Directory.CreateDirectory("Logs/SingleProcess"); File.WriteAllText("Logs/SingleProcess/preparation-verification.json",JsonConvert.SerializeObject(report,Formatting.Indented));
        return report;

        void ScaraTarget(ScaraJointLab robot,FactoryProduct product,Transform target)
        {
            var gripper=robot.GetComponent<RobotGripper>();
            var pose=WorkPose(gripper,product.Item,target);
            for(int approach=0;approach<2;approach++)
            {
                var position=pose.position+Vector3.up*(approach*.05f);
                float yaw=Vector3.SignedAngle(Vector3.forward,pose.rotation*Vector3.forward,Vector3.up);
                bool ok=robot.TrySelectTcpSolution(position,yaw,ScaraJointLab.IkSelection.Nearest,out _,out _,out var error);
                if(!ok) failures.Add(robot.name+" / "+target.name+" / approach="+approach+": "+error);
                rows.Add(new {robot=robot.name,target=target.name,kind=product.Kind.ToString(),approach=approach==1,reachable=ok,error});
            }
        }
        void FanucTarget(FactoryProduct product,Transform target)
        {
            var pose=WorkPose(fanuc.GetComponent<RobotGripper>(),product.Item,target);
            for(int approach=0;approach<2;approach++)
            {
                bool ok=fanuc.TryPreviewTcp(pose.position+Vector3.up*(approach*.05f),pose.rotation,FanucJointLab.IkSeedPolicy.CurrentThenFixed,out var preview,out var error);
                if(!ok) failures.Add(fanuc.name+" / "+target.name+" / approach="+approach+": "+error);
                rows.Add(new {robot=fanuc.name,target=target.name,kind=product.Kind.ToString(),approach=approach==1,reachable=ok,error,
                    positionErrorMetres=preview.Result?.PositionErrorMetres});
            }
        }
    }
    private static Pose WorkPose(RobotGripper gripper,GrippableItem item,Transform station)
    {
        var point=item.GetGripPoint(gripper.Scara!=null?RobotWaypointSet.RobotType.Scara:RobotWaypointSet.RobotType.Fanuc);
        var offset=item.transform.InverseTransformPoint(point.position);
        var pointRotation=Quaternion.Inverse(item.transform.rotation)*point.rotation;
        var rotation=station.rotation*pointRotation*Quaternion.Inverse(Quaternion.Inverse(gripper.Tcp.rotation)*gripper.Contact.rotation);
        var position=station.position+station.rotation*offset-rotation*gripper.Tcp.InverseTransformPoint(gripper.Contact.position);
        return new Pose(gripper.RobotFrame.InverseTransformPoint(position),Quaternion.Inverse(gripper.RobotFrame.rotation)*rotation);
    }
    private static void Require(bool value,string reason) { if(!value)throw new InvalidOperationException(reason); }
}
