// 把 lx-music-mobile 的音乐源 JS 打成 QuickJS 可加载的单文件。
//
// 为什么需要这个脚本：lx 的源实现直接跑在 RN 上，引用了 6 类 RN/宿主模块。
// 这里用 esbuild 的 onResolve 把它们换成 tools/lx-bundle/src/shims 下的替身，
// 其余源码保持一字不改；升级 lx 只需更新 LX_SRC 指向的源码后重跑。
//
// 用法：node build.mjs
//      LX_SRC=D:/path/to/lx-music-mobile/src node build.mjs
import { build } from 'esbuild'
import fs from 'node:fs'
import path from 'node:path'
import { fileURLToPath } from 'node:url'

const here = path.dirname(fileURLToPath(import.meta.url))
const LX_SRC = path.resolve(process.env.LX_SRC || 'C:/Code/lx-music-mobile/src')
const OUT_FILE = path.resolve(
  here,
  '../../CatClawMusic.Android/lxmusic/src/main/assets/lx/lx-core.js',
)

const shim = name => path.join(here, 'src', 'shims', name)
const MUSIC_SDK_DIR = path.resolve(LX_SRC, 'utils', 'musicSdk')

/** 解析 lx 源码里的 `@/xxx`：补全扩展名与目录 index。 */
function resolveLx(rel) {
  const base = path.resolve(LX_SRC, rel)
  const candidates = [
    base,
    `${base}.js`,
    `${base}.ts`,
    `${base}.jsx`,
    `${base}.tsx`,
    path.join(base, 'index.js'),
    path.join(base, 'index.ts'),
  ]
  for (const candidate of candidates) {
    if (fs.existsSync(candidate) && fs.statSync(candidate).isFile()) return candidate
  }
  return base
}

if (!fs.existsSync(path.join(LX_SRC, 'utils', 'musicSdk', 'index.js'))) {
  console.error(`[lx-bundle] 找不到 lx 源码：${LX_SRC}`)
  console.error('           请设置 LX_SRC 指向 lx-music-mobile/src')
  process.exit(1)
}

/** 只对 musicSdk 子树生效的替身解析。 */
const lxShimPlugin = {
  name: 'lx-shim',
  setup(b) {
    b.onResolve({ filter: /^@\// }, args => {
      if (args.path === '@/utils/request') return { path: shim('request.js') }
      if (args.path === '@/utils/nativeModules/crypto') return { path: shim('crypto.js') }
      if (args.path === '@/store/setting/state') return { path: shim('settingState.js') }
      return { path: resolveLx(args.path.slice(2)) }
    })

    b.onResolve({ filter: /^react-native-background-timer$/ }, () => ({ path: shim('timer.js') }))
    b.onResolve({ filter: /^react-native-quick-md5$/ }, () => ({ path: shim('md5.js') }))
    b.onResolve({ filter: /^react-native-quick-base64$/ }, () => ({ path: shim('quick-base64.js') }))

    b.onResolve({ filter: /(^|\/)request(\.js|\.ts)?$/ }, args => {
      if (!args.importer.startsWith(MUSIC_SDK_DIR)) return null
      return { path: shim('request.js') }
    })

    b.onResolve({ filter: /(^\.\.\/)+index(\.js|\.ts)?$/ }, args => {
      if (!args.importer.startsWith(MUSIC_SDK_DIR)) return null
      return { path: shim('lx-utils.js') }
    })
  },
}

/**
 * 移植补丁：kw 榜单歌曲接口兜底。
 *
 * lx 1.9.4 的 `kw/leaderboard.js` 用 `https://wbd.kuwo.cn/api/bd/bang/bang_info` +
 * `wbdCrypto`（AES-128-ECB + MD5 签名）取榜单歌曲。2026-11 起该接口对 1.9.4 的
 * 参数一律返回 `{"code":10006,"msg":"DECRYPT_ERROR"}`（服务端换了 key/校验），
 * lx 上游 master 也还是同一份实现——表现为「榜单列表能看，点进去一直 try max num」。
 *
 * 这里把 getList 换成酷我旧版榜单接口 `kbangserver.kuwo.cn/ksong.s`（仍可用，
 * 返回旧格式 musiclist），并映射成 lx 的歌曲结构。图片字段旧接口没有，留空走首字封面。
 * 若上游以后修复 wbd 接口，删掉这个补丁重建即可。
 */
