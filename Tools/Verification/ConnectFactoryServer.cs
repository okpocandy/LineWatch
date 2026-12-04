using System;
using LineWatch;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class ConnectFactoryServer
{
    public static object Run()
    {
        var scene=UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        if(EditorApplication.isPlaying || scene.isDirty || scene.path!="Assets/01.Scenes/LineWatch.unity")throw new InvalidOperationException("Clean main scene required.");
        var controller=UnityEngine.Object.FindFirstObjectByType<FactoryProcessController>();
        if(controller==null || controller.GetComponent<CellRunController>()!=null)throw new InvalidOperationException("Only the new factory controller is allowed.");
        var publisher=controller.GetComponent<CellStatePublisher>()??controller.gameObject.AddComponent<CellStatePublisher>();
        var fields=new SerializedObject(publisher);fields.FindProperty("cellId").stringValue="LineWatchFactory";fields.ApplyModifiedPropertiesWithoutUndo();publisher.enabled=true;
        var client=controller.GetComponent<CellCommandClient>()??controller.gameObject.AddComponent<CellCommandClient>();client.enabled=true;
        if(controller.GetComponent<CellRunController>()!=null)throw new InvalidOperationException("Legacy controller was unexpectedly added.");
        EditorSceneManager.MarkSceneDirty(scene);if(!EditorSceneManager.SaveScene(scene))throw new InvalidOperationException("Scene save failed.");
        return new {connected=true,cellId=publisher.CellId,serverUrl=publisher.ServerUrl,legacyControllerAdded=false};
    }
}
