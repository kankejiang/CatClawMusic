package com.catclaw.music.kt.ui.songid

import android.annotation.SuppressLint
import android.content.Context
import android.graphics.Color
import android.util.Base64
import android.view.View
import android.view.ViewGroup
import android.webkit.JavascriptInterface
import android.webkit.WebResourceRequest
import android.webkit.WebResourceResponse
import android.webkit.WebView
import android.webkit.WebViewClient
import androidx.webkit.WebViewAssetLoader
import java.nio.ByteBuffer
import java.nio.ByteOrder
import java.util.concurrent.atomic.AtomicBoolean

/**
 * 用隐藏 WebView 跑网易云 AFP WASM。
 *
 * assets/afp/afp.js 是 ncm-afp 的浏览器适配版：去掉了 Node 的 fs/path 依赖，
 * wasm 通过 WebViewAssetLoader 以 https 资源加载。PCM 直接作为 Float32Array 传进去，
 * 不经过 MP3 解码，所以不需要把录音落盘。
 */
internal class AfpEncoder(
    context: Context,
    parent: ViewGroup,
    private val onResult: (Result<String>) -> Unit,
) {
    private val appContext = context.applicationContext
    private val done = AtomicBoolean(false)
    private var ready = false
    private var pending: Pair<FloatArray, Int>? = null
    private var timeoutRunnable: Runnable? = null
    private val mainHandler = android.os.Handler(android.os.Looper.getMainLooper())

    @SuppressLint("SetJavaScriptEnabled")
    private val webView = WebView(appContext).apply {
        setBackgroundColor(Color.TRANSPARENT)
        alpha = 0f
        settings.javaScriptEnabled = true
        settings.domStorageEnabled = true
        settings.allowContentAccess = false
        settings.allowFileAccess = false
        settings.mediaPlaybackRequiresUserGesture = false
        addJavascriptInterface(Bridge(), "AfpBridge")
        val loader = WebViewAssetLoader.Builder()
            .addPathHandler("/assets/", WebViewAssetLoader.AssetsPathHandler(appContext))
            .build()
        webViewClient = object : WebViewClient() {
            override fun shouldInterceptRequest(view: WebView?, request: WebResourceRequest?): WebResourceResponse? {
                return request?.url?.let(loader::shouldInterceptRequest)
            }

            override fun onPageFinished(view: WebView?, url: String?) {
                ready = true
                pending?.let { (pcm, seconds) ->
                    pending = null
                    start(pcm, seconds)
                }
            }
        }
        loadUrl("https://appassets.androidplatform.net/assets/afp/afp.html")
    }

    init {
        parent.addView(webView, ViewGroup.LayoutParams(1, 1))
        webView.visibility = View.VISIBLE
    }

    fun encode(pcm: FloatArray, seconds: Int) {
        armTimeout()
        if (!ready) {
            pending = pcm to seconds
            return
        }
        start(pcm, seconds)
    }

    private fun armTimeout() {
        timeoutRunnable?.let(mainHandler::removeCallbacks)
        val runnable = Runnable {
            if (!done.get()) deliver(Result.failure(IllegalStateException("指纹生成超时")))
        }
        timeoutRunnable = runnable
        mainHandler.postDelayed(runnable, 20_000L)
    }

    private fun start(pcm: FloatArray, seconds: Int) {
        if (done.get()) return
        if (pcm.isEmpty()) {
            deliver(Result.failure(IllegalArgumentException("没有录到声音")))
            return
        }
        val bytes = ByteArray(pcm.size * 4)
        ByteBuffer.wrap(bytes).order(ByteOrder.LITTLE_ENDIAN).asFloatBuffer().put(pcm)
        val base64 = Base64.encodeToString(bytes, Base64.NO_WRAP)
        val js = "window.Afp.encode('$base64', $seconds)"
        webView.evaluateJavascript(js, null)
    }

    fun release() {
        timeoutRunnable?.let(mainHandler::removeCallbacks)
        timeoutRunnable = null
        runCatching { webView.removeJavascriptInterface("AfpBridge") }
        runCatching { webView.loadUrl("about:blank") }
        runCatching { webView.destroy() }
        (webView.parent as? ViewGroup)?.removeView(webView)
    }

    private fun deliver(result: Result<String>) {
        if (!done.compareAndSet(false, true)) return
        timeoutRunnable?.let(mainHandler::removeCallbacks)
        timeoutRunnable = null
        mainHandler.post { onResult(result) }
    }

    private inner class Bridge {
        @JavascriptInterface
        fun onEncoded(raw: String) {
            if (raw.length <= 64) {
                deliver(Result.failure(IllegalStateException("指纹太短")))
            } else {
                deliver(Result.success(raw))
            }
        }

        @JavascriptInterface
        fun onError(message: String) {
            deliver(Result.failure(IllegalStateException(message.ifBlank { "指纹生成失败" })))
        }
    }

}
