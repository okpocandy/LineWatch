using System;
using System.IO;
using LineWatch;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public static class ConfigureSingleProductA
{
    public static object Build()
    {
        var scene=SceneManager.GetActiveScene();
        if(UnityEditor.EditorApplication.isPlaying || scene.isDirty || scene.path!="Assets/01.Scenes/LineWatch.unity")throw new InvalidOperationException("Use saved LineWatch outside Play.");
        var layout=UnityEngine.Object.FindFirstObjectByType<FactoryProcessLayout>();
        if(layout.GetComponent<FactoryProcessController>()!=null)throw new InvalidOperationException("Do not reset an existing process.");
        Directory.CreateDirectory("Logs/SingleProcess");File.Copy(scene.path,"Logs/SingleProcess/20261201-before-product-a.unity",false);
        // Products keep their measured rotation on the belts. Only the robots turn them at the two transfer ends.
        layout.MainEntry.rotation=layout.ClassifierPickup.rotation;
        layout.Branches[0].Pickup.rotation=layout.Branches[0].SortDrop.rotation;
        layout.gameObject.AddComponent<FactoryProcessController>();
        if(!EditorSceneManager.SaveScene(scene))throw new InvalidOperationException("Scene save failed.");
        return new {configured=true,sample="A-000001",robotsInCycle=3,runOnPlay=true,repeat=false};
    }
}
