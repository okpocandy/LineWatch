using UnityEngine;

namespace LineWatch
{
    public enum FactoryProductKind { Carton, PlasticBox, Can }

    // Product appearance/category only. IDs belong to the tracker; physical ownership belongs to GrippableItem.
    [RequireComponent(typeof(GrippableItem))]
    public sealed class FactoryProduct : MonoBehaviour
    {
        [SerializeField] private FactoryProductKind kind;
        public FactoryProductKind Kind => kind;
        public ProductDestination Destination => DestinationFor(kind);
        public static ProductDestination DestinationFor(FactoryProductKind value)=>value==FactoryProductKind.Carton?ProductDestination.A:
            value==FactoryProductKind.PlasticBox?ProductDestination.B:ProductDestination.C;
        public GrippableItem Item => GetComponent<GrippableItem>();
    }
}
