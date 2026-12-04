namespace LineWatch.Server;

// Reported single-process data. Receipt validation never changes Unity state or invents ownership.
public sealed record FactoryProcessSnapshot(string? Model, int ScenarioNumber, string[]? CurrentProductIds,
    int CompletedCount, int ResidentCount, int LostCount, string[]? UncertainIds,
    string[]? MainIds, FactoryBranchSnapshot[]? Branches, FactorySlotSnapshot[]? StorageSlots,
    string[]? ShippedIds, string[]? CompletedLostIds, string? MaterialStatus,
    double TotalRunningSeconds, double ScenarioRunningSeconds,
    FactoryAlarmSnapshot[]? Alarms, FactoryEventSnapshot[]? Events,
    bool TrainingEnabled, double TrainingSecondsToNext, FactoryTrainingSnapshot[]? TrainingHistory,
    bool ContinuousOperation=false,int RefillBatchSize=0,int MainCapacity=6,int BranchCapacity=4)
{
    public string? Validate(ProductStateSnapshot? products)
    {
        if (Model != "SingleProcessV1" || ScenarioNumber < 1 || products?.Records == null ||
            CurrentProductIds == null || UncertainIds == null || MainIds == null || Branches == null || StorageSlots == null ||
            ShippedIds == null || CompletedLostIds == null || Alarms == null || Events == null || TrainingHistory == null)
            return "새 단일 공정의 버전·시나리오·추적 배열이 필요합니다.";
        var records = products.Records.ToDictionary(r => r.Id!, StringComparer.Ordinal);
        bool ValidIds(string[] ids) => ids.All(id => id != null && records.ContainsKey(id)) && ids.Distinct(StringComparer.Ordinal).Count() == ids.Length;
        if (!ValidIds(CurrentProductIds) || !ValidIds(UncertainIds) || !ValidIds(MainIds) || !ValidIds(ShippedIds) || !ValidIds(CompletedLostIds))
            return "공정의 상품 참조가 중복되거나 등록 기록에 없습니다.";
        var resolved = products.Records.Where(r => !UncertainIds.Contains(r.Id)).ToArray();
        if (CompletedCount != resolved.Count(r => IsOutput(r.Location)) || LostCount != resolved.Count(r => r.Location == "Lost") ||
            ResidentCount != resolved.Count(r => !IsOutput(r.Location) && r.Location != "Lost")) return "완료·손실·잔류·미확정 집계가 다릅니다.";
        if (ShippedIds.Intersect(CompletedLostIds).Any() || ShippedIds.Concat(CompletedLostIds).Any(id => !IsOutput(records[id].Location)))
            return "출하/완료품손실은 서로 다른 완료 ID여야 합니다.";
        if (MainIds.Length > 6 || !MainIds.ToHashSet().SetEquals(products.Records.Where(r => r.Location is "MainConveyor" or "Handoff").Select(r => r.Id!)))
            return "주 레일 FIFO와 기록 위치가 다릅니다.";
        if (Branches.Length != 3 || Branches.Any(b => b == null) || !Branches.Select(b => b.Destination).ToHashSet().SetEquals(["A", "B", "C"]))
            return "A/B/C 분기 상태를 각각 보내세요.";
        foreach (var b in Branches)
        {
            if (b.QueueIds == null || !ValidIds(b.QueueIds) || b.QueueIds.Length > 4 ||
                !b.QueueIds.ToHashSet().SetEquals(products.Records.Where(r => r.Location == "Outfeed" + b.Destination).Select(r => r.Id!)))
                return "분기 FIFO와 기록 위치가 다릅니다.";
            var held = products.Records.Where(r => r.Location == "Packing" + b.Destination).ToArray();
            if (held.Length > 1 || b.PackingProductId != held.SingleOrDefault()?.Id) return "후단 논리 보유와 기록 위치가 다릅니다.";
        }
        if (StorageSlots.Any(s => s == null || s.Id == null || !records.TryGetValue(s.Id, out var r) ||
            s.Destination != r.Destination || !CellSnapshot.ValidId(s.Slot)) || StorageSlots.Select(s => s.Id).Distinct().Count() != StorageSlots.Length)
            return "등록 ID별 적재 슬롯 참조를 확인하세요.";
        if (!double.IsFinite(TotalRunningSeconds) || TotalRunningSeconds < 0 || !double.IsFinite(ScenarioRunningSeconds) || ScenarioRunningSeconds < 0 ||
            !double.IsFinite(TrainingSecondsToNext) || TrainingSecondsToNext is < 0 or > 120) return "운전/훈련 시간 값을 확인하세요.";
        if (Alarms.Any(a => a == null || a.Number < 1 || a.Scenario < 1 || !CellSnapshot.ValidId(a.EquipmentId) || string.IsNullOrWhiteSpace(a.Reason)) ||
            Events.Any(e => e == null || e.Number < 1 || e.Scenario < 1 || string.IsNullOrWhiteSpace(e.Action)) ||
            TrainingHistory.Any(t => t == null || t.Number < 1 || t.Scenario < 1 || !CellSnapshot.ValidId(t.EquipmentId)))
            return "알람·운전·훈련 이력의 식별 정보를 확인하세요.";
        return null;
    }
    private static bool IsOutput(string? location) => location is "OutputA" or "OutputB" or "OutputC";
}
public sealed record FactoryBranchSnapshot(string? Destination, string[]? QueueIds, string? PackingProductId);
public sealed record FactorySlotSnapshot(string? Id, string? Destination, string? Slot);
public sealed record FactoryAlarmSnapshot(int Number, int Scenario, string? EquipmentId, string? ProductId, string? Reason,
    bool IsTraining, DateTime OccurredUtc, DateTime? AcknowledgedUtc, string? RecoveryReason);
public sealed record FactoryEventSnapshot(int Number, int Scenario, string? Action, string? Detail, DateTime ObservedUtc);
public sealed record FactoryTrainingSnapshot(int Number, int Scenario, string? Kind, string? EquipmentId, string? Title, string? Remedy,
    bool CausePresent, DateTime OccurredUtc, DateTime? RemediedUtc, string? RemedyReason, DateTime? ResolvedUtc, string? RecoveryReason,
    FactoryMaintenanceSnapshot? Maintenance=null);
public sealed record FactoryMaintenanceSnapshot(bool Diagnosed,double Signal,double Temperature,bool DriveIsolated,bool GuideOpen,bool JamPresent,bool CoolingOn,bool TestPassed,string[]? Repairs);
