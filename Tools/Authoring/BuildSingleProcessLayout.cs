using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using LineWatch;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

// Stage 1 authoring only. Original rigs/FK/IK/grip frames stay intact; the old repeated cells are replaced.
public static class BuildSingleProcessLayout
{
    private const float Surface = 1.119f;
    public static object Build()
    {
        var scene = SceneManager.GetActiveScene();
        Require(!EditorApplication.isPlaying && !scene.isDirty && scene.path == "Assets/01.Scenes/LineWatch.unity", "Use saved LineWatch outside Play.");
        Require(UnityEngine.Object.FindFirstObjectByType<FactoryProcessLayout>() == null, "Do not reset an existing single process.");
        var previous = UnityEngine.Object.FindObjectsByType<LineWatchCellLayout>(FindObjectsSortMode.None).OrderBy(l => l.name).ToArray();
        Require(previous.Length == 3, "Expected the previous three-zone scene.");
        Directory.CreateDirectory("Logs/SingleProcess");
        string backup = "Logs/SingleProcess/20261201-before-layout.unity";
        Require(!File.Exists(backup), "Preserve the existing restore point before rebuilding.");
        File.Copy(scene.path, backup);
        var source = previous[0];
        var root = new GameObject("Factory_Process"); var layout = root.AddComponent<FactoryProcessLayout>();
        var robots = Group(root.transform, "Robots"); var stations = Group(root.transform, "Stations");
        var transport = Group(root.transform, "Conveyors"); var storage = Group(root.transform, "Storage");
        var stockRoot = Group(root.transform, "Incoming_Stock"); var environment = Group(root.transform, "Environment");
        var s01 = Clone(source.Scara, robots, "S01_Supply_SCARA", new Vector3(-3.4f,1.193177f,.6f), 180);
        var f01 = Clone(source.Fanuc, robots, "F01_Classifier_FANUC", new Vector3(-.45f,.178371668f,-.00353639f), 180);
        var entry = Mapped(stations,"Main_Entry",source.Scara.transform,source.HandoffPoint,s01.transform);
        var inputRotation = source.InputStop.rotation;
        var pickup = Point(stations,"Classifier_Pickup",new Vector3(-.3f,1.2f,1.08f), inputRotation);
        var fields = new SerializedObject(layout);
        fields.FindProperty("supplyRobot").objectReferenceValue=s01; fields.FindProperty("classifier").objectReferenceValue=f01;
        fields.FindProperty("mainEntry").objectReferenceValue=entry; fields.FindProperty("classifierPickup").objectReferenceValue=pickup;
        var productPrefabs = new FactoryProduct[3];
        for(int kind=0;kind<3;kind++) productPrefabs[kind]=CreateProduct((FactoryProductKind)kind);
        var catalog=fields.FindProperty("productPrefabs"); catalog.arraySize=3;
        for(int i=0;i<3;i++) catalog.GetArrayElementAtIndex(i).objectReferenceValue=productPrefabs[i];
        var initial=fields.FindProperty("initialStock"); initial.arraySize=9;
        var firstStock=Mapped(stations,"Supply_Pick_Reference",source.Scara.transform,source.InputStop,s01.transform);
        for(int i=0;i<9;i++)
        {
            var go=(GameObject)PrefabUtility.InstantiatePrefab(productPrefabs[i%3].gameObject,stockRoot);
            go.name="Stock_"+(FactoryProductKind)(i%3)+"_"+(i+1);
            go.transform.SetPositionAndRotation(firstStock.position+s01.transform.TransformVector(new Vector3(-.10f*(i%3),0,.10f*(i/3))),firstStock.rotation);
            initial.GetArrayElementAtIndex(i).objectReferenceValue=go.GetComponent<FactoryProduct>();
        }
        var stockCenter=stockRoot.Cast<Transform>().Aggregate(Vector3.zero,(sum,t)=>sum+t.position)/9;
        Platform(storage,"Receiving_Magazine",stockCenter,.39f,.39f,Mat("CellSteel"));
        Rail(transport,"Main_Conveyor",entry.position,pickup.position,.20f);
        var destinations=new[]{new Vector3(3.2f,1.2f,2.8f),new Vector3(3.9f,1.2f,1.0f),new Vector3(3.0f,1.2f,-.8f)};
        var drops=new[]{pickup.position+new Vector3(.16f,0,-.12f),pickup.position+new Vector3(.16f,0,-.32f),pickup.position+new Vector3(.08f,0,-.52f)};
        var branchFields=fields.FindProperty("branches"); branchFields.arraySize=3;
        var outletRobots=new List<ScaraJointLab>();
        for(int k=0;k<3;k++)
        {
            var yaw=Quaternion.Euler(0,-90,0);
            Vector3 offset=Quaternion.Inverse(source.Scara.transform.rotation)*(source.InputStop.position-source.Scara.transform.position);
            var robot=Clone(source.Scara,robots,"S0"+(k+2)+"_"+(FactoryProductKind)k+"_SCARA",destinations[k]-yaw*offset,-90);
            outletRobots.Add(robot);
            var end=Mapped(stations,"Branch_"+(char)('A'+k)+"_Pickup",source.Scara.transform,source.InputStop,robot.transform);
            var drop=Point(stations,"Branch_"+(char)('A'+k)+"_SortDrop",drops[k],pickup.rotation);
            var points=new List<Transform>{drop};
            if(k!=1)
            {
                points.Add(Point(stations,"Branch_"+k+"_Turn1",new Vector3(.65f,1.2f,drop.position.z),pickup.rotation));
                points.Add(Point(stations,"Branch_"+k+"_Turn2",new Vector3(.65f,1.2f,end.position.z),pickup.rotation));
            }
            else
            {
                points.Add(Point(stations,"Branch_B_Turn1",new Vector3(1.15f,1.2f,drop.position.z),pickup.rotation));
                points.Add(Point(stations,"Branch_B_Turn2",new Vector3(1.15f,1.2f,end.position.z),pickup.rotation));
            }
            points.Add(end);
            for(int j=0;j<points.Count-1;j++) Rail(transport,"Branch_"+(char)('A'+k)+"_"+j,points[j].position,points[j+1].position,.15f);
            var terminal=Mapped(stations,"Storage_"+(char)('A'+k)+"_Reference",source.Scara.transform,source.HandoffPoint,robot.transform);
            var slots=new Transform[6];
            for(int n=0;n<slots.Length;n++)
            {
                slots[n]=Point(stations,"Storage_"+(char)('A'+k)+"_Slot_"+(n+1),terminal.position+robot.transform.TransformVector(new Vector3(-.10f*(n%3),0,.10f*(n/3))),terminal.rotation);
                Box(storage,"Slot_Marker",slots[n].position+Vector3.down*.087f,new Vector3(.085f,.005f,.085f),OwnMat("Process_"+k,new[]{new Color(.80f,.49f,.19f),new Color(.08f,.55f,.70f),new Color(.50f,.39f,.76f)}[k]));
            }
            var center=slots.Aggregate(Vector3.zero,(sum,t)=>sum+t.position)/slots.Length;
            Platform(storage,new[]{"A_Carton_Pallet","B_Plastic_Shelf","C_Can_Tray"}[k],center,.39f,.27f,k==0?Mat("FactoryWood"):Mat("CellSteel"));
            if(k==1)
            {
                foreach(float x in new[]{-.22f,.22f}) foreach(float z in new[]{-.16f,.16f}) Box(storage,"Shelf_Post",center+new Vector3(x,-.39f,z),new Vector3(.025f,1.45f,.025f),Mat("CellSteel"));
                Box(storage,"Shelf_Lower",new Vector3(center.x,.60f,center.z),new Vector3(.47f,.025f,.36f),Mat("CellSteel"));
            }
            if(k==2) foreach(float z in new[]{-.145f,.145f}) Box(storage,"Tray_Rim",center+new Vector3(0,-.065f,z),new Vector3(.40f,.035f,.018f),Mat("CellAmber"));
            var b=branchFields.GetArrayElementAtIndex(k); b.FindPropertyRelative("kind").enumValueIndex=k;
            b.FindPropertyRelative("robot").objectReferenceValue=robot; References(b.FindPropertyRelative("conveyorPoints"),points.ToArray()); References(b.FindPropertyRelative("storageSlots"),slots);
        }
        fields.ApplyModifiedPropertiesWithoutUndo();
        // Only the robot instances and a few warehouse props are reused. Legacy cell control/HUDs are not copied.
        var site=GameObject.Find("Factory_Site"); var camera=Camera.main;
        camera.transform.SetParent(environment,true); camera.rect=new Rect(0,0,1,1); camera.farClipPlane=100;
        foreach(var light in site.GetComponentsInChildren<Light>(true).ToArray()) light.transform.SetParent(environment,true);
        var background=site.transform.Find("Warehouse_Background");
        if(background!=null)
        {
            var decor=Group(environment,"Warehouse_Props_VisualOnly");
            foreach(var t in background.Cast<Transform>().Where(t=>t.name.StartsWith("Rack_") || t.name=="Storage_Carton_VisualOnly").ToArray())
            { t.position+=Vector3.forward*6.8f; t.SetParent(decor,true); }
            decor.position+=Vector3.back*.65f;
        }
        foreach(var l in previous) UnityEngine.Object.DestroyImmediate(l.gameObject);
        UnityEngine.Object.DestroyImmediate(site);
        Box(environment,"Factory_Floor",new Vector3(-.4f,-.04f,-.4f),new Vector3(11.8f,.08f,8.4f),Mat("CellSteel"));
        Box(environment,"Operator_Aisle",new Vector3(-.3f,.009f,-1.85f),new Vector3(9.5f,.014f,.55f),Mat("FactoryWalkway"));
        foreach(float z in new[]{-1.55f,-2.15f}) Box(environment,"Aisle_Edge",new Vector3(-.3f,.02f,z),new Vector3(9.5f,.008f,.025f),Mat("FactorySafety"));
        foreach(var robot in new[]{s01}.Concat(outletRobots)) Platform(environment,robot.name+"_Stand",new Vector3(robot.transform.position.x,1.2f,robot.transform.position.z),.28f,.28f,Mat("FactoryNavy"));
        Box(environment,"Fanuc_Base",new Vector3(f01.transform.position.x,.085f,f01.transform.position.z),new Vector3(.48f,.17f,.48f),Mat("FactoryNavy"));
        foreach(var p in new[]{new Vector3(-4.65f,.65f,-.05f),new Vector3(-1.15f,.65f,-.65f)})
        { Box(environment,"Control_Cabinet",p,new Vector3(.38f,1.3f,.25f),Mat("FactoryNavy")); Box(environment,"Cabinet_Status_Prepared",p+new Vector3(0,.30f,-.13f),new Vector3(.17f,.025f,.01f),Mat("CellAmber")); }
        camera.transform.rotation=Quaternion.Euler(53,-18,0); camera.transform.position=new Vector3(-.4f,.8f,-.4f)-camera.transform.forward*16; camera.orthographic=true; camera.orthographicSize=4.65f;
        Label(environment,"SUPPLY / S01",s01.transform.position+Vector3.up*.58f,camera);
        Label(environment,"SORT / F01",f01.transform.position+Vector3.up*1.9f,camera);
        for(int i=0;i<3;i++) Label(environment,new[]{"A / CARTON / S02","B / PLASTIC / S03","C / CAN / S04"}[i],outletRobots[i].transform.position+Vector3.up*.58f,camera);
        var ui=root.AddComponent<UIDocument>(); ui.panelSettings=AssetDatabase.LoadAssetAtPath<PanelSettings>("Assets/05.UI/FactoryPanel.asset");
        var hud=root.AddComponent<FactoryPreparationHud>(); var hudFields=new SerializedObject(hud);
        hudFields.FindProperty("interfaceFont").objectReferenceValue=AssetDatabase.LoadAssetAtPath<UnityEngine.TextCore.Text.FontAsset>("Assets/05.UI/FactoryKorean.asset"); hudFields.ApplyModifiedPropertiesWithoutUndo();
        EditorSceneManager.MarkSceneDirty(scene); AssetDatabase.SaveAssets(); Require(EditorSceneManager.SaveScene(scene),"Scene save failed.");
        return new {prepared=true,robots=5,scara=4,fanuc=1,productTypes=3,visibleStock=9,storageSlots=18,automaticProcess=false,backup};
    }

