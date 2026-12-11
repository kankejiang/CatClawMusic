plugins {
    alias(libs.plugins.android.application)
    alias(libs.plugins.kotlin.compose)
    alias(libs.plugins.ksp)
    alias(libs.plugins.hilt)
}

android {
    namespace = "com.catclaw.music.kt"
    compileSdk = 37
    compileSdkMinor = 2

    defaultConfig {
        // 与 MAUI 版（com.catclaw.music / .debug）刻意分开：三包共存，A/B 对拍不被覆盖
        applicationId = "com.catclaw.music.kt"
        minSdk = 31
        targetSdk = 37
        versionCode = 223
        versionName = "2.2.3"

        // 清单原本只写 arm64-v8a；这里额外留 x86_64 是给 x86_64 安卓模拟器的安装路径，
        // 因为包里唯一的原生库（libandroidx.graphics.path.so）一旦只剩 arm64，
        // x86_64 设备会直接 INSTALL_FAILED_NO_MATCHING_ABIS。armeabi-v7a / x86 是真没设备要，裁掉。
        ndk {
            // 仅 arm64：x86_64 需要单独的 16KB 对齐 so（libquickjs 已重编为 arm64 单 ABI），
            // 且真机与发布包都用 arm64，去掉可减包体与构建时间
            abiFilters += setOf("arm64-v8a")
        }
    }

    buildTypes {
        debug {
            applicationIdSuffix = ".debug"
        }
        release {
            isMinifyEnabled = true
            isShrinkResources = true
            proguardFiles(
                getDefaultProguardFile("proguard-android-optimize.txt"),
                "proguard-rules.pro",
            )
            // 不在这里放签名：正式签名由发布管线注入，本地验证用 -Pandroid.injected.signing.* 挂 debug keystore
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }

    buildFeatures {
        compose = true
    }

    packaging {
        resources.excludes += "/META-INF/{AL2.0,LGPL2.1}"
        // 安装包体积：native 库（尤其 sherpa 的 onnxruntime 24.6MB）默认不压缩，
        // APK 会从 28MB 直接翻到 59MB。改成安装时解压，下载/传输体积能降回 ~33MB；
        // 代价是安装时多一步解压、占用空间略增，运行方式不变。
        jniLibs {
            useLegacyPackaging = true
        }
    }
}

dependencies {
    implementation(project(":core"))
    implementation(project(":data"))
    // 从 Lyrico 移植的 TagLib 标签读写（原生 JNI）
    implementation(project(":lyrico-audiotag"))
    implementation(project(":lyrico"))
    // 从 lx-music-mobile 移植的音乐源运行时
    implementation(project(":lxmusic"))

    implementation(libs.androidx.core.ktx)
    implementation("androidx.work:work-runtime-ktx:2.10.0")
    implementation(libs.androidx.activity.compose)
    implementation(libs.androidx.lifecycle.runtime.compose)
    implementation(libs.androidx.lifecycle.viewmodel.compose)
    implementation(libs.androidx.navigation.compose)

    implementation(platform(libs.androidx.compose.bom))
    implementation(libs.androidx.compose.ui)
    implementation(libs.androidx.compose.ui.graphics)
    implementation(libs.androidx.compose.material3)
    implementation(libs.nextlib.media3ext)
    implementation(libs.backdrop)
    // 背景模糊现成方案：替代自研的 RenderEffect 图层方案（后者真机不生效）
    implementation(libs.haze.android)
    // 离线语音输入：sherpa-onnx（与 DSH Go 同一套引擎；模型首次使用时下载，不进 APK）
    implementation("com.bihe0832.android:lib-sherpa-onnx:8.6.10")
    // Edge 在线语音合成（WebSocket）
    implementation(libs.okhttp)
    implementation("androidx.webkit:webkit:1.12.1")
    // Halcyon 的液态玻璃：miuix-blur + 搬来的 liquid 效果包
    implementation(libs.miuix.blur.android)
    implementation(libs.androidx.compose.ui.tooling.preview)
    debugImplementation(libs.androidx.compose.ui.tooling)

    implementation(libs.hilt.android)
    implementation(libs.androidx.hilt.navigation.compose)
    ksp(libs.hilt.compiler)

    testImplementation(libs.junit)
}
