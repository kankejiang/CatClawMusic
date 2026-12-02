/**
 * 宿主门面：`__lxCall(method, paramsJson)` 同步返回 JSON 字符串。
 *
 * 所有 lx 源实现都保持原样；这里只做三件事：
 *   1. 把 Promise 结果同步展开（打包时 async/await 已降级 + 全局同步 Promise）；
 *   2. 归一化各源略有差异的返回形态（`{promise}` / 直接 Promise）；
 *   3. 多源搜索聚合。
 */
import './prelude.js'
import musicSdk, { init as sdkInit } from '@/utils/musicSdk'
import { toOldMusicInfo } from './shims/lx-utils.js'
import { httpFetch } from './shims/request.js'
import { inflate } from 'pako'
import kwLyric from '@/utils/musicSdk/kw/lyric'

const SOURCE_IDS = ['kw', 'kg', 'tx', 'wy', 'mg']

/** 同步展开 thenable / `{promise}`；同步模式下必然已 settle。 */
function unwrap(value) {
  if (value && typeof value.then === 'function') {
    let done = false
    let out
    let err
    value.then(v => { out = v; done = true }, e => { err = e; done = true })
    if (!done) throw new Error('async call did not settle synchronously')
    if (err) throw err
    return out
  }
  if (value && typeof value === 'object' && 'promise' in value) return unwrap(value.promise)
  return value
}

function getSource(id) {
  const source = musicSdk[id]
  if (!source) throw new Error(`unknown source: ${id}`)
  return source
}

function toOld(info) {
  if (!info) return info
  // 新结构（带 meta.songId）自动转回 lx 源实现期望的扁平结构
  return info.meta && info.meta.songId ? toOldMusicInfo(info) : info
}

function searchOne(sourceId, name, singer, page, limit) {
  const source = musicSdk[sourceId]
  if (!source || !source.musicSearch) return null
  const keyword = `${name || ''} ${singer || ''}`.trim()
  const result = unwrap(source.musicSearch.search(keyword, page || 1, limit || 30))
  return result || null
}

