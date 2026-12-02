using System;
using System.IO;
using System.Linq;
using LineWatch;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public static class ConfigureFactoryBatch
{
    public static object PrepareVerification()=>AutomaticStart(false);
    public static object RestoreAutomaticStart()=>AutomaticStart(true);
    private static object AutomaticStart(bool enabled)
    {
        if(EditorApplication.isPlaying)throw new InvalidOperationException("Change fixture outside Play.");
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var fields=new SerializedObject(c);
        fields.FindProperty("batchMode").boolValue=true;fields.FindProperty("runOnPlay").boolValue=enabled;fields.ApplyModifiedPropertiesWithoutUndo();
        if(enabled)EditorSceneManager.SaveScene(SceneManager.GetActiveScene());
        return new {batch=true,runOnPlay=enabled};
    }
    public static object Build()
    {
        if(EditorApplication.isPlaying)throw new InvalidOperationException("Configure outside Play.");
        var scene=SceneManager.GetActiveScene();if(scene.path!="Assets/01.Scenes/LineWatch.unity")throw new InvalidOperationException("Use LineWatch.");
        var l=UnityEngine.Object.FindFirstObjectByType<FactoryProcessLayout>();
        Directory.CreateDirectory("Logs/SingleProcess");EditorSceneManager.SaveScene(scene,"Logs/SingleProcess/20261201-before-batch-memory.unity",true);
        var storage=l.transform.Find("Storage");
        Vector3 oldStock=l.InitialStock.Aggregate(Vector3.zero,(sum,p)=>sum+p.transform.position)/l.InitialStock.Count;
        var first=l.InitialStock[0].transform.position;
        for(int i=0;i<l.InitialStock.Count;i++)l.InitialStock[i].transform.position=first+l.SupplyRobot.transform.TransformVector(new Vector3(-.13f*(i%3),0,.13f*(i/3)));
        Vector3 newStock=l.InitialStock.Aggregate(Vector3.zero,(sum,p)=>sum+p.transform.position)/l.InitialStock.Count;
        foreach(var t in storage.Cast<Transform>().Where(t=>t.name.StartsWith("Receiving_Magazine")))
        {t.position+=newStock-oldStock;if(t.name=="Receiving_Magazine")t.localScale=new Vector3(.43f,t.localScale.y,.43f);}
        foreach(var branch in l.Branches)
        {
            var previous=branch.StorageSlots.Select(t=>t.position).ToArray();Vector3 origin=previous[0];
            var oldCenter=previous.Aggregate(Vector3.zero,(sum,p)=>sum+p)/previous.Length;
            for(int i=0;i<branch.StorageSlots.Count;i++)
            {
                var slot=branch.StorageSlots[i];slot.position=origin+branch.Robot.transform.TransformVector(new Vector3(-.13f*(i%3),0,.13f*(i/3)));
                var marker=storage.Cast<Transform>().First(t=>t.name=="Slot_Marker" && Vector3.Distance(t.position,previous[i]+Vector3.down*.087f)<.001f);
                marker.position=slot.position+Vector3.down*.087f;
            }
            var center=branch.StorageSlots.Aggregate(Vector3.zero,(sum,t)=>sum+t.position)/branch.StorageSlots.Count;
            string prefix=branch.Kind==FactoryProductKind.Carton?"A_Carton_Pallet":branch.Kind==FactoryProductKind.PlasticBox?"B_Plastic_Shelf":"C_Can_Tray";
            foreach(var t in storage.Cast<Transform>().Where(t=>t.name.StartsWith(prefix)))
            {t.position+=center-oldCenter;if(t.name==prefix)t.localScale=new Vector3(.43f,t.localScale.y,.43f);}
            if(branch.Kind==FactoryProductKind.PlasticBox)
            {
                var posts=storage.Cast<Transform>().Where(t=>t.name=="Shelf_Post").ToArray();int n=0;
                foreach(float x in new[]{-.24f,.24f})foreach(float z in new[]{-.24f,.24f})posts[n++].position=center+new Vector3(x,-.39f,z);
                var shelf=storage.Cast<Transform>().Single(t=>t.name=="Shelf_Lower");shelf.position=new Vector3(center.x,.60f,center.z);shelf.localScale=new Vector3(.50f,.025f,.50f);
            }
            if(branch.Kind==FactoryProductKind.Can)
            {
                var rims=storage.Cast<Transform>().Where(t=>t.name=="Tray_Rim").ToArray();
                for(int n=0;n<rims.Length;n++){rims[n].position=center+new Vector3(0,-.065f,n==0?-.225f:.225f);rims[n].localScale=new Vector3(.44f,.035f,.018f);}
            }
        }
        var c=l.GetComponent<FactoryProcessController>();var fields=new SerializedObject(c);fields.FindProperty("batchMode").boolValue=true;fields.FindProperty("runOnPlay").boolValue=true;fields.ApplyModifiedPropertiesWithoutUndo();
        EditorSceneManager.SaveScene(scene);return new {batch=true,stock=l.InitialStock.Count,slotPitch=.13f,mainCapacity=3,branchCapacity=2};
    }
}
