package com.catclaw.music.kt.lxmusic.scripts

import android.content.Context
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json

/**
 * 用户音源脚本的本地存储。
 *
 * 与项目其他设置一致用 SharedPreferences；整表以一个 JSON 字符串存，
 * 脚本数量少（个位数），不需要 Room。
 */
class LxScriptStore(context: Context) {

    private val prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE)
    private val json = Json { ignoreUnknownKeys = true; isLenient = true; prettyPrint = true }

    fun list(): List<LxScriptInfo> = runCatching {
        val raw = prefs.getString(KEY_SCRIPTS, null) ?: return emptyList()
        json.decodeFromString<List<StoredScript>>(raw).map { it.toInfo() }
    }.getOrDefault(emptyList())

    fun save(scripts: List<LxScriptInfo>) {
        val stored = scripts.map { StoredScript.from(it) }
        prefs.edit().putString(KEY_SCRIPTS, json.encodeToString(stored)).apply()
    }

    fun upsert(script: LxScriptInfo) {
        val all = list().toMutableList()
        val index = all.indexOfFirst { it.id == script.id }
        if (index >= 0) all[index] = script else all += script
        save(all)
    }

    fun delete(id: String) {
        save(list().filterNot { it.id == id })
    }

    fun setEnabled(id: String, enabled: Boolean) {
        save(list().map { if (it.id == id) it.copy(enabled = enabled) else it })
    }

    /**
     * 调整脚本优先级：取链时按列表顺序逐个尝试，越靠前越优先。
     * @return 调整后的完整列表（越界时原样返回）
     */
    fun move(id: String, delta: Int): List<LxScriptInfo> {
        val all = list().toMutableList()
        val index = all.indexOfFirst { it.id == id }
        val target = index + delta
        if (index < 0 || target !in all.indices) return all
        val item = all.removeAt(index)
        all.add(target, item)
        save(all)
        return all
    }

    @Serializable
    private data class StoredScript(
        val id: String,
        val name: String,
        val description: String = "",
        val version: String = "",
        val author: String = "",
        val homepage: String = "",
        val script: String,
        val enabled: Boolean = true,
    ) {
        fun toInfo() = LxScriptInfo(id, name, description, version, author, homepage, script, enabled)

        companion object {
            fun from(info: LxScriptInfo) = StoredScript(
                id = info.id,
                name = info.name,
                description = info.description,
                version = info.version,
                author = info.author,
                homepage = info.homepage,
                script = info.script,
                enabled = info.enabled,
            )
        }
    }

    private companion object {
        const val PREFS = "lx_music"
        const val KEY_SCRIPTS = "user_scripts"
    }
}
