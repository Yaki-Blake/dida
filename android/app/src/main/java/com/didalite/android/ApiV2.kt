package com.didalite.android

import org.json.JSONArray
import org.json.JSONObject

/**
 * v2 同步协议的数据契约（对齐 PC 端 V2Protocol.cs，JSON 全 snake_case）。
 * 三根支柱：服务端单调 version 权威 + base_version 乐观并发 + mutation_id 幂等。
 * 与旧 /sync 双栈共存：默认仍走 v1，只有显式开启 v2 才用这里的类型。
 */

/** POST /v2/push 的一条变更。entity 是 snake_case 字段的实体 JSON。 */
data class V2Mutation(
    val mutationId: String,
    val entityType: String,   // task / note / alarm / schedule_note
    val entityId: String,
    val baseVersion: Long,     // 客户端基于服务器第几版改的；0 = 认为服务器上不存在
    val op: String,            // upsert / delete（delete 也是墓碑 upsert，实体带 deleted=true）
    val entity: JSONObject,
) {
    fun toJson(): JSONObject = JSONObject().apply {
        put("mutation_id", mutationId)
        put("entity_type", entityType)
        put("entity_id", entityId)
        put("base_version", baseVersion)
        put("op", op)
        put("entity", entity)
    }
}

/** 服务端对单条变更的裁决结果。 */
data class V2MutationResult(
    val mutationId: String,
    val status: String,        // accepted / merged / conflict / rejected / reset
    val version: Long,
    val reason: String? = null,
    val conflicts: List<String> = emptyList(),
    val entity: JSONObject? = null,   // 服务端最终值，客户端据此纠正本地
)

/** POST /v2/push 响应。 */
data class V2PushPayload(
    val results: List<V2MutationResult>,
    val cursor: Long,
    val serverTime: Long = 0,
)

/** GET /v2/pull 的一条增量变更。version 直接写进本地 rev。 */
data class V2Change(
    val seq: Long,
    val entityType: String,
    val entityId: String,
    val op: String,
    val version: Long,
    val entity: JSONObject,
)

/** GET /v2/pull 响应。 */
data class V2PullPayload(
    val changes: List<V2Change>,
    val cursor: Long,
    val hasMore: Boolean,
    val serverTime: Long = 0,
)

/** v2 协议解析：把服务端 JSON 收敛成上面的类型。 */
object V2Codec {
    fun parsePush(text: String): V2PushPayload {
        val o = JSONObject(text)
        val results = mutableListOf<V2MutationResult>()
        o.optJSONArray("results")?.let { arr ->
            for (i in 0 until arr.length()) {
                val r = arr.getJSONObject(i)
                val conflicts = mutableListOf<String>()
                r.optJSONArray("conflicts")?.let { ca ->
                    for (j in 0 until ca.length()) conflicts.add(ca.optString(j))
                }
                results.add(V2MutationResult(
                    mutationId = r.optString("mutation_id"),
                    status = r.optString("status"),
                    version = r.optLong("version"),
                    reason = r.optStringOrNull("reason"),
                    conflicts = conflicts,
                    entity = r.optJSONObject("entity"),
                ))
            }
        }
        return V2PushPayload(results, o.optLong("cursor"), o.optLong("server_time"))
    }

    fun parsePull(text: String): V2PullPayload {
        val o = JSONObject(text)
        val changes = mutableListOf<V2Change>()
        o.optJSONArray("changes")?.let { arr ->
            for (i in 0 until arr.length()) {
                val c = arr.getJSONObject(i)
                changes.add(V2Change(
                    seq = c.optLong("seq"),
                    entityType = c.optString("entity_type"),
                    entityId = c.optString("entity_id"),
                    op = c.optString("op"),
                    version = c.optLong("version"),
                    entity = c.optJSONObject("entity") ?: JSONObject(),
                ))
            }
        }
        return V2PullPayload(changes, o.optLong("cursor"), o.optBoolean("has_more"), o.optLong("server_time"))
    }

    private fun JSONObject.optStringOrNull(key: String): String? =
        if (has(key) && !isNull(key)) optString(key) else null
}