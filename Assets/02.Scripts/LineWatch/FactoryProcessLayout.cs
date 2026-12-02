using System;
using System.Collections.Generic;
using UnityEngine;

namespace LineWatch
{
    // One process: one supply robot, one classifier, and one terminal robot per product kind.
    // Authored equipment/station references; runtime control and ownership live elsewhere.
    public sealed class FactoryProcessLayout : MonoBehaviour
    {
        [Serializable]
        public sealed class Branch
        {
            [SerializeField] private FactoryProductKind kind;
            [SerializeField] private ScaraJointLab robot;
            [SerializeField] private Transform[] conveyorPoints;
            [SerializeField] private Transform[] storageSlots;
            [SerializeField] private Transform shippingExit;
            public FactoryProductKind Kind => kind;
            public ScaraJointLab Robot => robot;
            public IReadOnlyList<Transform> ConveyorPoints => conveyorPoints;
            public IReadOnlyList<Transform> StorageSlots => storageSlots;
            public Transform SortDrop => conveyorPoints[0];
            public Transform Pickup => conveyorPoints[conveyorPoints.Length - 1];
            public Transform ShippingExit => shippingExit;
        }

        [SerializeField] private ScaraJointLab supplyRobot;
        [SerializeField] private FanucJointLab classifier;
        [SerializeField] private Transform mainEntry;
        [SerializeField] private Transform classifierPickup;
        [SerializeField] private FactoryProduct[] initialStock;
        [SerializeField] private FactoryProduct[] productPrefabs;
        [SerializeField] private Branch[] branches;
        [SerializeField] private Transform receivingGate;
        [SerializeField] private Transform[] supplySlots;
        [SerializeField] private Material carrierMaterial;
        public ScaraJointLab SupplyRobot => supplyRobot;
        public FanucJointLab Classifier => classifier;
        public Transform MainEntry => mainEntry;
        public Transform ClassifierPickup => classifierPickup;
        public IReadOnlyList<FactoryProduct> InitialStock => initialStock;
        public IReadOnlyList<FactoryProduct> ProductPrefabs => productPrefabs;
        public IReadOnlyList<Branch> Branches => branches;
        public Transform ReceivingGate => receivingGate;
        public IReadOnlyList<Transform> SupplySlots => supplySlots;
        public Material CarrierMaterial => carrierMaterial;
        public Branch GetBranch(FactoryProductKind kind)
        {
            foreach(var branch in branches) if(branch.Kind==kind)return branch;
            return null;
        }
    }
}
