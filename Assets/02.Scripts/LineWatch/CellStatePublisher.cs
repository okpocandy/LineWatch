using System;
using System.Text;
using System.Linq;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.Networking;

namespace LineWatch
{
    // Reads on the main thread; HTTP completion never changes cell/product/robot state.
    [DefaultExecutionOrder(400)]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(CellRunController), typeof(CellProductTracker))]
    public sealed class CellStatePublisher : MonoBehaviour
    {
        [SerializeField] private string serverUrl = "http://127.0.0.1:5080";
        [SerializeField] private string cellId = "LineWatchCell";
        private const double IntervalSeconds = .2;
        private const int TimeoutSeconds = 2;
        private CellRunController cell;
        private CellProductTracker tracker;
        private LineWatchCellLayout layout;
        private RobotWaypointSequence scaraSequence, fanucSequence;
        private RobotGripper scaraGripper, fanucGripper;
        private UnityWebRequest request;
        private double nextSendAt;

        public string ServerUrl => serverUrl;
        public string CellId => cellId;
        public bool IsSending => request != null;
        public int SuccessfulPosts { get; private set; }
        public int FailedPosts { get; private set; }
        public long LastResponseCode { get; private set; }
        public string LastError { get; private set; }

        private void Awake()
        {
            cell = GetComponent<CellRunController>(); tracker = GetComponent<CellProductTracker>();
            layout = GetComponent<LineWatchCellLayout>();
            if (layout == null) return;
            if (layout.Scara != null)
            {
                scaraSequence = layout.Scara.GetComponent<RobotWaypointSequence>();
                scaraGripper = layout.Scara.GetComponent<RobotGripper>();
            }
            if (layout.Fanuc != null)
            {
                fanucSequence = layout.Fanuc.GetComponent<RobotWaypointSequence>();
                fanucGripper = layout.Fanuc.GetComponent<RobotGripper>();
            }
        }

        private void OnEnable() => nextSendAt = 0;

        private void LateUpdate()
        {
            if (request != null)
            {
                if (!request.isDone) return;
                LastResponseCode = request.responseCode;
                if (request.result == UnityWebRequest.Result.Success)
                { SuccessfulPosts++; LastError = null; }
                else { FailedPosts++; LastError = request.error; }
                request.Dispose(); request = null;
            }
            double now = Time.realtimeSinceStartupAsDouble;
            if (now < nextSendAt) return;
            nextSendAt = now + IntervalSeconds; // No backlog or overlapping requests after a slow response.
            if (!TryCapture(out var snapshot, out var error)) { LastError = error; return; }
            if (!Uri.TryCreate(serverUrl, UriKind.Absolute, out var uri) ||
                (uri.Scheme != "http" && uri.Scheme != "https") ||
                string.IsNullOrWhiteSpace(cellId) || cellId != cellId.Trim())
            { LastError = "서버 HTTP 주소와 셀 ID를 확인하세요."; return; }
            try
            {
                request = new UnityWebRequest(serverUrl.TrimEnd('/') + "/api/cells/" + Uri.EscapeDataString(cellId) + "/state", "POST");
                request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(snapshot)));
                request.downloadHandler = new DownloadHandlerBuffer();
                request.timeout = TimeoutSeconds;
                request.SetRequestHeader("Content-Type", "application/json");
                request.SendWebRequest();
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException)
            {
                FailedPosts++; LastResponseCode = 0; LastError = ex.Message;
                DisposeRequest();
            }
        }

        private bool TryCapture(out Snapshot snapshot, out string error)
        {
            snapshot = null; error = null;
            if (cell == null || tracker == null || layout == null || !cell.isActiveAndEnabled || !tracker.isActiveAndEnabled ||
                scaraSequence == null || fanucSequence == null || scaraGripper == null || fanucGripper == null)
            { error = "셀 상태 전송에 필요한 구성요소가 없습니다."; return false; }
            snapshot = new Snapshot
            {
                state = cell.State.ToString(), faultReason = cell.FaultReason,
                handoffProductId = tracker.HandoffProductId,
                products = ReadProducts(),
                robots = new[]
                {
                    ReadRobot(layout.ScaraId, "SCARA", scaraSequence, scaraGripper, ReadScara(layout.Scara)),
                    ReadRobot(layout.FanucId, "FANUC", fanucSequence, fanucGripper, ReadFanuc(layout.Fanuc))
                }
            };
            return true;
        }

        private static RobotSnapshot ReadRobot(string id, string kind, RobotWaypointSequence sequence, RobotGripper gripper, KinematicsSnapshot kinematics)
            => new RobotSnapshot { id = id, kind = kind, state = sequence.State.ToString(), step = sequence.StepName,
                heldProductId = gripper.HeldItem != null && gripper.HeldItem.Owner == gripper ? gripper.HeldItem.ProductId : null, kinematics = kinematics };

        private ProductStateSnapshot ReadProducts()
        {
            bool matches = tracker.TryCheckPhysicalState(out var physicalError, out var mismatchId);
            return new ProductStateSnapshot
            {
                records = tracker.Snapshot().Select(r => new ProductSnapshot { id = r.Id, destination = r.Destination.ToString(),
                    location = r.Location.ToString(), lostFrom = r.LostFrom?.ToString(), lossReason = r.LossReason }).ToArray(),
                waitingIds = tracker.WaitingSnapshot().ToArray(), inputProductId = tracker.InputProductId,
                scaraProductId = tracker.ScaraProductId, handoffProductId = tracker.HandoffProductId, fanucProductId = tracker.FanucProductId,
                trackerFaulted = tracker.IsFaulted, trackerFaultReason = tracker.FaultReason, trackerFaultProductId = tracker.FaultProductId,
                physicalStateMatches = matches, physicalStateError = physicalError, physicalMismatchProductId = matches ? null : mismatchId
            };
        }

        private static KinematicsSnapshot ReadScara(ScaraJointLab robot)
        {
            if (robot == null) return new KinematicsSnapshot { error = "SCARA 연결이 없습니다." };
            if (!robot.TryReadFkDiagnostics(out var d, out var error)) return new KinematicsSnapshot { error = error };
            return new KinematicsSnapshot
            {
                joints = new[] {
                    Joint("Q1", "deg", robot.Axis1.CurrentPosition, robot.Axis1.TargetPosition),
                    Joint("Q2", "deg", robot.Axis2.CurrentPosition, robot.Axis2.TargetPosition),
                    Joint("D3", "m", robot.Axis3.CurrentPosition, robot.Axis3.TargetPosition),
                    Joint("Q4", "deg", robot.Axis4.CurrentPosition, robot.Axis4.TargetPosition) },
                tcp = new TcpSnapshot { positionMetres = Position(d.ActualPositionMetres), yawDegrees = d.ActualYawDegrees }
            };
        }

        private static KinematicsSnapshot ReadFanuc(FanucJointLab robot)
        {
            if (robot == null) return new KinematicsSnapshot { error = "FANUC 연결이 없습니다." };
            if (!robot.TryReadFkDiagnostics(out var d, out var error)) return new KinematicsSnapshot { error = error };
            var joints = new JointSnapshot[robot.Joints.Count];
            for (int i = 0; i < joints.Length; i++)
                joints[i] = Joint("J" + (i + 1), "deg", robot.Joints[i].CurrentPosition, robot.Joints[i].TargetPosition);
            return new KinematicsSnapshot { joints = joints,
                tcp = new TcpSnapshot { positionMetres = Position(d.ActualPositionMetres),
                    rotationQuaternion = new RotationSnapshot { x = d.ActualRotation.x, y = d.ActualRotation.y, z = d.ActualRotation.z, w = d.ActualRotation.w } } };
        }

        private static JointSnapshot Joint(string id, string unit, float current, float target)
            => new JointSnapshot { id = id, unit = unit, current = current, target = target };
        private static PositionSnapshot Position(Vector3 p) => new PositionSnapshot { x = p.x, y = p.y, z = p.z };

        private void OnDisable() => DisposeRequest();
        private void DisposeRequest()
        {
            if (request == null) return;
            request.Abort(); request.Dispose(); request = null;
        }

        [Serializable]
        private sealed class Snapshot
        { public string state, handoffProductId, faultReason; public RobotSnapshot[] robots; public ProductStateSnapshot products; }
        [Serializable]
        private sealed class ProductSnapshot
        { public string id, destination, location, lostFrom, lossReason; }
        [Serializable]
        private sealed class ProductStateSnapshot
        {
            public ProductSnapshot[] records;
            public string[] waitingIds;
            public string inputProductId, scaraProductId, handoffProductId, fanucProductId;
            public bool trackerFaulted, physicalStateMatches;
            public string trackerFaultReason, trackerFaultProductId, physicalStateError, physicalMismatchProductId;
        }
        [Serializable]
        private sealed class RobotSnapshot
        { public string id, kind, state, step, heldProductId; public KinematicsSnapshot kinematics; }
        [Serializable]
        private sealed class KinematicsSnapshot
        { public JointSnapshot[] joints; public TcpSnapshot tcp; public string error; }
        [Serializable]
        private sealed class JointSnapshot
        { public string id, unit; public float current, target; }
        [Serializable]
        private sealed class PositionSnapshot
        { public float x, y, z; }
        [Serializable]
        private sealed class RotationSnapshot
        { public float x, y, z, w; }
        [Serializable]
        private sealed class TcpSnapshot
        { public string frame = "RobotFrame"; public PositionSnapshot positionMetres; public float? yawDegrees; public RotationSnapshot rotationQuaternion; }
    }
}
