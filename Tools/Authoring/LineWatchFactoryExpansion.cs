using System;
using System.IO;
using System.Linq;
using LineWatch;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

// Editor-only authoring. Vendor meshes/materials are visual references; no vendor behaviours are instantiated.
// Original robot poses/grip frames stay fixed. Warehouse stock is decorative; outfeed endpoints connect own transport.
public static class LineWatchFactoryExpansion
{
    private const string ParcelPath = "Assets/03.Prefabs/FactoryParcel.prefab";
    private const float SurfaceDrop = .055f;

    public static object Build()
    {
        Require(!EditorApplication.isPlaying, "Build outside Play.");
        var scene = SceneManager.GetActiveScene();
        Require(scene.path == "Assets/01.Scenes/LineWatch.unity" && !scene.isDirty, "Preserve user scene/unsaved changes.");
        Directory.CreateDirectory("Logs/FactoryExpansion");
        if (!File.Exists("Logs/FactoryExpansion/before-scene.unity")) File.Copy(scene.path, "Logs/FactoryExpansion/before-scene.unity");
        var l = UnityEngine.Object.FindFirstObjectByType<LineWatchCellLayout>();
        var model = Find(l.transform, "Conveyor_ModelOnly");
        Require(model != null && model.GetComponentsInChildren<MonoBehaviour>(true).Length == 0, "Use the existing model-only conveyor.");
        int group = Undo.GetCurrentGroup(); Undo.SetCurrentGroupName("Expand LineWatch factory");
        var existing = l.transform.Find("Factory_Expansion");
        if (existing != null) Undo.DestroyObjectImmediate(existing.gameObject);
        var root = new GameObject("Factory_Expansion"); Undo.RegisterCreatedObjectUndo(root, "Factory expansion"); root.transform.SetParent(l.transform, false);
        var steel = Material("CellSteel"); var belt = Material("CellBelt"); var amber = Material("CellAmber");
        var navy = OwnMaterial("FactoryNavy", new Color(.065f,.10f,.14f), .25f);
        var yellow = OwnMaterial("FactorySafety", new Color(.95f,.67f,.10f), .18f);
        var wood = OwnMaterial("FactoryWood", new Color(.36f,.22f,.11f), .1f);
        var walkway = OwnMaterial("FactoryWalkway", new Color(.14f,.25f,.24f), .15f);
        var floor = Find(l.transform, "Floor"); Undo.RecordObject(floor, "Factory floor");
        floor.position = new Vector3(.7f,-.04f,-.60f); floor.localScale = new Vector3(9.6f,.08f,7.6f);

        var deck = Find(l.transform, "BeltDeck"); Undo.RecordObject(deck, "Long infeed");
        deck.position = l.InputStop.position + new Vector3(1.55f,-.012f-SurfaceDrop,0); deck.localScale = new Vector3(3.2f,.012f,.16f);
        Undo.RecordObject(model, "Lower infeed surface"); model.position = l.InputStop.position + new Vector3(.35f,-.116f-SurfaceDrop,0);
        for (int i=1;i<4;i++)
        {
            var copy = UnityEngine.Object.Instantiate(model.gameObject, root.transform); copy.name = "Infeed_ModelOnly_"+i;
            copy.transform.position = model.position + Vector3.right*(.8f*i);
        }
        foreach (var support in l.GetComponentsInChildren<Transform>(true).Where(t => t.name == "ConveyorSupport"))
        {
            Undo.RecordObject(support, "Infeed support height");
            support.position = new Vector3(support.position.x, (1.188f-SurfaceDrop)*.5f, support.position.z);
            support.localScale = new Vector3(support.localScale.x, 1.188f-SurfaceDrop, support.localScale.z);
        }
        for(int i=0;i<4;i++) Support(root.transform,"Infeed_Support_"+i,l.InputStop.position+new Vector3(.65f+i*.8f,-.012f-SurfaceDrop,0),.20f,steel);
        RailPair(root.transform,"Infeed_Guards",deck.position,Vector3.right,3.2f,.20f,steel);
        var guide=Find(l.transform,"InputStopGuide"); Undo.RecordObject(guide,"Parcel stop guide");
        guide.position=l.InputStop.position+new Vector3(-.046f,-.0335f,0); guide.localScale=new Vector3(.008f,.055f,.16f);

