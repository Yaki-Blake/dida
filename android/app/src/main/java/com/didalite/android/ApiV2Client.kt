package com.didalite.android

import org.json.JSONArray
import org.json.JSONObject
import java.net.HttpURLConnection
import java.net.URL

/**
 * v2 同步协议的 HTTP 客户端。与 v1 的 Api 完全分开：路径 /v2/push、/v2/pull，
 * 鉴权同样走 X-Token。401 时上层（SyncEngineV2）负责清 token 重登后重试。
 */
object ApiV2Client {

    /** POST /v2/push。返回每条变更的裁决结果和新的全局游标。 */
    fun push(base: String, token: String?, mutations: List<V2Mutation>): V2PushPayload {
        val arr = JSONArray()
        mutations.forEach { arr.put(it.toJson()) }
        val body = JSONObject().put("mutations", arr)
        return V2Codec.parsePush(request("$base/v2/push", "POST", body, token))
    }

    /** GET /v2/pull?cursor=seq&limit=500，按全局 seq 增量拉取。 */
    fun pull(base: String, token: String?, cursor: Long, limit: Int = 500): V2PullPayload =
        V2Codec.parsePull(request("$base/v2/pull?cursor=$cursor&limit=$limit", "GET", null, token))

    private fun request(url: String, method: String, body: JSONObject?, token: String?): String {
        val conn = (URL(url).openConnection() as HttpURLConnection).apply {
            requestMethod = method
            connectTimeout = 8000
            readTimeout = 10000
            setRequestProperty("Accept", "application/json")
            if (!token.isNullOrEmpty()) setRequestProperty("X-Token", token)
        }
        try {
            if (body != null) {
                conn.doOutput = true
                conn.setRequestProperty("Content-Type", "application/json; charset=utf-8")
                conn.outputStream.use { it.write(body.toString().toByteArray(Charsets.UTF_8)) }
            }
            val code = conn.responseCode
            val text = (if (code in 200..299) conn.inputStream else conn.errorStream)
                ?.bufferedReader(Charsets.UTF_8)?.use { it.readText() } ?: ""
            if (code !in 200..299) {
                val detail = try { JSONObject(text).optString("error") } catch (_: Exception) { "" }
                throw ApiException(code, if (detail.isNotEmpty()) detail else "HTTP $code")
            }
            return text
        } finally {
            conn.disconnect()
        }
    }
}