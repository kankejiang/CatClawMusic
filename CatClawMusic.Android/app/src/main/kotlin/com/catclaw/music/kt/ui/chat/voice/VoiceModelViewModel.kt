package com.catclaw.music.kt.ui.chat.voice

import androidx.lifecycle.ViewModel
import androidx.lifecycle.viewModelScope
import dagger.hilt.android.lifecycle.HiltViewModel
import javax.inject.Inject
import kotlinx.coroutines.flow.StateFlow

/**
 * 语音模型状态宿主：聊天页和「AI 设置」里的语音卡片共用同一个 [VoiceModelManager] 单例，
 * 所以一处下载/删除，另一处立刻能看到进度变化。
 */
@HiltViewModel
class VoiceModelViewModel @Inject constructor(
    val manager: VoiceModelManager,
) : ViewModel() {

    val state: StateFlow<VoiceModelManager.State> = manager.state

    fun download() = manager.download()

    fun cancelDownload() = manager.cancelDownload()

    fun delete() = manager.delete()

    fun refresh() = manager.refresh()

    override fun onCleared() {
        // 下载不随页面销毁而中断（用户可能边下边退出设置页）；识别器由聊天页自己释放
        super.onCleared()
    }
}
