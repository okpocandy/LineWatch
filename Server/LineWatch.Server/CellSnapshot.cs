using System.Text.Json.Serialization;

namespace LineWatch.Server;

// Reported Unity data only. The server does not infer physical ownership or run state.
public sealed record CellSnapshot(string? State, RobotSnapshot[]? Robots, string? HandoffProductId = null, string? FaultReason = null,
    ProductStateSnapshot? Products = null, Guid? SessionId = null, Guid? ExpectedServerInstanceId = null, long? ExpectedRevision = null,
    FactoryProcessSnapshot? Factory = null)
{
    public string? Validate()
    {
        if (ExpectedServerInstanceId is null || ExpectedServerInstanceId == Guid.Empty || ExpectedRevision is null or < 0)
            return "직전 상태 조회의 서버 실행 ID와 버전 번호가 필요합니다.";
        if (SessionId == Guid.Empty) return "비어 있지 않은 연결 세션 ID가 필요합니다.";
        if (State is not ("Stopped" or "Running" or "Paused" or "Faulted"))
            return "셀 상태는 Stopped/Running/Paused/Faulted 중 하나여야 합니다.";
        int scaraCount = Factory == null ? 1 : 4;
        if (Robots == null || Robots.Length != scaraCount + 1 || Robots.Any(r => r is null))
            return "공정에 연결된 모든 로봇 상태가 필요합니다.";
        if (Robots.Any(r => !ValidId(r.Id)) || Robots.Select(r => r.Id).Distinct(StringComparer.Ordinal).Count() != Robots.Length)
            return "로봇에는 앞뒤 공백 없는 서로 다른 ID가 필요합니다.";
        if (Robots.Count(r => r.Kind == "SCARA") != scaraCount || Robots.Count(r => r.Kind == "FANUC") != 1)
            return "공정의 SCARA/FANUC 기종별 대수를 확인하세요.";
        if (Factory != null && (!Robots.Select(r => r.Id).ToHashSet().SetEquals(["S01", "F01", "S02", "S03", "S04"]) ||
            Robots.Any(r => r.Kind != (r.Id == "F01" ? "FANUC" : "SCARA")))) return "새 공정의 5대 ID·기종 연결을 확인하세요.";
        if (Robots.Any(r => r.State is not ("Idle" or "Running" or "Acting" or "Paused" or "Completed" or "Faulted" or "Cancelled")))
            return "로봇의 순차 경로 상태를 확인하세요.";
        foreach (var robot in Robots)
            if (robot.Kinematics?.Validate(robot.Kind!) is { } error) return error;
        if (Products?.Validate(HandoffProductId, Factory != null) is { } productError) return productError;
        return Factory?.Validate(Products);
    }

    internal static bool ValidId(string? id) => !string.IsNullOrWhiteSpace(id) && id == id.Trim();
}

public sealed record RobotSnapshot(string? Id, string? Kind, string? State, string? Step, string? HeldProductId = null,
    RobotKinematics? Kinematics = null);
public sealed record RobotKinematics(JointSnapshot[]? Joints, TcpSnapshot? Tcp, string? Error = null)
{
    public string? Validate(string kind)
    {
        if (Error != null)
            return !string.IsNullOrWhiteSpace(Error) && Joints == null && Tcp == null ? null : "진단 실패는 사유만 보내세요.";
        bool scara = kind == "SCARA";
        string[] ids = scara ? ["Q1", "Q2", "D3", "Q4"] : ["J1", "J2", "J3", "J4", "J5", "J6"];
        if (Joints == null || Joints.Length != ids.Length) return "기종별 관절 수를 확인하세요.";
        for (int i = 0; i < ids.Length; i++)
        {
            var joint = Joints[i];
            if (joint == null || joint.Id != ids[i] || joint.Unit != (scara && i == 2 ? "m" : "deg") ||
                !Finite(joint.Current) || !Finite(joint.Target))
                return "관절 ID·순서·단위·유한 값을 확인하세요.";
        }
        if (Tcp == null || Tcp.Frame != "RobotFrame" || Tcp.PositionMetres is not { } p ||
            !Finite(p.X) || !Finite(p.Y) || !Finite(p.Z))
            return "TCP의 RobotFrame 기준 위치(m)를 확인하세요.";
        if (scara)
            return Tcp.YawDegrees is { } yaw && double.IsFinite(yaw) && Tcp.RotationQuaternion == null
                ? null : "SCARA TCP는 수평각(deg)을 보내세요.";
        if (Tcp.YawDegrees != null || Tcp.RotationQuaternion is not { } q ||
            !Finite(q.X) || !Finite(q.Y) || !Finite(q.Z) || !Finite(q.W) ||
            Math.Abs(q.X.GetValueOrDefault() * q.X.GetValueOrDefault() + q.Y.GetValueOrDefault() * q.Y.GetValueOrDefault() +
                q.Z.GetValueOrDefault() * q.Z.GetValueOrDefault() + q.W.GetValueOrDefault() * q.W.GetValueOrDefault() - 1) > .001)
            return "FANUC TCP는 단위 quaternion을 보내세요.";
        return null;
    }
    private static bool Finite(double? value) => value.HasValue && double.IsFinite(value.Value);
}
public sealed record JointSnapshot(string? Id, string? Unit, double? Current, double? Target);
public sealed record PositionSnapshot(double? X, double? Y, double? Z);
public sealed record RotationSnapshot(double? X, double? Y, double? Z, double? W);
public sealed record TcpSnapshot(string? Frame, PositionSnapshot? PositionMetres, double? YawDegrees = null,
    RotationSnapshot? RotationQuaternion = null);
public sealed record ReceivedCellState(string CellId, DateTimeOffset ReceivedAtUtc, CellSnapshot Snapshot, Guid ServerInstanceId, long Revision,
    [property: JsonIgnore] long ReceivedTimestamp);