const handlers = {
  init() {
    unwrap(sdkInit())
    return {
      sources: musicSdk.sources,
      supportQuality: musicSdk.supportQuality,
    }
  },

  sources() {
    return musicSdk.sources
  },

  search({ source, sources, name, singer, page, limit }) {
    const ids = sources && sources.length ? sources : source ? [source] : SOURCE_IDS
    const out = []
    for (const id of ids) {
      try {
        const item = searchOne(id, name, singer, page, limit)
        if (item && item.list) out.push(item)
      } catch (e) {
        __lxHost.log('warn', `Lx/${id}`, `search failed: ${e && e.message}`)
      }
    }
    return out
  },

  tipSearch({ source, str }) {
    const item = getSource(source)
    if (!item.tipSearch) return []
    return unwrap(item.tipSearch.search(str)) || []
  },

  hotSearch({ source }) {
    const item = getSource(source)
    if (!item.hotSearch) return []
    return unwrap(item.hotSearch.getList()) || []
  },

  leaderboardList({ source }) {
    const item = getSource(source)
    if (!item.leaderboard) return []
    return unwrap(item.leaderboard.getBoards()) || []
  },

  leaderboardSongs({ source, id, page }) {
    const item = getSource(source)
    if (!item.leaderboard) throw new Error('leaderboard unsupported')
    return unwrap(item.leaderboard.getList(id, page || 1))
  },

  songListTags({ source }) {
    const item = getSource(source)
    if (!item.songList) return []
    return unwrap(item.songList.getTags()) || []
  },

  songLists({ source, sortId, tagId, page }) {
    const item = getSource(source)
    if (!item.songList) return []
    return unwrap(item.songList.getList(sortId || 'hot', tagId || '', page || 1))
  },

  songListSongs({ source, id, page }) {
    const item = getSource(source)
    if (!item.songList) throw new Error('songList unsupported')
    return unwrap(item.songList.getListDetail(id, page || 1))
  },

  /** 歌单排序项（最新/最热/推荐…）：直接读源里的 songList.sortList。 */
  songListSorts({ source }) {
    const item = getSource(source)
    const sorts = item.songList && item.songList.sortList
    return Array.isArray(sorts) ? sorts : []
  },

/**
 * 搜索歌单（lx 移动端「搜索类型：音乐 / 歌单」）。
 *
 * 各源 `songList.search(text, page, limit)` 返回
 * `{ list: [{ play_count, id, author, name, img, desc, total, source }], total, limit, source }`，
 * 与歌曲搜索一样支持多源聚合；这里补齐 `page/allPage` 供宿主分页。
 */
  songListSearch({ source, sources, name, page, limit }) {
    const ids = sources && sources.length ? sources : source ? [source] : SOURCE_IDS
    const currentPage = page || 1
    const pageSize = limit || 20
    const out = []
    for (const id of ids) {
      try {
        const item = musicSdk[id]
        if (!item || !item.songList || !item.songList.search) continue
        const result = unwrap(item.songList.search(name, currentPage, pageSize))
        if (!result || !result.list) continue
        const total = parseInt(result.total) || result.list.length
        out.push({
          source: id,
          list: result.list,
          total,
          limit: result.limit || pageSize,
          page: currentPage,
          allPage: Math.max(1, Math.ceil(total / (result.limit || pageSize))),
        })
      } catch (e) {
        __lxHost.log('warn', `Lx/${id}`, `songListSearch failed: ${e && e.message}`)
      }
    }
    return out
  },

  /** 歌曲在源站的详情页链接（复制/分享用）。 */
  musicDetailUrl({ source, musicInfo }) {
    const item = getSource(source)
    if (!item.getMusicDetailPageUrl) return null
    return item.getMusicDetailPageUrl(toOld(musicInfo)) || null
  },

  musicInfo({ source, musicInfo }) {
    const item = getSource(source)
    if (item.getMusicInfo) return unwrap(item.getMusicInfo(toOld(musicInfo)))
    return musicInfo
  },

  lyric({ source, musicInfo }) {
    const item = getSource(source)
    if (!item.getLyric) throw new Error('lyric unsupported')
    return unwrap(item.getLyric(toOld(musicInfo)))
  },

  /** 诊断用：内置 kw 歌词链路的每一步（sandbox 下 pako/Buffer 是否可用）。 */
  debugKwLyric({ songmid }) {
    const info = {}
    try {
      const url = 'http://mlyric.kuwo.cn/mobi.s?f=web&type=lyric&lrcx=1&rid=' + songmid + '&encode=utf8'
      const resp = unwrap(httpFetch(url, { cache: false, binary: true }))
      info.status = resp.statusCode
      info.isBuffer = Buffer.isBuffer(resp.body)
      info.len = resp.body && resp.body.length
      const buf = resp.body
      info.head = buf ? buf.toString('utf8', 0, 10) : ''
      info.sep = buf ? buf.indexOf('\r\n\r\n') : -1
      if (!buf || info.sep < 0) return info
      const raw = Buffer.from(inflate(buf.subarray(info.sep + 4)))
      info.inflatedLen = raw.length
      const b = Buffer.from(raw.toString(), 'base64')
      const key = Buffer.from('yeelion')
      const out = new Uint8Array(b.length)
      for (let i = 0; i < b.length; i++) out[i] = b[i] ^ key[i % key.length]
      const text = Buffer.from(out).toString('utf8')
      info.decodedLen = text.length
      info.decodedHead = text.slice(0, 100)

      // 再走一遍 kw parseLrc 的关键步骤，定位到底是解析还是排序失败
      const timeExp = /^\[([\d:.]*)\]{1}/g
      const lines = text.split(/\r\n|\r|\n/)
      const lrcArr = []
      for (let i = 0; i < lines.length; i++) {
        const line = lines[i].trim()
        const result = timeExp.exec(line)
        if (result) {
          const textLine = line.replace(timeExp, '').trim()
          let time = RegExp.$1
          if (/\.\d\d$/.test(time)) time += '0'
          lrcArr.push({ time, text: textLine })
        }
      }
      info.parsedLines = lrcArr.length
      info.firstParsed = lrcArr[0]
      try {
        const lrcSet = new Set()
        const lrc = []
        const lrcT = []
        let isLyricx = false
        const lyricxTag = /^<-?\d+,-?\d+>/
        for (const item of lrcArr) {
          if (lrcSet.has(item.time)) {
            if (lrc.length < 2) continue
            const tItem = lrc.pop()
            tItem.time = lrc[lrc.length - 1].time
            lrcT.push(tItem)
            lrc.push(item)
          } else {
            lrc.push(item)
            lrcSet.add(item.time)
          }
          if (!isLyricx && lyricxTag.test(item.text)) isLyricx = true
        }
        info.afterSort = { lrc: lrc.length, lrcT: lrcT.length, isLyricx }
        if (!isLyricx && lrcT.length > lrc.length * 0.3 && lrc.length - lrcT.length > 6) throw new Error('failed')
        info.existsTime = /\[\d{1,2}:.*\d{1,4}]/.test(lrc.map(l => `[${l.time}]${l.text}\n`).join(''))
      } catch (e) {
        info.sortError = e && (e.stack || e.message || String(e))
      }
      // 直接调真实模块，拿到 "Get lyric failed" 的确切来源
      try {
        const parsed = kwLyric.parseLrc(text)
        info.moduleParsed = {
          lrcLen: parsed.lyric.length,
          tlyricLen: parsed.tlyric.length,
          head: parsed.lyric.slice(0, 120),
        }
      } catch (e) {
        info.moduleParseError = e && (e.stack || e.message || String(e))
      }
      try {
        const res = unwrap(kwLyric.getLyric({ songmid }))
        info.getLyricLrcLen = res.lyric && res.lyric.length
        info.getLyricTLyricLen = res.tlyric && res.tlyric.length
      } catch (e) {
        info.getLyricError = e && (e.stack || e.message || String(e))
      }
    } catch (e) {
      info.error = e && (e.stack || e.message || String(e))
    }
    return info
  },

  pic({ source, musicInfo }) {
    const item = getSource(source)
    if (!item.getPic) return null
    return unwrap(item.getPic(toOld(musicInfo)))
  },

  musicUrl({ source, musicInfo, quality }) {
    const api = global.lx.apis && global.lx.apis[source]
    if (!api || !api.getMusicUrl) throw new Error('no_user_script')
    return unwrap(api.getMusicUrl(toOld(musicInfo), quality))
  },
}

function call(method, paramsJson) {
  const params = paramsJson ? JSON.parse(paramsJson) : {}
  const handler = handlers[method]
  if (!handler) throw new Error(`unknown method: ${method}`)
  return handler(params)
}

globalThis.__lxCall = function (method, paramsJson) {
  try {
    return JSON.stringify({ ok: true, value: call(method, paramsJson) ?? null })
  } catch (e) {
    return JSON.stringify({
      ok: false,
      error: String((e && e.message) || e),
      stack: e && e.stack ? String(e.stack) : undefined,
    })
  }
}
