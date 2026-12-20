using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using DidaLite.Core;
using DidaLite.Core.Models;

namespace DidaLite.Data.Sync;

/// <summary>
/// v2 同步协议实现（服务端单调 version 权威）。与 v1 的 SyncAsync 双栈共存：
/// 只有在远程模式且 .env 里 DIDA_SYNC_PROTOCOL=v2 时才走这里，其余一律走旧的 /sync。
/// 单机模式的内嵌 SyncServer 只认旧 /sync，因此 v2 在单机模式自动失效。
/// </summary>
public sealed partial class SyncClient
{
    /// <summary>协议开关：远程模式 + 显式 v2 才启用。默认 v1，老用户零感知。</summary>
    private bool UseV2 => _remote is not null &&
        !string.Equals(EnvFile.Get("DIDA_SYNC_PROTOCOL"), "v1", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// v2 专用序列化选项：snake_case、忽略 null、bool 兼容 0/1。
    /// bootstrap 把旧库 bool 列读成 0/1 数字写进 sync_log，pull 回来要能读成 true/false。
    /// </summary>
    private static readonly JsonSerializerOptions V2Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new FlexBoolConverter() },
    };

    private sealed class FlexBoolConverter : JsonConverter<bool>
    {
        public override bool Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType switch
            {
                JsonTokenType.True => true,
                JsonTokenType.False => false,
                JsonTokenType.Number => reader.GetInt64() != 0,
                JsonTokenType.String => bool.TryParse(reader.GetString(), out var b) && b,
                _ => false,
            };

        public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options) =>
            writer.WriteBooleanValue(value);
    }

    private string V2Url(string path) => _remote!.BaseUrl + path;

    /// <summary>
    /// v2 同步入口。首次接入以服务端权威库全量对齐；之后每轮先推本地脏数据，
    /// 再按游标拉增量。push 里若任一条被判 reset（服务器被重置），重新全量对齐。
    /// </summary>
    public async Task<SyncStats> SyncV2Async(CancellationToken ct = default)
    {
        EnsureAccountRecorded();

        // 首次接入：本地旧 rev 与 v2 的每实体 version 语义不同，无法无损做基线裁决。
        // 以服务端权威库为准全量覆盖本地——翻新场景下两端本就该一致。
        // resetLocalFirst=true 保证只有在第一次成功拿到服务端响应后才清本地，
        // 网络不通时本地一个字节都不动，避免「清了本地又拉不到」的两头空。
        if (!_store.V2Bootstrapped)
        {
            var pulled = await PullV2Async(0, ct, resetLocalFirst: true);
            _store.MarkV2Bootstrapped();
            var switched = _switchedThisRun;
            _switchedThisRun = false;
            return new SyncStats(0, 0, pulled, switched);
        }

        var (uploaded, conflicts, needReset) = await PushV2Async(ct);
        int pulledCount = needReset
            ? await PullV2Async(0, ct, resetLocalFirst: true)
            : await PullV2Async(_store.GetV2Cursor(), ct);

        var switched2 = _switchedThisRun;
        _switchedThisRun = false;
        return new SyncStats(uploaded, conflicts, pulledCount, switched2);
    }

    /// <summary>
    /// 收集所有本地脏实体（任务/便签/闹钟/课表备注），逐条生成带基线版本和幂等键的 mutation。
    /// 课表备注按全量推（量小、mutation_id 稳定，服务端幂等去重）。
    /// </summary>
    private async Task<(int uploaded, int conflicts, bool needReset)> PushV2Async(CancellationToken ct)
    {
        var mutations = new List<V2Mutation>();
        // mutationId -> (类型, 发出时的 updated_at)，回执落地时用它判重、保护途中改动
        var sent = new Dictionary<string, (string Type, string Id, long UpdatedAt)>(StringComparer.Ordinal);

        void Add(string type, string id, long baseVersion, long updatedAt, bool deleted, object entity)
        {
            var mid = Ulid.NewId();
            mutations.Add(new V2Mutation
            {
                MutationId = mid,
                EntityType = type,
                EntityId = id,
                BaseVersion = baseVersion,
                Op = deleted ? "delete" : "upsert",
                Entity = JsonSerializer.SerializeToNode(entity, V2Json) as JsonObject ?? new JsonObject(),
            });
            sent[mid] = (type, id, updatedAt);
        }

        foreach (var t in _store.GetDirty())
            Add("task", t.Id, t.Rev, t.UpdatedAt, t.Deleted, t);

        foreach (var n in _store.GetDirtyNotes())
            Add("note", n.Id, n.Rev, n.UpdatedAt, n.Deleted, n);

        foreach (var a in _store.GetAlarms().Where(a => a.Dirty))
            Add("alarm", a.Id, a.Rev, a.UpdatedAt, a.Deleted, a);

        foreach (var s in ScheduleNoteHost?.Snapshot() ?? [])
            Add("schedule_note", s.Id, s.Rev, s.UpdatedAt, s.Deleted, s);

        if (mutations.Count == 0) return (0, 0, false);

        using var response = await SendV2Async(HttpMethod.Post, V2Url("/v2/push"),
            JsonContent.Create(new V2PushRequest { Mutations = mutations }, options: V2Json), ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(Describe(response.StatusCode));

        var payload = await response.Content.ReadFromJsonAsync<V2PushResponse>(V2Json, ct)
                      ?? new V2PushResponse();

        var uploaded = 0;
        var conflicts = 0;
        var needReset = false;
        foreach (var r in payload.Results)
        {
            if (r.Status == "reset") { needReset = true; continue; }
            if (r.Status == "conflict" || r.Status == "rejected") conflicts++;
            if (!sent.TryGetValue(r.MutationId, out var meta)) continue;
            if (r.Entity is null) continue;

            // 服务端最终值落地；rev 必须用 result.Version（entity 里的 rev 是提交时的旧值）
            switch (meta.Type)
            {
                case "task":
                    var t = r.Entity.Deserialize<TaskItem>(V2Json);
                    if (t is not null) { t.Rev = r.Version; if (_store.ApplyPushResultTask(t, meta.UpdatedAt)) uploaded++; }
                    break;
                case "note":
                    var n = r.Entity.Deserialize<NoteItem>(V2Json);
                    if (n is not null) { n.Rev = r.Version; if (_store.ApplyPushResultNote(n, meta.UpdatedAt)) uploaded++; }
                    break;
                case "alarm":
                    if (_store.ApplyPushResultAlarm(meta.Id, r.Version, meta.UpdatedAt)) uploaded++;
                    break;
                case "schedule_note":
                    var s = r.Entity.Deserialize<ScheduleNoteItem>(V2Json);
                    if (s is not null)
                    {
                        s.Rev = r.Version;
                        if ((ScheduleNoteHost?.ApplyServer([s]) ?? 0) > 0) uploaded++;
                    }
                    break;
            }
        }

        if (!needReset && payload.Cursor > 0) _store.SetV2Cursor(payload.Cursor);
        return (uploaded, conflicts, needReset);
    }

    /// <summary>
    /// 从游标按 seq 增量拉取，翻页直到 HasMore=false。每条变更带 version，直接写 rev。
    /// </summary>
    private async Task<int> PullV2Async(long cursor, CancellationToken ct, bool resetLocalFirst = false)
    {
        var applied = 0;
        var firstPage = true;
        while (true)
        {
            var url = V2Url($"/v2/pull?cursor={cursor}&limit=500");
            using var response = await SendV2Async(HttpMethod.Get, url, null, ct);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException(Describe(response.StatusCode));

            var payload = await response.Content.ReadFromJsonAsync<V2PullResponse>(V2Json, ct)
                          ?? new V2PullResponse();

            // 第一次成功拿到服务端响应后才清本地——清早了又拉不到就是纯丢数据
            if (firstPage && resetLocalFirst) _store.ResetForV2Bootstrap();
            firstPage = false;

            foreach (var c in payload.Changes)
            {
                switch (c.EntityType)
                {
                    case "task":
                        var t = c.Entity.Deserialize<TaskItem>(V2Json);
                        if (t is not null) { t.Rev = c.Version; if (_store.ApplyPulledTask(t)) applied++; }
                        break;
                    case "note":
                        var n = c.Entity.Deserialize<NoteItem>(V2Json);
                        if (n is not null) { n.Rev = c.Version; if (_store.ApplyPulledNote(n)) applied++; }
                        break;
                    case "alarm":
                        var a = c.Entity.Deserialize<AlarmItem>(V2Json);
                        if (a is not null) { a.Rev = c.Version; if (_store.ApplyPulledAlarm(a)) applied++; }
                        break;
                    case "schedule_note":
                        var s = c.Entity.Deserialize<ScheduleNoteItem>(V2Json);
                        if (s is not null)
                        {
                            s.Rev = c.Version;
                            if ((ScheduleNoteHost?.ApplyServer([s]) ?? 0) > 0) applied++;
                        }
                        break;
                }
            }

            if (payload.Cursor > 0) _store.SetV2Cursor(payload.Cursor);
            cursor = payload.Cursor;
            if (!payload.HasMore) break;
        }
        return applied;
    }

    /// <summary>与 v1 SendAsync 同理：先带 token，401 就清 token 重登再发一次。</summary>
    private async Task<HttpResponseMessage> SendV2Async(HttpMethod method, string url, HttpContent? content, CancellationToken ct)
    {
        if (_remote is null)
            throw new InvalidOperationException("v2 只支持远程模式，单机模式请关闭 DIDA_SYNC_PROTOCOL=v2");

        var token = await EnsureTokenAsync(ct);
        var response = await SendV2OnceAsync(method, url, content, token, ct);
        if (response.StatusCode != HttpStatusCode.Unauthorized) return response;

        response.Dispose();
        _store.SetMeta(TokenKey, string.Empty);
        var fresh = await LoginAsync(ct);
        return await SendV2OnceAsync(method, url, content, fresh, ct);
    }

    private async Task<HttpResponseMessage> SendV2OnceAsync(HttpMethod method, string url, HttpContent? content, string? token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, url) { Content = content };
        if (!string.IsNullOrWhiteSpace(token)) request.Headers.Add("X-Token", token);
        return await _http.SendAsync(request, ct);
    }
}