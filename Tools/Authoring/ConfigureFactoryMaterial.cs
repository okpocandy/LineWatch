using System;
using System.IO;
using System.Linq;
using LineWatch;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public static class ConfigureFactoryMaterial
{
    public static object ConnectControls()
    {
        if(EditorApplication.isPlaying || SceneManager.GetActiveScene().path!="Assets/01.Scenes/LineWatch.unity")throw new InvalidOperationException("Use stopped LineWatch.");
        var hud=UnityEngine.Object.FindFirstObjectByType<FactoryPreparationHud>();var fields=new SerializedObject(hud);
        fields.FindProperty("controlStyles").objectReferenceValue=AssetDatabase.LoadAssetAtPath<UnityEngine.UIElements.StyleSheet>("Assets/05.UI/FactoryControls.uss");
        fields.ApplyModifiedPropertiesWithoutUndo();EditorSceneManager.SaveScene(SceneManager.GetActiveScene());
        return new {stylesConnected=fields.FindProperty("controlStyles").objectReferenceValue!=null};
    }
    public static object PrepareControlVerification()
    {
        if(EditorApplication.isPlaying)throw new InvalidOperationException("Change fixture outside Play.");
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var fields=new SerializedObject(c);
        fields.FindProperty("batchMode").boolValue=false;fields.FindProperty("sampleKind").enumValueIndex=0;
        fields.FindProperty("runOnPlay").boolValue=false;fields.ApplyModifiedPropertiesWithoutUndo();c.GetComponent<FactoryMaterialDemo>().enabled=true;
        return new {singleA=true,runOnPlay=false,logisticsDemo=true};
    }
    public static object PrepareVerification()=>AutomaticStart(false);
    public static object RestoreAutomaticStart()=>AutomaticStart(true);
    private static object AutomaticStart(bool enabled)
    {
        if(EditorApplication.isPlaying)throw new InvalidOperationException("Change fixture outside Play.");
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var fields=new SerializedObject(c);
        fields.FindProperty("batchMode").boolValue=true;fields.FindProperty("runOnPlay").boolValue=enabled;fields.ApplyModifiedPropertiesWithoutUndo();
        c.GetComponent<FactoryMaterialDemo>().enabled=enabled;
        if(enabled)EditorSceneManager.SaveScene(SceneManager.GetActiveScene());
        return new {batch=true,runOnPlay=enabled,logisticsDemo=enabled};
    }
    public static object Build()
    {
        if(EditorApplication.isPlaying)throw new InvalidOperationException("Configure outside Play.");
        var scene=SceneManager.GetActiveScene();if(scene.path!="Assets/01.Scenes/LineWatch.unity")throw new InvalidOperationException("Use LineWatch.");
        var l=UnityEngine.Object.FindFirstObjectByType<FactoryProcessLayout>();
        Directory.CreateDirectory("Logs/SingleProcess");EditorSceneManager.SaveScene(scene,"Logs/SingleProcess/20261202-before-material-memory.unity",true);
        if(l.transform.Find("Material_Logistics")!=null)throw new InvalidOperationException("Logistics already authored.");
        var root=new GameObject("Material_Logistics").transform;root.SetParent(l.transform,false);
        var steel=AssetDatabase.LoadAssetAtPath<Material>("Assets/09.Materials/CellSteel.mat");
        var amber=AssetDatabase.LoadAssetAtPath<Material>("Assets/09.Materials/CellAmber.mat");
        var belt=AssetDatabase.LoadAssetAtPath<Material>("Assets/09.Materials/CellBelt.mat");
        var slots=l.InitialStock.Select((p,i)=>Marker(root,"Supply_Slot_"+(i+1).ToString("00"),p.transform.position,p.transform.rotation)).ToArray();
        var gate=Marker(root,"Receiving_Gate",new Vector3(-5.65f,slots[0].position.y,slots[0].position.z),slots[0].rotation);
        Deck(root,"Receiving_Conveyor",gate.position,slots[0].position,.30f,belt,steel);
        Portal(root,"Receiving_Portal",gate.position+Vector3.right*.08f,steel,amber);
        var fields=new SerializedObject(l);fields.FindProperty("receivingGate").objectReferenceValue=gate;
        fields.FindProperty("supplySlots").arraySize=slots.Length;
        for(int i=0;i<slots.Length;i++)fields.FindProperty("supplySlots").GetArrayElementAtIndex(i).objectReferenceValue=slots[i];
        fields.FindProperty("carrierMaterial").objectReferenceValue=amber;
        for(int i=0;i<l.Branches.Count;i++)
        {
            var b=l.Branches[i];var center=b.StorageSlots.Aggregate(Vector3.zero,(sum,t)=>sum+t.position)/b.StorageSlots.Count;
            var exit=Marker(root,"Shipping_Exit_"+FactoryProduct.DestinationFor(b.Kind),new Vector3(5.1f,center.y,center.z),Quaternion.identity);
            fields.FindProperty("branches").GetArrayElementAtIndex(i).FindPropertyRelative("shippingExit").objectReferenceValue=exit;
            Deck(root,"Shipping_Roller_"+i,center,exit.position,.53f,belt,steel);
            Portal(root,"Shipping_Portal_"+i,exit.position-Vector3.right*.08f,steel,amber);
        }
        fields.ApplyModifiedPropertiesWithoutUndo();
        if(l.GetComponent<FactoryMaterialDemo>()==null)l.gameObject.AddComponent<FactoryMaterialDemo>();
        EditorSceneManager.SaveScene(scene);
        return new {receivingGate=gate.position.ToString("F3"),supplySlots=slots.Length,shippingExits=3,boundedDemo="initial9 -> ship A3 -> receive A1 -> store A1"};
    }
    private static Transform Marker(Transform parent,string name,Vector3 position,Quaternion rotation)
    {var t=new GameObject(name).transform;t.SetParent(parent,false);t.SetPositionAndRotation(position,rotation);return t;}
    private static void Deck(Transform root,string name,Vector3 start,Vector3 end,float width,Material belt,Material steel)
    {
        var delta=end-start;var center=(start+end)*.5f;
        Part(root,name,center+Vector3.down*.094f,new Vector3(delta.magnitude+.20f,.026f,width),belt);
        foreach(var p in new[]{start,end})Part(root,name+"_Leg",new Vector3(p.x,.51f,p.z),new Vector3(.07f,1.0f,width*.8f),steel);
    }
    private static void Portal(Transform root,string name,Vector3 position,Material steel,Material amber)
    {
        foreach(float z in new[]{-.31f,.31f})Part(root,name+"_Post",position+new Vector3(0,-.05f,z),new Vector3(.24f,.60f,.05f),steel);
        Part(root,name+"_Hood",position+Vector3.up*.25f,new Vector3(.32f,.05f,.67f),amber);
        Part(root,name+"_Screen",position+Vector3.left*.15f,new Vector3(.025f,.45f,.60f),steel);
    }
    private static void Part(Transform parent,string name,Vector3 position,Vector3 scale,Material material)
    {
        var g=GameObject.CreatePrimitive(PrimitiveType.Cube);g.name=name;g.transform.SetParent(parent,false);g.transform.position=position;g.transform.localScale=scale;
        UnityEngine.Object.DestroyImmediate(g.GetComponent<Collider>());g.GetComponent<MeshRenderer>().sharedMaterial=material;
    }
}
