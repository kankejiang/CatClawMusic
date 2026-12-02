/**
 * lx `@/utils/index` 的替身：只保留音乐源实现用到的纯函数。
 *
 * 为什么不用原文件：原 index.ts 会 `export * from './common'` 并引入 RN 平台代码，
 * 在 QuickJS 里没有对应实现。这里按 lx 源码逐函数复刻，行为保持一致。
 */
import he from 'he'

const numFix = n => n < 10 ? `0${n}` : `${n}`

export const decodeName = (str = '') => {
  if (!str) return ''
  return he.decode(str)
}

export const formatPlayTime = time => {
  const m = Math.trunc(time / 60)
  const s = Math.trunc(time % 60)
  return m === 0 && s === 0 ? '--/--' : `${numFix(m)}:${numFix(s)}`
}

export const formatPlayTime2 = time => {
  const m = Math.trunc(time / 60)
  const s = Math.trunc(time % 60)
  return `${numFix(m)}:${numFix(s)}`
}

export const sizeFormate = size => {
  if (size == null) return ''
  if (size < 1024) return `${size}B`
  if (size < 1024 * 1024) return `${(size / 1024).toFixed(1)}K`
  if (size < 1024 * 1024 * 1024) return `${(size / 1024 / 1024).toFixed(1)}M`
  return `${(size / 1024 / 1024 / 1024).toFixed(2)}G`
}

const toDateObj = d => {
  if (d instanceof Date) return d
  const date = new Date(d)
  return Number.isNaN(date.getTime()) ? null : date
}

export const dateFormat = (d, format = 'Y-M-D h:m:s') => {
  const date = toDateObj(d)
  if (!date) return ''
  return format
    .replace('Y', date.getFullYear().toString())
    .replace('M', numFix(date.getMonth() + 1))
    .replace('D', numFix(date.getDate()))
    .replace('h', numFix(date.getHours()))
    .replace('m', numFix(date.getMinutes()))
    .replace('s', numFix(date.getSeconds()))
}

export const dateFormat2 = time => {
  const differ = Math.trunc((Date.now() - time) / 1000)
  if (differ < 60) return `${differ}秒前`
  if (differ < 3600) return `${Math.trunc(differ / 60)}分钟前`
  if (differ < 86400) return `${Math.trunc(differ / 3600)}小时前`
  return dateFormat(time)
}

export const formatPlayCount = num => {
  if (num > 100000000) return `${Math.trunc(num / 10000000) / 10}亿`
  if (num > 10000) return `${Math.trunc(num / 1000) / 10}万`
  return String(num)
}

export const isUrl = path => /https?:\/\//.test(path)

export const toMD5 = str => __lxHost.md5(String(str))

/** 与 lx `toNewMusicInfo` 一致（旧的扁平结构 -> 新结构）。 */
export const toNewMusicInfo = oldMusicInfo => {
  const meta = {
    songId: oldMusicInfo.songmid,
    albumName: oldMusicInfo.albumName,
    picUrl: oldMusicInfo.img,
  }
  const newInfo = {
    id: `${oldMusicInfo.source}_${oldMusicInfo.songmid}`,
    name: oldMusicInfo.name,
    singer: oldMusicInfo.singer,
    source: oldMusicInfo.source,
    interval: oldMusicInfo.interval,
    meta,
  }

  if (oldMusicInfo.source === 'local') {
    meta.filePath = oldMusicInfo.filePath ?? oldMusicInfo.songmid ?? ''
    meta.ext = oldMusicInfo.ext ?? /\.(\w+)$/.exec(meta.filePath)?.[1] ?? ''
  } else {
    meta.qualitys = oldMusicInfo.types
    meta._qualitys = oldMusicInfo._types
    meta.albumId = oldMusicInfo.albumId
    if (meta._qualitys.flac32bit && !meta._qualitys.flac24bit) {
      meta._qualitys.flac24bit = meta._qualitys.flac32bit
      delete meta._qualitys.flac32bit
      meta.qualitys = (meta.qualitys || []).map(quality => {
        if (quality.type === 'flac32bit') quality.type = 'flac24bit'
        return quality
      })
    }
    switch (oldMusicInfo.source) {
      case 'kg':
        meta.hash = oldMusicInfo.hash
        newInfo.id = `${oldMusicInfo.songmid}_${oldMusicInfo.hash}`
        break
      case 'tx':
        meta.strMediaMid = oldMusicInfo.strMediaMid
        meta.albumMid = oldMusicInfo.albumMid
        meta.id = oldMusicInfo.songId
        break
      case 'mg':
        meta.copyrightId = oldMusicInfo.copyrightId
        meta.lrcUrl = oldMusicInfo.lrcUrl
        meta.mrcUrl = oldMusicInfo.mrcUrl
        meta.trcUrl = oldMusicInfo.trcUrl
        break
      default:
        break
    }
  }
  return newInfo
}

/** 与 lx `toOldMusicInfo` 一致（新结构 -> 旧的扁平结构）。 */
export const toOldMusicInfo = minfo => {
  const oInfo = {
    name: minfo.name,
    singer: minfo.singer,
    source: minfo.source,
    songmid: minfo.meta.songId,
    interval: minfo.interval,
    albumName: minfo.meta.albumName,
    img: minfo.meta.picUrl ?? '',
    typeUrl: {},
  }
  if (minfo.source === 'local') {
    oInfo.filePath = minfo.meta.filePath
    oInfo.ext = minfo.meta.ext
    oInfo.albumId = ''
    oInfo.types = []
    oInfo._types = {}
  } else {
    oInfo.albumId = minfo.meta.albumId
    oInfo.types = minfo.meta.qualitys
    oInfo._types = minfo.meta._qualitys
    switch (minfo.source) {
      case 'kg':
        oInfo.hash = minfo.meta.hash
        break
      case 'tx':
        oInfo.strMediaMid = minfo.meta.strMediaMid
        oInfo.albumMid = minfo.meta.albumMid
        oInfo.songId = minfo.meta.id
        break
      case 'mg':
        oInfo.copyrightId = minfo.meta.copyrightId
        oInfo.lrcUrl = minfo.meta.lrcUrl
        oInfo.mrcUrl = minfo.meta.mrcUrl
        oInfo.trcUrl = minfo.meta.trcUrl
        break
      default:
        break
    }
  }
  return oInfo
}

export default {
  decodeName,
  formatPlayTime,
  formatPlayTime2,
  sizeFormate,
  dateFormat,
  dateFormat2,
  formatPlayCount,
  isUrl,
  toMD5,
  toNewMusicInfo,
  toOldMusicInfo,
}
