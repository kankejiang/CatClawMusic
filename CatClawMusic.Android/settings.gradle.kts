pluginManagement {
    repositories {
        google()
        mavenCentral()
        gradlePluginPortal()
    }
}

dependencyResolutionManagement {
    repositoriesMode.set(RepositoriesMode.FAIL_ON_PROJECT_REPOS)
    repositories {
        google()
        mavenCentral()
        // seven332/quickjs-android（git commit 版本制品）
        maven("https://jitpack.io")
    }
}

rootProject.name = "CatClawMusic.Android"

include(":app")
include(":core")
include(":data")
// 从 Lyrico（Apache-2.0）移植的 TagLib JNI 标签读写层
include(":lyrico-audiotag")
// 从 Lyrico 移植的业务层（源插件运行时 / 搜索 / 批量 / 独立数据库）
include(":lyrico")
// 从 lx-music-mobile 移植的音乐源运行时（搜索/榜单/歌单/歌词，QuickJS）
include(":lxmusic")