        foreach(var point in new[]{l.HandoffPoint,l.OutputA,l.OutputB})
        {
            var seat=Find(l.transform,point.name+"_Seat"); var stem=Find(l.transform,point.name+"_Stem");
            Undo.RecordObject(seat,"Parcel dock"); Undo.RecordObject(stem,"Parcel dock stem");
            seat.position=point.position+new Vector3(0,-.008f-SurfaceDrop,0); seat.localScale=new Vector3(.074f,.004f,.060f);
            stem.position=new Vector3(point.position.x,1.1225f,point.position.z); stem.localScale=new Vector3(.025f,.025f,.025f);
        }
        Conveyor(root.transform,"Outfeed_A_Visual",l.OutputA.position,new Vector3(1,0,-.45f).normalized,2.8f,steel,belt);
        Conveyor(root.transform,"Outfeed_B_Visual",l.OutputB.position,new Vector3(-1,0,-.20f).normalized,2.5f,steel,belt);
        var exitA=ExitPort(root.transform,"Outfeed_Exit_A",l.OutputA.position+new Vector3(1,0,-.45f).normalized*2.85f,new Vector3(1,0,-.45f).normalized,navy,yellow);
        var exitB=ExitPort(root.transform,"Outfeed_Exit_B",l.OutputB.position+new Vector3(-1,0,-.20f).normalized*2.55f,new Vector3(-1,0,-.20f).normalized,navy,yellow);

