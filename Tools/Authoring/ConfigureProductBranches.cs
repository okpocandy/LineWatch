using System;
using System.IO;
using LineWatch;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public static class ConfigureProductBranches
{
    public static object Build()
    {
        var scene=SceneManager.GetActiveScene();
        if(EditorApplication.isPlaying || scene.path!="Assets/01.Scenes/LineWatch.unity")throw new InvalidOperationException("Use LineWatch outside Play.");
        Directory.CreateDirectory("Logs/SingleProcess");
        File.Copy(scene.path,"Logs/SingleProcess/20261201-before-product-bc.unity",false);
        EditorSceneManager.SaveScene(scene,"Logs/SingleProcess/20261201-before-product-bc-memory.unity",true);
        var l=UnityEngine.Object.FindFirstObjectByType<FactoryProcessLayout>();
        foreach(var b in l.Branches)b.Pickup.rotation=b.SortDrop.rotation;
        if(!EditorSceneManager.SaveScene(scene))throw new InvalidOperationException("Scene save failed.");
        return new {configured=true,branches=3,defaultKind=l.GetComponent<FactoryProcessController>().SampleKind.ToString(),automaticRepeat=false};
    }
    // Only the test fixture disables automatic start, so the domain selector can start each new branch explicitly.
    public static object PrepareVerification()=>SetAutomaticStart(false);
    public static object RestoreAutomaticStart()=>SetAutomaticStart(true);
    private static object SetAutomaticStart(bool enabled)
    {
        if(EditorApplication.isPlaying)throw new InvalidOperationException("Change fixture outside Play.");
        var c=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();var fields=new SerializedObject(c);
        fields.FindProperty("runOnPlay").boolValue=enabled;fields.ApplyModifiedPropertiesWithoutUndo();
        if(enabled)EditorSceneManager.SaveScene(SceneManager.GetActiveScene());
        return new {runOnPlay=enabled};
    }
}
