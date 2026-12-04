using UnityEngine;

namespace LineWatch
{
    // Repeat physical batch logistics; retain the earlier bounded demo when continuous operation is disabled.
    [DefaultExecutionOrder(700)]
    public sealed class FactoryMaterialDemo : MonoBehaviour
    {
        private FactoryProcessController controller;
        private int stage;
        private bool issuing;
        [SerializeField] private bool continuousOperation=true;
        public bool ContinuousOperation=>continuousOperation;
        public bool ManualControl {get;private set;}
        public bool Finished=>!continuousOperation && stage==3;
        public string LastError {get;private set;}
        public bool IsAutomatic=>isActiveAndEnabled && !ManualControl && stage>=0 && !Finished && controller!=null && controller.IsBatch;
        internal void OperatorCommandAccepted(CellRunCommand? command=null)
        {
            if(issuing)return;
            if(continuousOperation && (command==CellRunCommand.Start || command==CellRunCommand.Resume)){ManualControl=false;stage=0;LastError=null;return;}
            if(continuousOperation && command==CellRunCommand.Pause)return;
            ManualControl=true;
        }
        private void Awake()=>controller=GetComponent<FactoryProcessController>();
        private void Update()
        {
            if(!IsAutomatic || controller.IsFaulted || !controller.Completed)return;
            issuing=true;
            try
            {
                if(continuousOperation)
                {
                    foreach(var destination in new[]{ProductDestination.A,ProductDestination.B,ProductDestination.C})
                        if(controller.CanRequestShipment(destination,out _))
                        {if(!controller.TryRequestShipment(destination,out var shippingError)){LastError=shippingError;stage=-1;}return;}
                    if(!controller.TryRequestBatchRefill(out var refillError)){LastError=refillError;stage=-1;}
                    return;
                }
                if(stage==0)
                {
                    if(!controller.TryRequestShipment(ProductDestination.A,out var error)){LastError=error;stage=-1;return;}
                    stage=1;
                }
                else if(stage==1)
                {
                    if(!controller.TryRequestRefill(FactoryProductKind.Carton,out var error)){LastError=error;stage=-1;return;}
                    stage=2;
                }
                else stage=3;
            }
            finally{issuing=false;}
        }
    }
}
