/**
 * `@/store/setting/state` 的静态替身。
 *
 * lx 的源实现只读两个键：
 *   - `common.apiSource`：本移植暂无内置取链 API，固定 user_api（与 lx 无脚本时一致）
 *   - `player.playQuality`：由门面按调用方传入覆盖（默认 320k）
 */
const setting = {
  'common.apiSource': 'user_api',
  'player.playQuality': '320k',
  'player.isS2t': false,
}

export default {
  setting,
  setSetting(key, value) {
    setting[key] = value
  },
}
