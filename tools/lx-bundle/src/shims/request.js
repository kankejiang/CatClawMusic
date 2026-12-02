/**
 * lx `@/utils/request` 的宿主替身。
 *
 * 与原实现的差异只在「传输层」：这里同步调用 `__lxHost.httpRequest`，
 * 再由全局同步 Promise 包成 lx 期望的 `{ promise, cancelHttp }`。
 * URL / headers / form / JSON body 的组装规则保持与 lx 一致。
 */
function joinForm(form) {
  var parts = []
  if (!form) return ''
  for (var key in form) {
    if (!Object.prototype.hasOwnProperty.call(form, key)) continue
    parts.push(encodeURIComponent(key) + '=' + encodeURIComponent(form[key]))
  }
  return parts.join('&')
}

function buildPayload(url, options) {
  var o = options || {}
  var method = (o.method || 'get').toUpperCase()
  var headers = {}
  var source = o.headers || {}
  for (var k in source) {
    if (Object.prototype.hasOwnProperty.call(source, k)) headers[k] = source[k]
  }
  if (!headers['User-Agent'] && !headers['user-agent']) {
    headers['User-Agent'] = 'Mozilla/5.0 (Windows NT 10.0; WOW64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/69.0.3497.100 Safari/537.36'
  }
  if (!headers['Accept'] && !headers['accept']) headers.Accept = 'application/json'

  var bodyType = 'none'
  var body = ''
  if (method === 'POST') {
    if (o.form) {
      if (!headers['Content-Type']) headers['Content-Type'] = 'application/x-www-form-urlencoded'
      body = joinForm(o.form)
      bodyType = 'text'
    } else if (o.formData) {
      if (!headers['Content-Type']) headers['Content-Type'] = 'multipart/form-data'
      body = typeof o.formData === 'string' ? o.formData : JSON.stringify(o.formData)
      bodyType = 'text'
    } else if (o.body != null) {
      if (!headers['Content-Type']) headers['Content-Type'] = 'application/json'
      body = typeof o.body === 'string' ? o.body : JSON.stringify(o.body)
      bodyType = 'text'
    }
  } else if (o.body != null) {
    body = typeof o.body === 'string' ? o.body : JSON.stringify(o.body)
    bodyType = 'text'
  }

  return JSON.stringify({
    method: method,
    url: url,
    headers: headers,
    bodyType: bodyType,
    body: body,
    binary: !!o.binary,
    timeoutMs: o.timeout || 15000,
    followRedirects: true,
  })
}

function normalizeHeaders(raw) {
  var out = {}
  if (!raw) return out
  for (var key in raw) {
    if (!Object.prototype.hasOwnProperty.call(raw, key)) continue
    var value = raw[key]
    out[key.toLowerCase()] = Array.isArray(value) ? (value.length > 1 ? value : value[0]) : value
  }
  out.map = out
  return out
}

function perform(url, options) {
  var raw = __lxHost.httpRequest(buildPayload(url, options))
  var r = JSON.parse(raw)
  if (r && r.error) throw new Error(r.error)
  var body
  if (options && options.binary) {
    body = Buffer.from(r.bodyBase64 || '', 'base64')
  } else {
    body = r.bodyText || ''
    try { body = JSON.parse(body) } catch (e) { /* 非 JSON 保持文本 */ }
  }
  return {
    headers: normalizeHeaders(r.headers),
    body: body,
    statusCode: r.code,
    statusMessage: r.statusText || '',
    url: r.url || url,
    ok: r.code >= 200 && r.code < 300,
  }
}

function settled(value, error) {
  var p = new Promise(function (resolve, reject) {
    if (error) reject(error)
    else resolve(value)
  })
  return p
}

export const httpFetch = (url, options = { method: 'get' }) => {
  var resp
  var err
  try {
    resp = perform(url, options)
  } catch (e) {
    err = e
  }
  return {
    promise: settled(resp, err),
    cancelHttp() {},
  }
}

export const httpGet = (url, options, callback) => {
  if (typeof options === 'function') {
    callback = options
    options = {}
  }
  var result = httpFetch(url, Object.assign({}, options, { method: 'get' }))
  result.promise.then(function (resp) {
    callback && callback(null, resp, resp.body)
  }).catch(function (e) {
    callback && callback(e, null, null)
  })
  return function () {}
}

export const checkUrl = async(url, options = {}) => {
  var resp = perform(url, Object.assign({}, options, { method: 'HEAD' }))
  if (resp.statusCode === 200) return
  throw new Error(resp.statusCode)
}

export const fetchData = (url, options = {}) => {
  var resp
  var err
  try {
    resp = perform(url, options)
  } catch (e) {
    err = e
  }
  return {
    request: settled(resp, err),
    abort() {},
  }
}
