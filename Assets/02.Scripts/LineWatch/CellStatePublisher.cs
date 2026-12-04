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
    [RequireComponent(typeof(CellProductTracker))]
    public sealed partial class CellStatePublisher : MonoBehaviour
    {
        public enum LinkState { Disabled, Connecting, Online, Offline }
        public const double StateStaleAfterSeconds = 5;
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
        private double lastSuccessAt;
        private string observedEndpoint;
        private LinkState linkState = LinkState.Connecting;
        private Guid commandSessionId, requestSessionId;
        private bool commandSessionConfirmed;
        private bool hasWriteContext, probing;
        private long expectedRevision, requestRevision;

        public string ServerUrl => serverUrl;
        public string CellId => cellId;
        public bool IsSending => request != null;
        public int SuccessfulPosts { get; private set; }
        public int FailedPosts { get; private set; }
        public long LastResponseCode { get; private set; }
        public string LastError { get; private set; }
        public LinkState ConnectionState => !Application.isPlaying || !isActiveAndEnabled ? LinkState.Disabled : linkState;
        public DateTime? LastSuccessUtc { get; private set; }
        public Guid CommandSessionId => commandSessionId;
        public Guid ServerInstanceId { get; private set; }
        public long? LastAcknowledgedRevision { get; private set; }
        public bool CommandsReady => isActiveAndEnabled && ConnectionState == LinkState.Online && commandSessionConfirmed;
        public double? SecondsSinceLastSuccess => LastSuccessUtc.HasValue ? Math.Max(0, Time.realtimeSinceStartupAsDouble - lastSuccessAt) : (double?)null;
        public bool? IsLastAcknowledgedStateStale => SecondsSinceLastSuccess is double age ? age >= StateStaleAfterSeconds : (bool?)null;

        private void Awake()
        {
            commandSessionId = Guid.NewGuid();
            cell = GetComponent<CellRunController>(); tracker = GetComponent<CellProductTracker>();
            factory=GetComponent<FactoryProcessController>();factoryLayout=GetComponent<FactoryProcessLayout>();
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

        private void OnEnable() { nextSendAt = 0; linkState = LinkState.Connecting; }

        private void LateUpdate()
        {
            string endpoint = serverUrl + "\n" + cellId;
            if (observedEndpoint != endpoint)
            {
                DisposeRequest(); observedEndpoint = endpoint; nextSendAt = 0;
                InvalidateCommandSession(); ServerInstanceId = Guid.Empty;
                hasWriteContext = false; LastAcknowledgedRevision = null;
                LastSuccessUtc = null; LastResponseCode = 0; LastError = null; linkState = LinkState.Connecting;
            }
            if (request != null)
            {
                if (!request.isDone) return;
                LastResponseCode = request.responseCode;
                if (probing && (request.result == UnityWebRequest.Result.Success || request.responseCode == 404) && AcceptWriteContext(request.downloadHandler.text))
                { linkState = LinkState.Connecting; LastError = null; }
                else if (!probing && request.result == UnityWebRequest.Result.Success && AcceptSessionReceipt(request.downloadHandler.text))
                {
                    SuccessfulPosts++; LastError = null; linkState = LinkState.Online;
                    LastSuccessUtc = DateTime.UtcNow; lastSuccessAt = Time.realtimeSinceStartupAsDouble;
                }
                else
                {
                    FailedPosts++; LastError = request.error ?? LastError; linkState = LinkState.Offline;
                    hasWriteContext = false;
                    InvalidateCommandSession();
                }
                request.Dispose(); request = null;
            }
            double now = Time.realtimeSinceStartupAsDouble;
            if (now < nextSendAt) return;
            nextSendAt = now + IntervalSeconds; // No backlog or overlapping requests after a slow response.
            if (!Uri.TryCreate(serverUrl, UriKind.Absolute, out var uri) ||
                (uri.Scheme != "http" && uri.Scheme != "https") ||
                string.IsNullOrWhiteSpace(cellId) || cellId != cellId.Trim())
            { LastError = "서버 HTTP 주소와 셀 ID를 확인하세요."; linkState = LinkState.Offline; InvalidateCommandSession(); return; }
            try
            {
                probing = !hasWriteContext;
                request = new UnityWebRequest(serverUrl.TrimEnd('/') + "/api/cells/" + Uri.EscapeDataString(cellId) + "/state", probing ? "GET" : "POST");
                if (!probing)
                {
                    if (!TryCapture(out var snapshot, out var error))
                    { DisposeRequest(); LastError = error; linkState = LinkState.Offline; InvalidateCommandSession(); return; }
                    requestSessionId = snapshot.sessionId; requestRevision = expectedRevision;
                    request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(snapshot)));
                }
                request.downloadHandler = new DownloadHandlerBuffer();
                request.timeout = TimeoutSeconds;
                request.SetRequestHeader("Content-Type", "application/json");
                request.SendWebRequest();
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException)
            {
                FailedPosts++; LastResponseCode = 0; LastError = ex.Message;
                linkState = LinkState.Offline;
                hasWriteContext = false;
                InvalidateCommandSession();
                DisposeRequest();
            }
        }

        private bool TryCapture(out Snapshot snapshot, out string error)
        {
            if(factory!=null)return TryCaptureFactory(out snapshot,out error);
            snapshot = null; error = null;
            if (cell == null || tracker == null || layout == null || !cell.isActiveAndEnabled || !tracker.isActiveAndEnabled ||
                scaraSequence == null || fanucSequence == null || scaraGripper == null || fanucGripper == null)
            { error = "셀 상태 전송에 필요한 구성요소가 없습니다."; return false; }
            snapshot = new Snapshot
            {
                state = cell.State.ToString(), faultReason = cell.FaultReason,
                handoffProductId = tracker.HandoffProductId,
                sessionId = commandSessionId,
                expectedServerInstanceId = ServerInstanceId, expectedRevision = expectedRevision,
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

        internal void InvalidateCommandSession()
        { commandSessionId = Guid.NewGuid(); commandSessionConfirmed = false; }

        private bool AcceptWriteContext(string json)
        {
            try
            {
                var receipt = JsonConvert.DeserializeObject<SessionReceipt>(json);
                if (receipt == null || receipt.ServerInstanceId == Guid.Empty || !receipt.Revision.HasValue || receipt.Revision < 0)
                { LastError = "상태 조회의 서버·버전을 확인하세요."; return false; }
                if (ServerInstanceId != Guid.Empty && ServerInstanceId != receipt.ServerInstanceId) InvalidateCommandSession();
                ServerInstanceId = receipt.ServerInstanceId; expectedRevision = receipt.Revision.Value; hasWriteContext = true;
                return true;
            }
            catch (JsonException ex) { LastError = "상태 버전 조회 오류: " + ex.Message; return false; }
        }

        private bool AcceptSessionReceipt(string json)
        {
            try
            {
                var receipt = JsonConvert.DeserializeObject<SessionReceipt>(json);
                if (receipt == null || receipt.ServerInstanceId != ServerInstanceId || receipt.Revision != requestRevision + 1 ||
                    receipt.Snapshot == null || receipt.Snapshot.SessionId != requestSessionId)
                { LastError = "상태 응답의 서버·연결 세션을 확인하세요."; return false; }
                if (ServerInstanceId != Guid.Empty && ServerInstanceId != receipt.ServerInstanceId) InvalidateCommandSession();
                ServerInstanceId = receipt.ServerInstanceId;
                expectedRevision = receipt.Revision.Value; LastAcknowledgedRevision = expectedRevision;
                commandSessionConfirmed = receipt.Snapshot.SessionId == commandSessionId;
                return true;
            }
            catch (JsonException ex) { LastError = "상태 세션 응답 오류: " + ex.Message; return false; }
        }

        private sealed class SessionReceipt
        { public Guid ServerInstanceId { get; set; } public long? Revision { get; set; } public SessionEcho Snapshot { get; set; } }
        private sealed class SessionEcho
        { public Guid SessionId { get; set; } }
        private void OnDisable() { DisposeRequest(); InvalidateCommandSession(); hasWriteContext = false; }
        private void DisposeRequest()
        {
            if (request == null) return;
            request.Abort(); request.Dispose(); request = null;
        }

        [Serializable]
        private sealed class Snapshot
        {
            public string state, handoffProductId, faultReason;
            public RobotSnapshot[] robots; public ProductStateSnapshot products;
            public FactorySnapshot factory;
            public Guid sessionId, expectedServerInstanceId; public long expectedRevision;
        }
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