    public static object TuneClassifierDrops()
    {
        Require(!EditorApplication.isPlaying,"Tune outside Play.");
        var layout=UnityEngine.Object.FindFirstObjectByType<FactoryProcessLayout>();
        var stations=layout.transform.Find("Stations"); var transport=layout.transform.Find("Conveyors");
        var offsets=new[]{new Vector3(.16f,0,-.12f),new Vector3(.16f,0,-.32f),new Vector3(.08f,0,-.52f)};
        foreach(var t in transport.Cast<Transform>().Where(t=>t.name.StartsWith("Branch_")).ToArray()) UnityEngine.Object.DestroyImmediate(t.gameObject);
        for(int k=0;k<3;k++)
        {
            var branch=layout.Branches[k]; branch.SortDrop.position=layout.ClassifierPickup.position+offsets[k];
            var points=new List<Transform>{branch.SortDrop}; float x=k==1?1.15f:.65f;
            if(k==1)
            {
                points.Add(Point(stations,"Branch_B_Turn1",new Vector3(x,1.2f,branch.SortDrop.position.z),layout.ClassifierPickup.rotation));
                points.Add(Point(stations,"Branch_B_Turn2",new Vector3(x,1.2f,branch.Pickup.position.z),layout.ClassifierPickup.rotation));
            }
            else
            {
                var turn1=branch.ConveyorPoints[1];turn1.position=new Vector3(x,1.2f,branch.SortDrop.position.z);points.Add(turn1);points.Add(branch.ConveyorPoints[2]);
            }
            points.Add(branch.Pickup);
            for(int j=0;j<points.Count-1;j++) Rail(transport,"Branch_"+(char)('A'+k)+"_"+j,points[j].position,points[j+1].position,.15f);
            var fields=new SerializedObject(layout);References(fields.FindProperty("branches").GetArrayElementAtIndex(k).FindPropertyRelative("conveyorPoints"),points.ToArray());fields.ApplyModifiedPropertiesWithoutUndo();
        }
        layout.transform.Find("Environment/Warehouse_Props_VisualOnly").position+=Vector3.back*.65f;
        var camera=Camera.main;camera.transform.position=new Vector3(-.4f,.8f,-.4f)-camera.transform.forward*16;camera.orthographicSize=4.65f;
        Require(EditorSceneManager.SaveScene(SceneManager.GetActiveScene()),"Scene save failed.");
        return new {tuned=true,offsets=offsets.Select(v=>v.ToString()).ToArray(),changedRobotTargets="F01 drops only"};
    }