        Box(root.transform,"Operator_Walkway",new Vector3(.6f,.004f,1.55f),new Vector3(6.5f,.008f,.65f),walkway);
        foreach(float z in new[]{1.18f,1.92f}) Box(root.transform,"Walkway_Safety_Line",new Vector3(.6f,.012f,z),new Vector3(6.5f,.008f,.025f),yellow);
        for(int i=0;i<13;i++) Box(root.transform,"Walkway_Crossing",new Vector3(-2.3f+i*.48f,.014f,1.55f),new Vector3(.17f,.008f,.48f),yellow);
        foreach(float x in new[]{-2.7f,3.95f})
        {
            Box(root.transform,"Warehouse_Column",new Vector3(x,1.45f,-2.85f),new Vector3(.12f,2.9f,.12f),navy);
            Box(root.transform,"Column_Safety_Foot",new Vector3(x,.25f,-2.85f),new Vector3(.15f,.50f,.15f),yellow);
        }
        Box(root.transform,"Warehouse_Back_Beam",new Vector3(.625f,2.82f,-2.85f),new Vector3(6.77f,.16f,.14f),navy);
        Box(root.transform,"Warehouse_Back_Kerb",new Vector3(.625f,.20f,-2.93f),new Vector3(6.77f,.40f,.08f),steel);
        for(int i=0;i<7;i++)
        {
            float x=-.9f+i*.30f;
            Box(root.transform,"Cell_Fence_Post",new Vector3(x,.50f,-1.72f),new Vector3(.025f,1,.025f),yellow);
            if(i<6) for(int j=1;j<=4;j++) Box(root.transform,"Cell_Fence_Rail",new Vector3(x+.15f,j*.22f,-1.72f),new Vector3(.30f,.008f,.008f),navy);
        }
        var cartonSource=AssetDatabase.LoadAssetAtPath<GameObject>("Packages/io.realvirtual.starter/Assets/3DPrefabs/CartonBox.prefab");
        var cartonMesh=cartonSource.GetComponentInChildren<MeshFilter>(true).sharedMesh;
        var cartonMaterial=cartonSource.GetComponentInChildren<MeshRenderer>(true).sharedMaterial;
        for(int rack=0;rack<4;rack++)
        {
            Vector3 origin=rack<2 ? new Vector3(-2.05f+1.35f*rack,0,-2.35f) : new Vector3(1.65f+(rack-2)*1.35f,0,-3.35f);
            for(int side=0;side<2;side++) for(int depth=0;depth<2;depth++)
                Box(root.transform,"Rack_Post",origin+new Vector3((side-.5f)*1.05f,1.05f,(depth-.5f)*.50f),new Vector3(.045f,2.1f,.045f),navy);
            for(int level=0;level<3;level++)
            {
                float y=.15f+.65f*level;
                Box(root.transform,"Rack_Shelf",origin+new Vector3(0,y,0),new Vector3(1.15f,.04f,.60f),steel);
                Box(root.transform,"Rack_Safety_Front",origin+new Vector3(0,y,-.32f),new Vector3(1.15f,.06f,.025f),amber);
                for(int box=0;box<3;box++) Mesh(root.transform,"Storage_Carton_VisualOnly",cartonMesh,cartonMaterial,
                    origin+new Vector3((box-1)*.33f,y+.13f,0),new Vector3(.29f,.22f,.39f));
            }
        }
        for(int slat=0;slat<5;slat++) Box(root.transform,"Pallet_Slat",new Vector3(2.75f+slat*.10f,.12f,-2.25f),new Vector3(.075f,.045f,.65f),wood);
        for(int i=0;i<3;i++) Box(root.transform,"Pallet_Bearer",new Vector3(2.95f,.055f,-2.50f+i*.25f),new Vector3(.50f,.09f,.07f),wood);
        for(int row=0;row<2;row++) for(int col=0;col<2;col++) Mesh(root.transform,"Dispatch_Carton_VisualOnly",cartonMesh,cartonMaterial,
            new Vector3(2.82f+col*.27f,.25f,-2.38f+row*.29f),new Vector3(.25f,.22f,.27f));
        foreach(float x in new[]{-3.7f,5.15f}) Box(root.transform,"Factory_Outer_Column",new Vector3(x,1.65f,-4.05f),new Vector3(.14f,3.3f,.14f),navy);
        Box(root.transform,"Factory_Outer_Beam",new Vector3(.725f,3.22f,-4.05f),new Vector3(8.99f,.16f,.14f),navy);
        Box(root.transform,"Rear_Service_Walkway",new Vector3(.7f,.005f,-3.95f),new Vector3(8.5f,.01f,.45f),walkway);
        for(int i=0;i<3;i++)
        {
            var cabinet=Box(root.transform,"Utility_Cabinet_VisualOnly",new Vector3(4.6f,.68f,-2.6f+i*.48f),new Vector3(.38f,1.35f,.40f),steel);
            Box(root.transform,"Cabinet_Door_VisualOnly",cabinet.transform.position+new Vector3(-.20f,.02f,0),new Vector3(.015f,1.15f,.32f),navy);
        }
        for(int i=0;i<3;i++) Box(root.transform,"Dispatch_Bay_Marking",new Vector3(3.9f+i*.45f,.015f,-.55f),new Vector3(.025f,.01f,2.8f),yellow);

        var parcel=CreateParcel(cartonMesh,cartonMaterial,amber);
        var layoutFields=new SerializedObject(l); layoutFields.FindProperty("productPrefab").objectReferenceValue=parcel.GetComponent<GrippableItem>(); layoutFields.ApplyModifiedProperties();
        layoutFields.FindProperty("outputAExit").objectReferenceValue=exitA;
        layoutFields.FindProperty("outputBExit").objectReferenceValue=exitB; layoutFields.ApplyModifiedProperties();
        var tracker=l.GetComponent<CellProductTracker>(); var trackerFields=new SerializedObject(tracker);
        var old=(GrippableItem)trackerFields.FindProperty("initialProduct").objectReferenceValue;
        var product=(GameObject)PrefabUtility.InstantiatePrefab(parcel,old.transform.parent);
        Undo.RegisterCreatedObjectUndo(product,"Replace sample with parcel"); product.name="Parcel_A_Initial";
        product.transform.SetPositionAndRotation(old.transform.position,old.transform.rotation);
        trackerFields.FindProperty("initialProduct").objectReferenceValue=product.GetComponent<GrippableItem>(); trackerFields.ApplyModifiedProperties();
        Undo.DestroyObjectImmediate(old.gameObject);

