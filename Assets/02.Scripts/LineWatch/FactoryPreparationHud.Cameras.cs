using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UIElements;

namespace LineWatch
{
    public sealed partial class FactoryPreparationHud
    {
        private static readonly string[] EquipmentIds={"S01","F01","S02","S03","S04","RECEIVING","MAIN","BRANCH-A","BRANCH-B","BRANCH-C","SHIPPING-A","SHIPPING-B","SHIPPING-C"};
        private static readonly string[] EquipmentLabels={"S01 / 공급","F01 / 분류","S02 / A 팔레트 적재","S03 / B 선반 적재","S04 / C 트레이 적재","입고 / 매거진","주 컨베이어","A 분기 컨베이어","B 분기 컨베이어","C 분기 컨베이어","A 출하","B 출하","C 출하"};
        private static readonly string[] CameraLabels=new[]{"전체 공정"}.Concat(EquipmentLabels).ToArray();
        private DropdownField cameraSelection;
        private int selectedCameraView;
        private bool cameraNeedsFit;

        public void SetCameraView(int view)
        {
            if(view<0 || view>=CameraLabels.Length)return;
            selectedCameraView=view;cameraNeedsFit=true;
            cameraSelection?.SetValueWithoutNotify(CameraLabels[view]);UpdateDashboardCamera();
        }

        // Read-only framing calculation, shared by the viewport and domain verification.
        public bool TryGetCameraShot(int view,float aspect,out Vector3 position,out Quaternion rotation,out float size)
        {
            position=Vector3.zero;rotation=Quaternion.identity;size=0;
            if(view<0 || view>=CameraLabels.Length || aspect<=0 || float.IsNaN(aspect) || float.IsInfinity(aspect))return false;
            // User-authored overview; viewport changes must not replace these Inspector values.
            if(view==0){position=new Vector3(-.275f,16.95f,-12.6f);rotation=Quaternion.Euler(55,0,0);size=3.9f;return true;}
            var layout=GetComponent<FactoryProcessLayout>();var points=new List<Vector3>();
            {
                string id=EquipmentIds[view-1];int robot=System.Array.IndexOf(RobotIds,id);
                if(robot==0){AddRobotPoints(points,layout.SupplyRobot.transform);AddStations(points,layout.SupplySlots);AddStation(points,layout.MainEntry);}
                else if(robot==1){AddRobotPoints(points,layout.Classifier.transform);AddStation(points,layout.ClassifierPickup);foreach(var b in layout.Branches)AddStation(points,b.SortDrop);}
                else if(robot>=2){var b=layout.Branches[robot-2];AddRobotPoints(points,b.Robot.transform);AddStation(points,b.Pickup);AddStations(points,b.StorageSlots);}
                else if(id=="RECEIVING"){AddStation(points,layout.ReceivingGate);AddStations(points,layout.SupplySlots);}
                else if(id=="MAIN"){AddStation(points,layout.MainEntry);AddStation(points,layout.ClassifierPickup);}
                else
                {
                    int index=id[id.Length-1]-'A';var b=layout.Branches[index];
                    if(id.StartsWith("BRANCH"))AddStations(points,b.ConveyorPoints);
                    else {AddStations(points,b.StorageSlots);AddStation(points,b.ShippingExit);}
                }
            }
            if(points.Count==0)return false;
            rotation=Quaternion.Euler(38,-25,0);
            var inverse=Quaternion.Inverse(rotation);var min=Vector3.positiveInfinity;var max=Vector3.negativeInfinity;
            foreach(var point in points){var local=inverse*point;min=Vector3.Min(min,local);max=Vector3.Max(max,local);}
            // Reserve space above the process for the camera selector and below for the live caption.
            float usableHeight=.82f;
            size=Mathf.Max(.55f,Mathf.Max((max.y-min.y)/usableHeight,(max.x-min.x)/aspect)*.54f);
            var center=(min+max)*.5f;center.y+=size*.04f;
            position=rotation*center-rotation*Vector3.forward*20;return true;
        }
        private static void AddStation(List<Vector3> points,Transform station)
        {
            if(station==null)return;
            var p=station.position;
            points.Add(p+new Vector3(-.18f,-.12f,-.18f));points.Add(p+new Vector3(.18f,.35f,.18f));
            points.Add(p+new Vector3(-.18f,.35f,.18f));points.Add(p+new Vector3(.18f,-.12f,-.18f));
        }
        private static void AddStations(List<Vector3> points,IReadOnlyList<Transform> stations)
        {foreach(var station in stations)AddStation(points,station);}
        private static void AddRobotPoints(List<Vector3> points,Transform robot)
        {
            // Include the fixed reach envelope so pausing a moving arm never changes its framing.
            var p=robot.position;var bounds=new Bounds(p+Vector3.up*.6f,new Vector3(1.5f,1.6f,1.5f));
            foreach(var renderer in robot.GetComponentsInChildren<Renderer>())
                if(!(renderer is ParticleSystemRenderer) && renderer.GetComponent<TextMesh>()==null)bounds.Encapsulate(renderer.bounds);
            var min=bounds.min;var max=bounds.max;
            for(int x=0;x<2;x++)for(int y=0;y<2;y++)for(int z=0;z<2;z++)points.Add(new Vector3(x==0?min.x:max.x,y==0?min.y:max.y,z==0?min.z:max.z));
        }
    }
}
