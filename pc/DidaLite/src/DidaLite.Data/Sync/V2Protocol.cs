using System.Text.Json.Nodes;

namespace DidaLite.Data.Sync;

/// <summary>
/// v2 同步协议（借鉴 Rust 重写的三根支柱：服务器单调 seq + base_version 乐观并发 + mutation_id 幂等）。
/// 与旧 /sync 双栈共存：旧客户端继续走 /sync，新客户端走 /v2/*。
/// 实体用 JsonObject 承载，字段级三方合并对所有实体类型通用，不为每种实体各写一套。
/// </summary>

/// <summary>POST /v2/push 请求体：一批带基线与幂等键的变更。</summary>
public sealed class V2PushRequest
{
    public List<V2Mutation> Mutations { get; set; } = [];
}

/// <summary>一条待推送的变更。</summary>
public sealed class V2Mutation
{
    /// <summary>客户端生成的幂等键（UUID）。超时重发同 ID 直接返回上次结果，不重复生效。</summary>
    public string MutationId { get; set; } = string.Empty;

    /// <summary>实体类型：task / note / alarm / schedule_note。</summary>
    public string EntityType { get; set; } = string.Empty;

    public string EntityId { get; set; } = string.Empty;

    /// <summary>客户端是基于服务器第几版改的。0 = 认为服务器上不存在（新建）。</summary>
    public long BaseVersion { get; set; }

    /// <summary>upsert / delete。delete 也是墓碑 upsert，实体里带 deleted=true。</summary>
    public string Op { get; set; } = "upsert";

    /// <summary>改后的实体（snake_case 字段）。</summary>
    public JsonObject Entity { get; set; } = new();
}

/// <summary>POST /v2/push 响应。</summary>
public sealed class V2PushResponse
{
    public List<V2MutationResult> Results { get; set; } = [];
    public long Cursor { get; set; }
    public long ServerTime { get; set; }
}

/// <summary>单条变更的裁决结果。</summary>
public sealed class V2MutationResult
{
    public string MutationId { get; set; } = string.Empty;

    /// <summary>
    /// accepted：base==head 直接接受；merged：base&lt;head 三方合并成功；
    /// conflict：同一字段双方都改，服务端值保留（conflicts 列出字段）；
    /// rejected：严格更旧的基线且无冲突可判；reset：base&gt;head，服务器被重置，要求重拉快照。
    /// </summary>
    public string Status { get; set; } = string.Empty;

    public long Version { get; set; }

    /// <summary>conflict/reset 时给客户端看的说明。</summary>
    public string? Reason { get; set; }

    /// <summary>冲突字段列表。</summary>
    public List<string> Conflicts { get; set; } = [];

    /// <summary>服务端最终值（客户端据此纠正本地，保证收敛）。</summary>
    public JsonObject? Entity { get; set; }
}

/// <summary>GET /v2/pull 响应：按 seq 增量返回变更，天然有序，与任何机器时钟无关。</summary>
public sealed class V2PullResponse
{
    public List<V2Change> Changes { get; set; } = [];
    public long Cursor { get; set; }
    public bool HasMore { get; set; }
    public long ServerTime { get; set; }
}

public sealed class V2Change
{
    public long Seq { get; set; }
    public string EntityType { get; set; } = string.Empty;
    public string EntityId { get; set; } = string.Empty;
    public string Op { get; set; } = string.Empty;
    public long Version { get; set; }
    public JsonObject Entity { get; set; } = new();
}

/// <summary>GET /v2/snapshot 响应：新客户端首次同步或 base&gt;head 重置时取的全量最新快照。</summary>
public sealed class V2SnapshotResponse
{
    public long Cursor { get; set; }
    public Dictionary<string, List<JsonObject>> Items { get; set; } = new(StringComparer.Ordinal);
    public long ServerTime { get; set; }
}