        var camera=Camera.main; Undo.RecordObject(camera,"Factory camera"); Undo.RecordObject(camera.transform,"Factory camera");
        camera.transform.position=new Vector3(5.8f,4.7f,6.1f); camera.transform.LookAt(new Vector3(.6f,1.1f,-.25f));
        camera.orthographicSize=3.1f; camera.backgroundColor=new Color(.035f,.05f,.065f);
        foreach(var label in l.GetComponentsInChildren<TextMesh>(true))
        {
            Undo.RecordObject(label,"Factory labels"); Undo.RecordObject(label.transform,"Factory labels");
            label.transform.rotation=camera.transform.rotation;
            if(label.gameObject.name=="Label_SCARA-01") label.transform.position=l.Scara.transform.position+new Vector3(0,.65f,.08f);
            else if(label.gameObject.name=="Label_FANUC-01") label.transform.position=l.Fanuc.transform.position+new Vector3(-.15f,1.75f,0);
            else if(label.gameObject.name=="Label_INFEED") label.transform.position=l.InputStop.position+new Vector3(2.5f,.22f,0);
            else if(label.gameObject.name=="Label_OUT A") label.transform.position=exitA.position+Vector3.up*.25f;
            else if(label.gameObject.name=="Label_OUT B") label.transform.position=exitB.position+Vector3.up*.25f;
            else if(label.gameObject.name=="Label_HANDOFF") label.transform.position=new Vector3(0,1.52f,.10f);
        }
        Box(root.transform,"Line_Header_Board",new Vector3(.15f,2.35f,-2.82f),new Vector3(2.35f,.45f,.08f),navy);
        Text(root.transform,"Line_Header","LINEWATCH  /  CELL 01",new Vector3(.15f,2.36f,-2.74f),.02f,Color.white,camera);
        Text(root.transform,"Storage_Sign","MATERIAL STORAGE",new Vector3(-1.4f,2.15f,-2.2f),.014f,Color.white,camera);
        var fill=new GameObject("Factory_Fill_Light"); fill.transform.SetParent(root.transform,false); var light=fill.AddComponent<Light>();
        light.type=LightType.Directional; light.intensity=.4f; light.color=new Color(.75f,.85f,1); fill.transform.rotation=Quaternion.Euler(45,130,0);
        FitCamera(camera,l.transform);
        Undo.CollapseUndoOperations(group); EditorSceneManager.MarkSceneDirty(scene); AssetDatabase.SaveAssets();
        Require(EditorSceneManager.SaveScene(scene),"Scene save failed.");
        return new { applied=true, floorMetres=new[]{9.6f,7.6f}, infeedLengthMetres=3.2f, oldInfeedLengthMetres=.8f,
            parcelPrefab=ParcelPath, parcelBodyMetres=new[]{.07f,.055f,.055f}, gripFramesUnchanged=true,
            modelOnlyVendorScripts=0, scene=scene.path };
    }

