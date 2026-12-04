using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.UIElements;

namespace LineWatch
{
    // Opt-in observation of the ordinary release Player; never issues a process or UI command.
    [DefaultExecutionOrder(1000)]
    public sealed class FactoryPlayerCheck : MonoBehaviour
    {
        private const string ReportArgument="--lw-player-check";
        private FactoryProcessController controller;
        private CellProductTracker tracker;
        private double started;
        private string reportPath;
        private bool sawRunning,captured,finished;
        private int peakJobs,errors,gcBefore;
        private readonly List<float> frameMilliseconds=new List<float>();
        private readonly List<string> errorMessages=new List<string>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if(Application.isEditor || !Environment.GetCommandLineArgs().Contains(ReportArgument))return;
            new GameObject("FactoryPlayerCheck").AddComponent<FactoryPlayerCheck>();
        }
        private void Awake()=>Application.logMessageReceived+=OnLog;
        private void OnDestroy()=>Application.logMessageReceived-=OnLog;
        private void Start()
        {
            var args=Environment.GetCommandLineArgs();int option=Array.IndexOf(args,ReportArgument);
            if(option+1>=args.Length){Application.Quit(2);return;}
            reportPath=Path.GetFullPath(args[option+1]);Directory.CreateDirectory(Path.GetDirectoryName(reportPath));
            controller=FindFirstObjectByType<FactoryProcessController>();tracker=controller!=null?controller.GetComponent<CellProductTracker>():null;
            started=Time.realtimeSinceStartupAsDouble;gcBefore=GC.CollectionCount(0);
        }
        private void OnLog(string message,string stack,LogType type)
        {
            if(type!=LogType.Error && type!=LogType.Exception && type!=LogType.Assert)return;
            errors++;if(errorMessages.Count<3)errorMessages.Add(message);
        }
        private void Update()
        {
            if(finished)return;
            double elapsed=Time.realtimeSinceStartupAsDouble-started;
            if(controller!=null){sawRunning|=controller.State==CellRunState.Running;peakJobs=Math.Max(peakJobs,controller.ActiveJobCount);}
            if(elapsed>=3 && frameMilliseconds.Count<12000)frameMilliseconds.Add(Time.unscaledDeltaTime*1000);
            if(elapsed>=5 && !captured){captured=true;ScreenCapture.CaptureScreenshot(Path.ChangeExtension(reportPath,"png"));}
            if(elapsed>=20 || controller==null || tracker==null || controller.IsFaulted)Finish(elapsed);
        }
        private void Finish(double elapsed)
        {
            finished=true;Application.logMessageReceived-=OnLog;
            var root=controller!=null?controller.GetComponent<UIDocument>()?.rootVisualElement:null;
            int equipmentRows=root?.Query<Button>(className:"factory-equipment-row").ToList().Count??0;
            int productRows=root?.Query(className:"factory-product-row").ToList().Count??0;
            bool uiReady=equipmentRows==13 && productRows==18 && root?.Q("condition-plot")!=null;
            bool passed=controller!=null && tracker!=null && elapsed>=20 && sawRunning && peakJobs>0 && tracker.Count==18 && tracker.FactoryUncertainCount==0 && !controller.IsFaulted && errors==0 && uiReady;
            frameMilliseconds.Sort();float? mean=frameMilliseconds.Count>0?frameMilliseconds.Average():(float?)null;
            var report=new {passed,unity=Application.unityVersion,buildGuid=Application.buildGUID,development=Debug.isDebugBuild,
                scene=UnityEngine.SceneManagement.SceneManager.GetActiveScene().path,seconds=elapsed,screen=new[]{Screen.width,Screen.height},
                state=controller?.State.ToString(),sawRunning,peakJobs,registered=tracker?.Count,completed=tracker?.FactoryCompletedCount,resident=tracker?.FactoryResidentCount,
                uncertain=tracker?.FactoryUncertainCount,equipmentRows,productRows,uiReady,errors,errorMessages,
                frames=new {samples=frameMilliseconds.Count,meanMilliseconds=mean,meanFps=mean>0?1000/mean:null,
                    p95Milliseconds=frameMilliseconds.Count>0?frameMilliseconds[(int)((frameMilliseconds.Count-1)*.95f)]:(float?)null,
                    unityAllocatedBytes=Profiler.GetTotalAllocatedMemoryLong(),gen0Collections=GC.CollectionCount(0)-gcBefore,
                    scope="20-second startup check; 3-second warmup. Unscaled frame time includes waits. Not a GPU or long-run benchmark."},
                faultReason=controller?.LastError,uiInputInjected=false};
            File.WriteAllText(reportPath,JsonConvert.SerializeObject(report,Formatting.Indented));Application.Quit(passed?0:1);
        }
    }
}
