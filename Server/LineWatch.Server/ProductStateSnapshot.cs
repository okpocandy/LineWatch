namespace LineWatch.Server;

// Logical records and Unity's physical audit are reported separately, including during faults.
public sealed record ProductStateSnapshot(ProductSnapshot[]? Records, string[]? WaitingIds,
    string? InputProductId, string? ScaraProductId, string? HandoffProductId, string? FanucProductId,
    bool? TrackerFaulted, string? TrackerFaultReason, string? TrackerFaultProductId,
    bool? PhysicalStateMatches, string? PhysicalStateError, string? PhysicalMismatchProductId)
{
    public string? Validate(string? handoffProductId, bool singleProcess = false)
    {
        if (Records == null || WaitingIds == null || Records.Any(r => r == null || !CellSnapshot.ValidId(r.Id) ||
            r.Destination is not ("A" or "B") && !(singleProcess && r.Destination == "C") || !ValidLocation(r.Location, singleProcess) ||
            (r.Location is "OutputA" or "OutfeedA" or "PackingA") && r.Destination != "A" ||
            (r.Location is "OutputB" or "OutfeedB" or "PackingB") && r.Destination != "B" ||
            (r.Location is "OutputC" or "OutfeedC" or "PackingC") && r.Destination != "C"))
            return "상품 ID·목적지·위치를 확인하세요.";
        if (Records.Select(r => r.Id).Distinct(StringComparer.Ordinal).Count() != Records.Length)
            return "상품 ID는 중복될 수 없습니다.";
        foreach (var record in Records)
        {
            if (record.Location == "Lost")
            {
                if (!ValidLocation(record.LostFrom, singleProcess) || record.LostFrom is "OutputA" or "OutputB" or "OutputC" or "Removed" or "Lost" ||
                    string.IsNullOrWhiteSpace(record.LossReason)) return "손실 확정의 원래 위치·사유를 확인하세요.";
            }
            else if (record.LostFrom != null || record.LossReason != null) return "손실 정보는 Lost 상품에만 보냅니다.";
        }
        var waiting = Records.Where(r => r.Location == "Waiting").Select(r => r.Id).ToHashSet(StringComparer.Ordinal);
        if (WaitingIds.Any(id => !CellSnapshot.ValidId(id)) || WaitingIds.Distinct(StringComparer.Ordinal).Count() != WaitingIds.Length ||
            !waiting.SetEquals(WaitingIds)) return "FIFO에는 대기 상품 ID를 중복/누락 없이 보내세요.";
        foreach (var slot in new[] { ("Input", InputProductId), ("Scara", ScaraProductId), ("Handoff", HandoffProductId), ("Fanuc", FanucProductId) })
        {
            var occupants = Records.Where(r => r.Location == slot.Item1).ToArray();
            if (occupants.Length > 1 || slot.Item2 != occupants.SingleOrDefault()?.Id)
                return "단일 점유 슬롯과 상품 위치 기록이 다릅니다.";
        }
        if (handoffProductId != HandoffProductId) return "인계 상품 ID가 기본 상태와 다릅니다.";
        if (TrackerFaulted == null || PhysicalStateMatches == null ||
            TrackerFaulted == true && string.IsNullOrWhiteSpace(TrackerFaultReason) ||
            PhysicalStateMatches == false && string.IsNullOrWhiteSpace(PhysicalStateError) ||
            PhysicalStateMatches == true && (PhysicalStateError != null || PhysicalMismatchProductId != null))
            return "추적기 고장과 현재 실물 대조 결과/사유를 구분해 보내세요.";
        // A physical match does not acknowledge or clear a latched tracker fault.
        return null;
    }

    private static bool ValidLocation(string? location, bool singleProcess)
        => location is "Waiting" or "Input" or "Scara" or "Handoff" or "Fanuc" or "OutputA" or "OutputB" or "Lost" or "OutfeedA" or "OutfeedB" ||
            (singleProcess ? location is "Receiving" or "MainConveyor" or "PackingA" or "PackingB" or "PackingC" or "OutputC" or "OutfeedC" : location == "Removed");
}
public sealed record ProductSnapshot(string? Id, string? Destination, string? Location, string? LostFrom = null, string? LossReason = null);
