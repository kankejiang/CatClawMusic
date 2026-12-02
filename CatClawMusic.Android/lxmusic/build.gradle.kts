// LX 音乐能力移植层：把 lx-music-mobile（Apache-2.0）的 JS 音乐源跑在 QuickJS 上。
// 参考源码：https://github.com/lyswhut/lx-music-mobile （v1.9.4）
//
// 与 app 的分工：
//   :app    —— Compose 页面（LX 入口、搜索、榜单、歌单）
//   :lxmusic —— 本模块：QuickJS 运行时 + 宿主桥 + lx-core.js（esbuild 产物）
//   :core   —— 既有模型与播放内核（本模块只依赖模型与日志）
plugins {
    alias(libs.plugins.android.library)
    alias(libs.plugins.kotlin.serialization)
    alias(libs.plugins.ksp)
    alias(libs.plugins.hilt)
}

android {
    namespace = "com.catclaw.music.kt.lxmusic"
    compileSdk = 37
    compileSdkMinor = 2

    defaultConfig {
        minSdk = 31
        testInstrumentationRunner = "androidx.test.runner.AndroidJUnitRunner"
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    testOptions {
        unitTests.isReturnDefaultValues = true
    }
}

ksp {
    // 独立数据库：不碰 catclaw.db，SchemaParityTest 不受影响
    arg("room.schemaLocation", "$projectDir/schemas")
    arg("room.warnOnMigrationMissing", "true")
}

dependencies {
    api(project(":core"))

    implementation(libs.androidx.core.ktx)
    implementation(libs.kotlinx.coroutines.android)
    implementation(libs.kotlinx.serialization.json)
    implementation(libs.okhttp)

    // LX 需要 executePendingJob()：用户脚本的 async/await 全靠宿主泵微任务，
    // 故这里用 seven332 的打包（:lyrico 仍用 app.cash 那版，两者 so 不同名不会冲突）
    implementation(libs.quickjs332)

    // lx 原始歌曲 JSON 的本地缓存（lx_song_meta），独立库 lx.db，不碰 catclaw.db
    api(libs.androidx.room.runtime)
    api(libs.androidx.room.ktx)
    ksp(libs.androidx.room.compiler)

    implementation(libs.hilt.android)
    ksp(libs.hilt.compiler)

    testImplementation(libs.junit)
    testImplementation(libs.kotlinx.coroutines.test)

    androidTestImplementation(libs.androidx.test.runner)
    androidTestImplementation(libs.androidx.test.ext.junit)
}