    public static object BuildOperations()
    {
        Build();
        var scene=SceneManager.GetActiveScene(); var l=UnityEngine.Object.FindFirstObjectByType<LineWatchCellLayout>();
        foreach(var a in l.GetComponentsInChildren<RotaryAxis>(true))
        {
            float before=a.transform.IsChildOf(l.Scara.transform)?90:60, desired=before*2;
            Require(a.SpeedDegreesPerSecond==before || a.SpeedDegreesPerSecond==desired,"Unexpected axis profile: "+a.name);
            var fields=new SerializedObject(a);fields.FindProperty("speedDegreesPerSecond").floatValue=desired;fields.ApplyModifiedProperties();
        }
        var slide=new SerializedObject(l.Scara.Axis3);slide.FindProperty("speedMetresPerSecond").floatValue=.3f;slide.ApplyModifiedProperties();
        const string fontPath="Assets/05.UI/FactoryKorean.asset";
        var fontAsset=AssetDatabase.LoadAssetAtPath<UnityEngine.TextCore.Text.FontAsset>(fontPath);
        if(fontAsset==null)
        {
            var font=AssetDatabase.LoadAssetAtPath<Font>("Assets/05.UI/Fonts/NanumGothic-Regular.ttf");
            fontAsset=UnityEngine.TextCore.Text.FontAsset.CreateFontAsset(font,48,6,UnityEngine.TextCore.LowLevel.GlyphRenderMode.SDFAA,1024,1024,UnityEngine.TextCore.Text.AtlasPopulationMode.Dynamic,true);
            fontAsset.name="FactoryKorean";AssetDatabase.CreateAsset(fontAsset,fontPath);
            AssetDatabase.AddObjectToAsset(fontAsset.material,fontAsset);
            foreach(var texture in fontAsset.atlasTextures) AssetDatabase.AddObjectToAsset(texture,fontAsset);
        }
        const string panelPath="Assets/05.UI/FactoryPanel.asset";
        var panel=AssetDatabase.LoadAssetAtPath<UnityEngine.UIElements.PanelSettings>(panelPath);
        if(panel==null){panel=ScriptableObject.CreateInstance<UnityEngine.UIElements.PanelSettings>();AssetDatabase.CreateAsset(panel,panelPath);}
        panel.scaleMode=UnityEngine.UIElements.PanelScaleMode.ScaleWithScreenSize;panel.referenceResolution=new Vector2Int(1440,810);panel.match=.5f;panel.sortingOrder=20;
        panel.themeStyleSheet=AssetDatabase.LoadAssetAtPath<UnityEngine.UIElements.ThemeStyleSheet>("Assets/05.UI/FactoryTheme.tss");EditorUtility.SetDirty(panel);
        var doc=l.GetComponent<UnityEngine.UIElements.UIDocument>(); if(doc==null)doc=Undo.AddComponent<UnityEngine.UIElements.UIDocument>(l.gameObject);
        var ui=new SerializedObject(doc);ui.FindProperty("m_PanelSettings").objectReferenceValue=panel;
        ui.FindProperty("sourceAsset").objectReferenceValue=AssetDatabase.LoadAssetAtPath<UnityEngine.UIElements.VisualTreeAsset>("Assets/05.UI/FactoryOperations.uxml");ui.ApplyModifiedProperties();
        if(l.GetComponent<CellIncidentDirector>()==null)Undo.AddComponent<CellIncidentDirector>(l.gameObject);
        var hud=l.GetComponent<FactoryOperationsHud>();if(hud==null)hud=Undo.AddComponent<FactoryOperationsHud>(l.gameObject);
        var hudFields=new SerializedObject(hud);hudFields.FindProperty("interfaceFont").objectReferenceValue=fontAsset;hudFields.ApplyModifiedProperties();
        var demo=new SerializedObject(l.GetComponent<CellPlayDemo>());demo.FindProperty("runOnPlay").boolValue=true;demo.FindProperty("continuous").boolValue=true;demo.FindProperty("residentProducts").intValue=8;demo.ApplyModifiedProperties();
        AssetDatabase.SaveAssets();EditorSceneManager.MarkSceneDirty(scene);Require(EditorSceneManager.SaveScene(scene),"Operations save failed.");
        return new { applied=true, floor=new[]{9.6f,7.6f}, speedFromOriginal=6, ui=true, residentTarget=8, incidentSeconds=120 };
    }

