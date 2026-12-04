using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.Networking;

namespace LineWatch
{
    // All admission/execution happens in LateUpdate on Unity's main thread.
    [DefaultExecutionOrder(410)]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(CellStatePublisher))]
    public sealed class CellCommandClient : MonoBehaviour
    {
        private const double IntervalSeconds = .2;
        private readonly Dictionary<string, Outcome> handled = new Dictionary<string, Outcome>();
        private CellStatePublisher publisher;
        private CellRunController cell;
        private FactoryProcessController factory;
        private UnityWebRequest request;
        private string scope;
        private double nextPollAt;
        private Outcome reporting;
        private double requestStartedAt;

        public int ExecutionAttempts { get; private set; }
        public int ReplayedResults { get; private set; }
        public int ReportedResults { get; private set; }
        public int RejectedBeforeExecution { get; private set; }
        public string LastError { get; private set; }
        public bool IsSending => request != null;

        private void Awake()
        { publisher = GetComponent<CellStatePublisher>(); cell = GetComponent<CellRunController>(); factory=GetComponent<FactoryProcessController>(); }

        private void LateUpdate()
        {
            if (publisher == null || !publisher.CommandsReady) { DisposeRequest(); return; }
            if (!Uri.TryCreate(publisher.ServerUrl, UriKind.Absolute, out var uri) ||
                (uri.Scheme != "http" && uri.Scheme != "https") || string.IsNullOrWhiteSpace(publisher.CellId) ||
                publisher.CellId != publisher.CellId.Trim())
            { DisposeRequest(); LastError = "명령 조회의 서버 주소와 셀 ID를 확인하세요."; return; }
            string currentScope = publisher.ServerUrl.TrimEnd('/') + "/api/cells/" + Uri.EscapeDataString(publisher.CellId);
            if (scope != currentScope)
            { DisposeRequest(); scope = currentScope; nextPollAt = 0; }
            double now = Time.realtimeSinceStartupAsDouble;
            if (request != null)
            {
                if (!request.isDone) return;
                bool succeeded = request.result == UnityWebRequest.Result.Success;
                string body = succeeded && reporting == null ? request.downloadHandler.text : null;
                bool wasReport = reporting != null;
                LastError = succeeded ? null : request.error;
                request.Dispose(); request = null; reporting = null;
                if (!succeeded) { publisher.InvalidateCommandSession(); nextPollAt = now + IntervalSeconds; return; }
                if (wasReport) ReportedResults++;
                else if (TryRead(body, out var delivery))
                {
                    if (delivery.ServerInstanceId != publisher.ServerInstanceId)
                    { LastError = "이전 서버 실행의 명령 응답입니다."; publisher.InvalidateCommandSession(); return; }
                    string url = scope + "/commands/" + delivery.CommandId.ToString("D");
                    string key = delivery.ServerInstanceId.ToString("D") + "|" + url;
                    if (handled.TryGetValue(key, out var outcome))
                    {
                        if (outcome.Action != delivery.Action) { LastError = "처리한 명령 ID의 동작이 변경됐습니다."; return; }
                        ReplayedResults++;
                    }
                    else
                    {
                        outcome = new Outcome { Action = delivery.Action };
                        // Record before dispatch; a transport retry or re-enable cannot dispatch twice.
                        handled.Add(key, outcome);
                        if (delivery.SessionId != publisher.CommandSessionId)
                        { outcome.Reason = "이전 연결 세션의 대기 명령은 실행하지 않습니다."; RejectedBeforeExecution++; }
                        else if (delivery.RemainingSeconds.Value <= now - requestStartedAt)
                        { outcome.Reason = "접수 후 유효시간 5초가 지난 명령은 실행하지 않습니다."; RejectedBeforeExecution++; }
                        else if (factory!=null?!factory.isActiveAndEnabled:cell==null || !cell.isActiveAndEnabled)
                            outcome.Reason = "셀 운전 관리자를 사용할 수 없습니다.";
                        else
                        {
                            ExecutionAttempts++;
                            try
                            {
                                string error;
                                outcome.Succeeded = factory!=null?factory.TryExecute(ToCommand(delivery.Action), out error):cell.TryExecute(ToCommand(delivery.Action), out error);
                                outcome.Reason = outcome.Succeeded ? null : error;
                            }
                            catch (Exception ex) { outcome.Reason = "명령 실행 중 오류: " + ex.Message; }
                        }
                    }
                    reporting = outcome;
                    Send(url + "/result", JsonConvert.SerializeObject(new { succeeded = outcome.Succeeded, reason = outcome.Reason,
                        serverInstanceId = delivery.ServerInstanceId }));
                    return;
                }
            }
            if (now < nextPollAt) return;
            nextPollAt = now + IntervalSeconds;
            Send(scope + "/commands/pending", null);
        }

        private bool TryRead(string body, out Delivery delivery)
        {
            delivery = null;
            try
            {
                var batch = JsonConvert.DeserializeObject<Delivery[]>(body);
                if (batch == null || batch.Any(c => c == null || c.CellId != publisher.CellId || c.CommandId == Guid.Empty ||
                    c.Status != "Pending" || c.ServerInstanceId == Guid.Empty || c.SessionId == Guid.Empty ||
                    !c.RemainingSeconds.HasValue || double.IsNaN(c.RemainingSeconds.Value) || double.IsInfinity(c.RemainingSeconds.Value) ||
                    (c.Action != "Start" && c.Action != "Pause" && c.Action != "Resume" && c.Action != "Stop")))
                { LastError = "서버 명령 응답 형식이 올바르지 않습니다."; return false; }
                delivery = batch.OrderBy(c => c.Sequence).FirstOrDefault();
                return delivery != null;
            }
            catch (JsonException ex) { LastError = "서버 명령 JSON 오류: " + ex.Message; return false; }
        }

        private static CellRunCommand ToCommand(string action)
            => action == "Start" ? CellRunCommand.Start : action == "Pause" ? CellRunCommand.Pause : action=="Resume"?CellRunCommand.Resume:CellRunCommand.Stop;

        private void Send(string url, string json)
        {
            try
            {
                request = new UnityWebRequest(url, json == null ? "GET" : "POST");
                request.downloadHandler = new DownloadHandlerBuffer(); request.timeout = 2;
                requestStartedAt = Time.realtimeSinceStartupAsDouble;
                if (json != null)
                {
                    request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(json));
                    request.SetRequestHeader("Content-Type", "application/json");
                }
                request.SendWebRequest();
            }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException)
            { LastError = ex.Message; DisposeRequest(); publisher.InvalidateCommandSession(); nextPollAt = Time.realtimeSinceStartupAsDouble + IntervalSeconds; }
        }

        private void OnDisable() { DisposeRequest(); if (publisher != null) publisher.InvalidateCommandSession(); }
        private void DisposeRequest()
        {
            if (request != null) { request.Abort(); request.Dispose(); request = null; }
            reporting = null; // handled outcomes survive disable/re-enable; next poll reports them again.
        }

        private sealed class Delivery
        {
            public string CellId { get; set; }
            public string Action { get; set; }
            public string Status { get; set; }
            public Guid CommandId { get; set; }
            public long Sequence { get; set; }
            public Guid ServerInstanceId { get; set; }
            public Guid SessionId { get; set; }
            public double? RemainingSeconds { get; set; }
        }
        private sealed class Outcome
        { public string Action, Reason; public bool Succeeded; }
    }
}