    private static FactoryProduct CreateProduct(FactoryProductKind kind)
    {
        string[] names={"CartonBox","PlasticBox","Can"}; Vector3[] sizes={new Vector3(.10f,.075f,.08f),new Vector3(.11f,.075f,.085f),new Vector3(.055f,.075f,.055f)};
        Directory.CreateDirectory("Assets/03.Prefabs/Products"); AssetDatabase.Refresh();
        var source=AssetDatabase.LoadAssetAtPath<GameObject>("Packages/io.realvirtual.starter/Assets/3DPrefabs/"+names[(int)kind]+".prefab");
        var content=PrefabUtility.LoadPrefabContents("Assets/03.Prefabs/FactoryParcel.prefab");
        try
        {
            content.name="Factory_"+kind;
            foreach(var t in content.transform.Cast<Transform>().Where(t=>t.GetComponent<MeshFilter>()!=null && t.name!="Grip_Tab").ToArray()) UnityEngine.Object.DestroyImmediate(t.gameObject);
            var visual=Group(content.transform,"ModelOnly"); var bounds=new Bounds(); bool first=true;
            foreach(var filter in source.GetComponentsInChildren<MeshFilter>(true))
            {
                var g=new GameObject(filter.name); g.transform.SetParent(visual,false);
                g.transform.localPosition=source.transform.InverseTransformPoint(filter.transform.position);
                g.transform.localRotation=Quaternion.Inverse(source.transform.rotation)*filter.transform.rotation;
                var a=filter.transform.lossyScale; var b=source.transform.lossyScale; g.transform.localScale=new Vector3(a.x/b.x,a.y/b.y,a.z/b.z);
                g.AddComponent<MeshFilter>().sharedMesh=filter.sharedMesh; var renderer=g.AddComponent<MeshRenderer>();
                renderer.sharedMaterials=filter.GetComponent<MeshRenderer>().sharedMaterials.Select(m=>ProductMaterial(m,kind)).ToArray();
                var mesh=filter.sharedMesh.bounds;
                for(int n=0;n<8;n++) { var p=visual.InverseTransformPoint(g.transform.TransformPoint(mesh.center+Vector3.Scale(mesh.extents,new Vector3((n&1)==0?-1:1,(n&2)==0?-1:1,(n&4)==0?-1:1)))); if(first){bounds=new Bounds(p,Vector3.zero);first=false;}else bounds.Encapsulate(p); }
            }
            var size=sizes[(int)kind]; visual.localScale=new Vector3(size.x/bounds.size.x,size.y/bounds.size.y,size.z/bounds.size.z);
            visual.localPosition=new Vector3(0,-.006f-size.y*.5f,0)-Vector3.Scale(bounds.center,visual.localScale);
            var shape=content.GetComponent<BoxCollider>(); shape.size=new Vector3(size.x,size.y+.012f,size.z); shape.center=new Vector3(0,-size.y*.5f,0);
            var product=content.AddComponent<FactoryProduct>(); var fields=new SerializedObject(product);fields.FindProperty("kind").enumValueIndex=(int)kind;fields.ApplyModifiedPropertiesWithoutUndo();
            return PrefabUtility.SaveAsPrefabAsset(content,"Assets/03.Prefabs/Products/Factory_"+kind+".prefab").GetComponent<FactoryProduct>();
        }
        finally { PrefabUtility.UnloadPrefabContents(content); }
    }
    private static Material ProductMaterial(Material source,FactoryProductKind kind)
    {
        string path="Assets/09.Materials/Product_"+kind+"_"+source.name+".mat"; var m=AssetDatabase.LoadAssetAtPath<Material>(path); if(m!=null)return m;
        m=new Material(Shader.Find("Universal Render Pipeline/Lit")); var texture=source.HasProperty("_BaseMap")?source.GetTexture("_BaseMap"):source.HasProperty("_MainTex")?source.GetTexture("_MainTex"):null;
        if(texture!=null)m.SetTexture("_BaseMap",texture);
        m.SetColor("_BaseColor",kind==FactoryProductKind.PlasticBox?new Color(.08f,.48f,.68f):Color.white); m.SetFloat("_Smoothness",.28f);
        if(kind==FactoryProductKind.Can)m.SetFloat("_Metallic",.45f); AssetDatabase.CreateAsset(m,path); return m;
    }
    private static T Clone<T>(T source,Transform parent,string name,Vector3 position,float yaw) where T:Component
    { var g=UnityEngine.Object.Instantiate(source.gameObject,parent);g.name=name;g.transform.SetPositionAndRotation(position,Quaternion.Euler(0,yaw,0));return g.GetComponent<T>(); }
    private static Transform Mapped(Transform parent,string name,Transform original,Transform anchor,Transform clone)
    { return Point(parent,name,clone.TransformPoint(original.InverseTransformPoint(anchor.position)),clone.rotation*Quaternion.Inverse(original.rotation)*anchor.rotation); }
    private static Transform Point(Transform parent,string name,Vector3 position,Quaternion rotation)
    { var g=Group(parent,name);g.SetPositionAndRotation(position,rotation);return g; }
    private static Transform Group(Transform parent,string name) { var g=new GameObject(name);g.transform.SetParent(parent,false);return g.transform; }
    private static void References(SerializedProperty property,Transform[] values) {property.arraySize=values.Length;for(int i=0;i<values.Length;i++)property.GetArrayElementAtIndex(i).objectReferenceValue=values[i];}
    private static void Platform(Transform parent,string name,Vector3 gripCenter,float width,float depth,Material mat)
    { Box(parent,name,new Vector3(gripCenter.x,Surface-.018f,gripCenter.z),new Vector3(width,.036f,depth),mat);foreach(float x in new[]{-width*.38f,width*.38f})foreach(float z in new[]{-depth*.38f,depth*.38f})Box(parent,name+"_Leg",new Vector3(gripCenter.x+x,(Surface-.036f)*.5f,gripCenter.z+z),new Vector3(.035f,Surface-.036f,.035f),Mat("CellSteel")); }
    private static void Rail(Transform parent,string name,Vector3 start,Vector3 end,float width)
    {
        var g=Group(parent,name);g.position=(start+end)*.5f;g.rotation=Quaternion.LookRotation((end-start).normalized,Vector3.up);float length=Vector3.Distance(start,end);
        Box(g,"Belt",new Vector3(g.position.x,Surface-.009f,g.position.z),new Vector3(width,.018f,length+.03f),Mat("CellBelt"),g.rotation);
        foreach(float side in new[]{-1f,1f}) Box(g,"Guide",g.position+g.right*(side*(width*.5f+.015f))+Vector3.down*.043f,new Vector3(.018f,.035f,Mathf.Max(.03f,length-.15f)),Mat("CellSteel"),g.rotation);
        int count=Mathf.Max(1,Mathf.CeilToInt(length/1.1f));for(int i=0;i<=count;i++)foreach(float side in new[]{-1f,1f}){var p=Vector3.Lerp(start,end,(float)i/count)+g.right*(side*width*.38f);p.y=(Surface-.02f)*.5f;Box(g,"Leg",p,new Vector3(.035f,Surface-.02f,.035f),Mat("CellSteel"));}
    }
    private static void Box(Transform parent,string name,Vector3 position,Vector3 size,Material material,Quaternion? rotation=null)
    {var g=GameObject.CreatePrimitive(PrimitiveType.Cube);g.name=name;g.transform.SetParent(parent,false);g.transform.position=position;g.transform.rotation=rotation??Quaternion.identity;g.transform.localScale=size;UnityEngine.Object.DestroyImmediate(g.GetComponent<Collider>());g.GetComponent<MeshRenderer>().sharedMaterial=material;}
    private static void Label(Transform parent,string text,Vector3 position,Camera camera)
    {var g=Group(parent,"Label_"+text);g.position=position;g.rotation=camera.transform.rotation;var t=g.gameObject.AddComponent<TextMesh>();t.text=text;t.font=Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");t.fontSize=64;t.characterSize=.013f;t.anchor=TextAnchor.MiddleCenter;t.color=new Color(.7f,.9f,.95f);g.GetComponent<MeshRenderer>().sharedMaterial=t.font.material;}
    private static Material Mat(string name)=>AssetDatabase.LoadAssetAtPath<Material>("Assets/09.Materials/"+name+".mat");
    private static Material OwnMat(string name,Color color){string path="Assets/09.Materials/"+name+".mat";var m=AssetDatabase.LoadAssetAtPath<Material>(path);if(m==null){m=new Material(Shader.Find("Universal Render Pipeline/Lit"));m.SetColor("_BaseColor",color);AssetDatabase.CreateAsset(m,path);}return m;}
    private static void Require(bool value,string error){if(!value)throw new InvalidOperationException(error);}
}
