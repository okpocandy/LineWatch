using UnityEngine;

namespace LineWatch
{
    // One bounded logistics cycle after the initial batch. Calls domain APIs, never UI callbacks.
    [DefaultExecutionOrder(700)]
    public sealed class FactoryMaterialDemo : MonoBehaviour
    {
        private FactoryProcessController controller;
        private int stage;
        private bool issuing;
        public bool ManualControl {get;private set;}
        public bool Finished=>stage==3;
        public string LastError {get;private set;}
        public bool IsAutomatic=>isActiveAndEnabled && !ManualControl && stage>=0 && !Finished && controller!=null && controller.IsBatch;
        internal void OperatorCommandAccepted(){if(!issuing)ManualControl=true;}
        private void Awake()=>controller=GetComponent<FactoryProcessController>();
        private void Update()
        {
            if(!IsAutomatic || controller.IsFaulted || !controller.Completed)return;
            issuing=true;
            try
            {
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