const KW_LEADERBOARD_PATCH = `  getList(id, page, retryNum = 0) {
    if (++retryNum > 3) return Promise.reject(new Error('try max num'))
    const board = boardList.find(b => b.id === id)
    const bangid = board ? board.bangid : String(id).replace(/^kw__/, '')
    const requestUrl = 'http://kbangserver.kuwo.cn/ksong.s?from=pc&fmt=json&pn=' + (page - 1) +
      '&rn=' + this.limit + '&type=bang&data=content&id=' + bangid +
      '&show_copyright_off=0&pcmp4=1&isbang=1'
    const request = httpFetch(requestUrl, { cache: 'default' }).promise
    return request.then(({ statusCode, body }) => {
      let data = null
      try {
        data = typeof body === 'string' ? JSON.parse(body) : body
      } catch (e) {}
      if (statusCode !== 200 || !data || !Array.isArray(data.musiclist)) return this.getList(id, page, retryNum)
      return {
        total: parseInt(data.num || data.musiclist.length) || data.musiclist.length,
        list: this.convertBangList(data.musiclist),
        limit: this.limit,
        page,
        source: 'kw',
      }
    })
  },

  convertBangList(rawList) {
    return rawList.map(item => {
      const duration = parseInt(item.song_duration || item.duration || 0)
      return {
        singer: formatSinger(decodeName(item.artist)),
        name: decodeName(item.name),
        albumName: decodeName(item.album),
        albumId: item.albumid,
        songmid: String(item.id),
        source: 'kw',
        interval: formatPlayTime(duration),
        img: '',
        lrc: null,
        otherSource: null,
        types: (function () {
          const formats = String(item.formats || '').toUpperCase()
          const out = []
          // 旧榜单接口的 formats 是 'ALFLAC|MP3H|MP3128|…'，据此补出音质徽标与取链降级依据
          if (formats.indexOf('ALFLAC') >= 0 || formats.indexOf('FLAC') >= 0) out.push({ type: 'flac', size: '' })
          if (formats.indexOf('MP3H') >= 0) out.push({ type: '320k', size: '' })
          if (formats.indexOf('MP3128') >= 0) out.push({ type: '128k', size: '' })
          if (!out.length) out.push({ type: '128k', size: '' })
          return out
        })(),
        _types: {},
        typeUrl: {},
      }
    })
  },
`

function patchKwLeaderboard(source) {
  const startMarker = '  getList(id, page, retryNum = 0) {'
  const start = source.indexOf(startMarker)
  const endMatch = /\r?\n  \/\/ getDetailPageUrl\(id\) \{/.exec(source.slice(start + startMarker.length))
  if (start < 0 || endMatch == null) {
    throw new Error('[lx-bundle] kw/leaderboard.js 结构变了，kw 榜单兜底补丁无法应用；请检查 lx 源码')
  }
  const end = start + startMarker.length + endMatch.index
  return source.slice(0, start) + KW_LEADERBOARD_PATCH + source.slice(end)
}

/** 对 lx 源码打可复现的移植补丁（不改 lx 仓库工作区）。 */
const lxPatchPlugin = {
  name: 'lx-patch',
  setup(b) {
    b.onLoad({ filter: /[\\/]musicSdk[\\/]kw[\\/]leaderboard\.js$/ }, args => {
      const original = fs.readFileSync(args.path, 'utf8')
      return { contents: patchKwLeaderboard(original), loader: 'js' }
    })
    // QuickJS 不支持已废弃的 `RegExp.$1` 静态属性（调用后恒为空），源码里三处用到：
    // kw 歌词解析取时间、mg 歌曲时长、mg 旧榜单 JSON。改为用 exec 返回值的捕获组。
    b.onLoad({ filter: /[\\/]musicSdk[\\/]kw[\\/]lyric\.js$/ }, args => {
      const original = fs.readFileSync(args.path, 'utf8')
      return { contents: replaceOrThrow(original, 'let time = RegExp.$1', 'let time = result[1]', 'kw/lyric.js'), loader: 'js' }
    })
    b.onLoad({ filter: /[\\/]musicSdk[\\/]mg[\\/]musicInfo\.js$/ }, args => {
      let source = fs.readFileSync(args.path, 'utf8')
      source = replaceOrThrow(
        source,
        'const intervalTest = /(\\d\\d:\\d\\d)$/.test(item.length)',
        'const intervalMatch = /(\\d\\d:\\d\\d)$/.exec(item.length || \'\')',
        'mg/musicInfo.js (test)',
      )
      source = replaceOrThrow(source, 'interval: intervalTest ? RegExp.$1 : null,', 'interval: intervalMatch ? intervalMatch[1] : null,', 'mg/musicInfo.js (value)')
      return { contents: source, loader: 'js' }
    })
    b.onLoad({ filter: /[\\/]musicSdk[\\/]mg[\\/]temp[\\/]leaderboard-old\.js$/ }, args => {
      const original = fs.readFileSync(args.path, 'utf8')
      return {
        contents: replaceOrThrow(original, 'const datas = JSON.parse(RegExp.$1)', 'const datas = JSON.parse(listData[1])', 'mg/leaderboard-old.js'),
        loader: 'js',
      }
    })
  },
}

function replaceOrThrow(source, from, to, file) {
  if (!source.includes(from)) throw new Error(`[lx-bundle] ${file} 结构变了，补丁无法应用：${from}`)
  return source.split(from).join(to)
}

const startedAt = Date.now()
await build({
  entryPoints: [path.join(here, 'src', 'entry.js')],
  outfile: OUT_FILE,
  bundle: true,
  format: 'iife',
  // 关键：ES2016 会触发 esbuild 把 async/await 降级为生成器 + Promise 辅助函数，
  // 配合同步 Promise，整条链在 evaluate 内同步完成。
  target: 'es2016',
  platform: 'neutral',
  mainFields: ['module', 'main'],
  // lx 源码在仓库外，依赖解析仍需落到本工具的 node_modules
  nodePaths: [path.join(here, 'node_modules')],
  // QuickJS 原生支持 BigInt（mg 的 mrc 解密用）
  supported: { bigint: true },
  legalComments: 'none',
  logLevel: 'info',
  plugins: [lxShimPlugin, lxPatchPlugin],
})

const size = fs.statSync(OUT_FILE).size
console.log(`[lx-bundle] 输出 ${path.relative(here, OUT_FILE)}`)
console.log(`[lx-bundle] 体积 ${(size / 1024).toFixed(1)} KB，耗时 ${Date.now() - startedAt} ms`)