    private static GameObject CreateParcel(UnityEngine.Mesh mesh, UnityEngine.Material material, UnityEngine.Material tabMaterial)
    {
        var content=PrefabUtility.LoadPrefabContents("Assets/03.Prefabs/HandoffTrialPart.prefab");
        try
        {
            content.name="FactoryParcel";
            var collider=content.GetComponent<BoxCollider>(); collider.center=new Vector3(0,-.0275f,0); collider.size=new Vector3(.07f,.067f,.055f);
            var tab=content.transform.Find("Visual"); tab.name="Grip_Tab"; tab.GetComponent<MeshRenderer>().sharedMaterial=tabMaterial;
            Mesh(content.transform,"Carton_ModelOnly",mesh,material,new Vector3(0,-.0335f,0),new Vector3(.07f,.055f,.055f),true);
            var result=PrefabUtility.SaveAsPrefabAsset(content,ParcelPath); Require(result!=null,"Parcel save failed."); return result;
        }
        finally { PrefabUtility.UnloadPrefabContents(content); }
    }
    private static void Conveyor(Transform parent,string name,Vector3 anchor,Vector3 direction,float length,Material steel,Material belt)
    {
        var root=new GameObject(name); root.transform.SetParent(parent,false);
        Vector3 centre=anchor+direction*(.05f+length*.5f)-Vector3.up*(.012f+SurfaceDrop);
        var deck=Box(root.transform,"Belt_VisualOnly",centre,new Vector3(length,.012f,.12f),belt);
        deck.name="Outfeed_Belt"; deck.AddComponent<BoxCollider>();
        deck.transform.rotation=Quaternion.FromToRotation(Vector3.right,direction);
        RailPair(root.transform,"Guard",centre,direction,length,.16f,steel);
        for(int i=0;i<4;i++) Support(root.transform,"Support",anchor+direction*(.15f+i*(length-.2f)/3)-Vector3.up*(.012f+SurfaceDrop),.18f,steel,direction);
    }
    private static Transform ExitPort(Transform parent,string name,Vector3 end,Vector3 direction,Material steel,Material safety)
    {
        var port=new GameObject(name);port.transform.SetParent(parent,false);port.transform.position=end;
        var across=Vector3.Cross(Vector3.up,direction).normalized;
        foreach(float side in new[]{-.5f,.5f})
        {
            var wall=Box(port.transform,"Receiving_Port_Side",end+across*(.20f*side)-Vector3.up*.025f,new Vector3(.25f,.18f,.025f),steel);
            wall.transform.rotation=Quaternion.FromToRotation(Vector3.right,direction);
        }
        var roof=Box(port.transform,"Receiving_Port_Hood",end+Vector3.up*.065f,new Vector3(.26f,.025f,.23f),steel);
        roof.transform.rotation=Quaternion.FromToRotation(Vector3.right,direction);
        var stripe=Box(port.transform,"Receiving_Port_Safety",end+Vector3.up*.082f,new Vector3(.035f,.01f,.23f),safety);
        stripe.transform.rotation=roof.transform.rotation;
        return port.transform;
    }
    private static void Support(Transform p,string name,Vector3 top,float width,Material material,Vector3 direction=default)
    {
        if(direction==Vector3.zero)direction=Vector3.right; Vector3 across=Vector3.Cross(Vector3.up,direction).normalized;
        foreach(float side in new[]{-.5f,.5f}) Box(p,name+"_Leg",new Vector3(top.x,top.y*.5f,top.z)+across*(width*side),new Vector3(.025f,top.y,.025f),material);
        var brace=Box(p,name+"_Brace",new Vector3(top.x,.25f,top.z),new Vector3(.02f,.02f,width),material);
        brace.transform.rotation=Quaternion.FromToRotation(Vector3.right,direction);
    }
    private static void RailPair(Transform p,string name,Vector3 centre,Vector3 direction,float length,float width,Material mat)
    {
        var across=Vector3.Cross(Vector3.up,direction).normalized;
        foreach(float side in new[]{-.5f,.5f})
        { var rail=Box(p,name,centre+across*(width*side)+Vector3.up*.025f,new Vector3(length,.035f,.016f),mat); rail.transform.rotation=Quaternion.FromToRotation(Vector3.right,direction); }
    }
    private static GameObject Box(Transform p,string name,Vector3 position,Vector3 size,Material material)
    {
        var go=GameObject.CreatePrimitive(PrimitiveType.Cube); go.name=name; go.transform.SetParent(p,false); go.transform.position=position; go.transform.localScale=size;
        UnityEngine.Object.DestroyImmediate(go.GetComponent<Collider>()); go.GetComponent<MeshRenderer>().sharedMaterial=material; return go;
    }
    private static void Mesh(Transform p,string name,UnityEngine.Mesh mesh,Material material,Vector3 centre,Vector3 size,bool local=false)
    {
        var go=new GameObject(name);go.transform.SetParent(p,false); go.AddComponent<MeshFilter>().sharedMesh=mesh;go.AddComponent<MeshRenderer>().sharedMaterial=material;
        go.transform.localScale=new Vector3(size.x/mesh.bounds.size.x,size.y/mesh.bounds.size.y,size.z/mesh.bounds.size.z);
        var offset=Vector3.Scale(mesh.bounds.center,go.transform.localScale);
        if(local)go.transform.localPosition=centre-offset;else go.transform.position=centre-offset;
    }
    private static void Text(Transform p,string name,string value,Vector3 position,float size,Color colour,Camera camera)
    {
        var go=new GameObject(name);go.transform.SetParent(p,false);go.transform.position=position;go.transform.rotation=camera.transform.rotation;
        var text=go.AddComponent<TextMesh>();text.font=Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");text.text=value;text.characterSize=size;text.fontSize=64;
        text.anchor=TextAnchor.MiddleCenter;text.alignment=TextAlignment.Center;text.color=colour;go.GetComponent<MeshRenderer>().sharedMaterial=text.font.material;
    }
    private static Transform Find(Transform root,string name)=>root.GetComponentsInChildren<Transform>(true).FirstOrDefault(t=>t.name==name);
    private static Material Material(string name)=>AssetDatabase.LoadAssetAtPath<Material>("Assets/09.Materials/"+name+".mat");
    private static Material OwnMaterial(string name,Color colour,float smoothness)
    {
        string path="Assets/09.Materials/"+name+".mat";var mat=AssetDatabase.LoadAssetAtPath<Material>(path);
        if(mat==null){mat=new Material(Shader.Find("Universal Render Pipeline/Lit"));AssetDatabase.CreateAsset(mat,path);}
        mat.SetColor("_BaseColor",colour);mat.SetFloat("_Smoothness",smoothness);return mat;
    }
    private static void FitCamera(Camera camera,Transform root)
    {
        // Fit the full factory with a small border at the reference 16:9 aspect.
        float minX=float.PositiveInfinity,minY=minX,maxX=float.NegativeInfinity,maxY=maxX;
        foreach(var renderer in root.GetComponentsInChildren<Renderer>())
        {
            var b=renderer.bounds;
            for(int i=0;i<8;i++)
            {
                var p=b.center+Vector3.Scale(b.extents,new Vector3((i&1)==0?-1:1,(i&2)==0?-1:1,(i&4)==0?-1:1))-camera.transform.position;
                float x=Vector3.Dot(p,camera.transform.right),y=Vector3.Dot(p,camera.transform.up);
                minX=Mathf.Min(minX,x);maxX=Mathf.Max(maxX,x);minY=Mathf.Min(minY,y);maxY=Mathf.Max(maxY,y);
            }
        }
        camera.transform.position+=camera.transform.right*((minX+maxX)*.5f)+camera.transform.up*((minY+maxY)*.5f);
        camera.orthographicSize=Mathf.Max((maxY-minY)*.5f,(maxX-minX)*.5f/(16f/9f))*1.04f;
    }
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
}
