using System;
using System.Linq;
using System.Reflection;
using System.Collections.Generic;
using System.IO;
using LineWatch;
using Newtonsoft.Json;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class ExpandFactoryStock
{
    private const string PlanPath="Logs/SingleProcess/stock-expansion-plan.json";
    private sealed class Plan {public float[][] original,added;}
    public static object PreparePreview()
    {
        var scene=UnityEngine.SceneManagement.SceneManager.GetActiveScene();if(EditorApplication.isPlaying || scene.isDirty)throw new InvalidOperationException("Clean stopped scene required.");
        var f=new SerializedObject(UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>());f.FindProperty("runOnPlay").boolValue=false;f.ApplyModifiedPropertiesWithoutUndo();return new {prepared=true};
    }
    public static object RestorePreview()
    {if(EditorApplication.isPlaying)throw new InvalidOperationException("Stop first.");EditorSceneManager.OpenScene("Assets/01.Scenes/LineWatch.unity",OpenSceneMode.Single);return new {restored=true};}
    public static object Preview()
    {
        var l=UnityEngine.Object.FindFirstObjectByType<FactoryProcessLayout>();if(!EditorApplication.isPlaying || l.InitialStock.Count!=9)throw new InvalidOperationException("Original nine stock Play preview required.");
        var preview=typeof(FactoryProcessController).GetMethod("Preview",BindingFlags.Static|BindingFlags.NonPublic);var added=new List<Vector3>();var offsets=new List<Vector3>();
        for(int row=3;row<=4;row++)for(int col=0;col<3;col++)offsets.Add(new Vector3(-.1f*col,0,.1f*row));
        for(int col=3;col<=4;col++)for(int row=0;row<3;row++)offsets.Add(new Vector3(-.1f*col,0,.1f*row));
        int rejected=0;
        foreach(var offset in offsets)
        {
            var position=l.InitialStock[0].transform.position+l.SupplyRobot.transform.TransformVector(offset);var product=l.InitialStock[added.Count%3];
            object[] args={l.SupplyRobot.GetComponent<RobotGripper>(),product.Item,new[]{new Pose(position,product.transform.rotation),new Pose(l.MainEntry.position,l.MainEntry.rotation)},null};
            if(!(bool)preview.Invoke(null,args)){rejected++;continue;}added.Add(position);if(added.Count==9)break;
        }
        if(added.Count!=9)throw new InvalidOperationException("No nine additional reachable points. Accepted "+added.Count);
        float[] Point(Vector3 p)=>new[]{p.x,p.y,p.z};
        File.WriteAllText(PlanPath,JsonConvert.SerializeObject(new Plan{original=l.InitialStock.Select(p=>Point(p.transform.position)).ToArray(),added=added.Select(Point).ToArray()},Formatting.Indented));
        return new {reachable=true,newStock=9,totalStock=18,rejectedCandidates=rejected};
    }
    public static object Run()
    {
        var scene=UnityEngine.SceneManagement.SceneManager.GetActiveScene();if(EditorApplication.isPlaying || scene.isDirty)throw new InvalidOperationException("Clean main scene required.");
        var l=UnityEngine.Object.FindFirstObjectByType<FactoryProcessLayout>();var original=l.InitialStock.ToArray();var slots=l.SupplySlots.ToArray();if(original.Length!=9 || slots.Length!=9)throw new InvalidOperationException("Original nine required.");
        var plan=JsonConvert.DeserializeObject<Plan>(File.ReadAllText(PlanPath));Vector3 Point(float[] p)=>new Vector3(p[0],p[1],p[2]);
        if(original.Where((p,i)=>Vector3.Distance(p.transform.position,Point(plan.original[i]))>.00001f).Any())throw new InvalidOperationException("Original stock positions changed since preview.");
        var extra=new FactoryProduct[9];var extraSlots=new Transform[9];
        for(int i=0;i<9;i++)
        {
            var source=original[i%3];var prefab=PrefabUtility.GetCorrespondingObjectFromSource(source.gameObject);var go=(GameObject)PrefabUtility.InstantiatePrefab(prefab,source.transform.parent);
            go.name="Additional_Stock_"+(i+1);go.transform.SetPositionAndRotation(Point(plan.added[i]),source.transform.rotation);extra[i]=go.GetComponent<FactoryProduct>();
            var marker=new GameObject("Supply_Additional_Slot_"+(i+1));marker.transform.SetParent(slots[0].parent,false);marker.transform.SetPositionAndRotation(go.transform.position,go.transform.rotation);extraSlots[i]=marker.transform;
        }
        for(int group=0;group<2;group++)
        {
            var points=extra.Skip(group==0?0:6).Take(group==0?6:3).Select(p=>p.transform.position).ToArray();var center=points.Aggregate(Vector3.zero,(sum,p)=>sum+p)/points.Length;
            var deck=GameObject.CreatePrimitive(PrimitiveType.Cube);deck.name="Receiving_Magazine_Extension_"+group;deck.transform.SetParent(original[0].transform.parent,false);
            deck.transform.SetPositionAndRotation(center+Vector3.down*.06f,l.SupplyRobot.transform.rotation);deck.transform.localScale=group==0?new Vector3(.30f,.02f,.22f):new Vector3(.20f,.02f,.30f);
            deck.GetComponent<Collider>().enabled=false;deck.GetComponent<Renderer>().sharedMaterial=l.CarrierMaterial;
        }
        var fields=new SerializedObject(l);var stock=fields.FindProperty("initialStock");var stations=fields.FindProperty("supplySlots");stock.arraySize=18;stations.arraySize=18;
        var all=extra.Concat(original).ToArray();var allSlots=extraSlots.Concat(slots).ToArray();for(int i=0;i<18;i++){stock.GetArrayElementAtIndex(i).objectReferenceValue=all[i];stations.GetArrayElementAtIndex(i).objectReferenceValue=allSlots[i];}
        fields.ApplyModifiedPropertiesWithoutUndo();EditorSceneManager.MarkSceneDirty(scene);if(!EditorSceneManager.SaveScene(scene))throw new InvalidOperationException("Save failed.");
        return new {expanded=true,stock=18,eachKind=6,magazineSlots=18};
    }
}