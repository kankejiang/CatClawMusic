/**
 * 同步 Promise：QuickJS 的宿主不保证泵送微任务，而 lx 的整条调用链都是 Promise。
 *
 * 做法：把 async/await 在打包时降级到 ES2016（esbuild），再把全局 Promise 换成
 * 这个「回调立即执行」的实现。配合同步的 __lxHost.httpRequest，整条链在
 * 一次 evaluate 内跑完，不需要事件循环。
 */
(function () {
  var FULFILLED = 1
  var REJECTED = 2
  var PENDING = 0

  function flush(self) {
    if (self._s === PENDING || !self._h.length) return
    var handlers = self._h
    self._h = []
    for (var i = 0; i < handlers.length; i++) handlers[i]()
  }

  function SyncPromise(executor) {
    var self = this
    self._s = PENDING
    self._v = undefined
    self._h = []
    function settle(state, value) {
      if (self._s !== PENDING) return
      if (state === FULFILLED && value && (value instanceof SyncPromise || typeof value.then === 'function')) {
        try {
          value.then(function (v) { settle(FULFILLED, v) }, function (e) { settle(REJECTED, e) })
        } catch (e) {
          settle(REJECTED, e)
        }
        return
      }
      self._s = state
      self._v = value
      flush(self)
    }
    try {
      executor(function (v) { settle(FULFILLED, v) }, function (e) { settle(REJECTED, e) })
    } catch (e) {
      settle(REJECTED, e)
    }
  }

  SyncPromise.prototype.then = function (onFulfilled, onRejected) {
    var self = this
    return new SyncPromise(function (resolve, reject) {
      function run() {
        try {
          var fn = self._s === FULFILLED ? onFulfilled : onRejected
          if (typeof fn !== 'function') return self._s === FULFILLED ? resolve(self._v) : reject(self._v)
          resolve(fn(self._v))
        } catch (e) {
          reject(e)
        }
      }
      if (self._s === PENDING) self._h.push(run)
      else run()
    })
  }

  SyncPromise.prototype.catch = function (onRejected) { return this.then(undefined, onRejected) }

  SyncPromise.prototype.finally = function (onFinally) {
    return this.then(
      function (v) { if (typeof onFinally === 'function') onFinally(); return v },
      function (e) { if (typeof onFinally === 'function') onFinally(); throw e },
    )
  }

  SyncPromise.resolve = function (v) {
    if (v instanceof SyncPromise) return v
    return new SyncPromise(function (resolve) { resolve(v) })
  }

  SyncPromise.reject = function (e) {
    return new SyncPromise(function (_, reject) { reject(e) })
  }

  SyncPromise.all = function (list) {
    return new SyncPromise(function (resolve, reject) {
      var arr = Array.prototype.slice.call(list || [])
      var out = new Array(arr.length)
      var remain = arr.length
      if (!remain) return resolve(out)
      for (var i = 0; i < arr.length; i++) {
        (function (index) {
          SyncPromise.resolve(arr[index]).then(function (v) {
            out[index] = v
            if (--remain === 0) resolve(out)
          }, function (e) { reject(e) })
        })(i)
      }
    })
  }

  SyncPromise.allSettled = function (list) {
    return new SyncPromise(function (resolve) {
      var arr = Array.prototype.slice.call(list || [])
      var out = new Array(arr.length)
      var remain = arr.length
      if (!remain) return resolve(out)
      for (var i = 0; i < arr.length; i++) {
        (function (index) {
          SyncPromise.resolve(arr[index]).then(
            function (v) { out[index] = { status: 'fulfilled', value: v } },
            function (e) { out[index] = { status: 'rejected', reason: e } },
          ).then(function () { if (--remain === 0) resolve(out) })
        })(i)
      }
    })
  }

  SyncPromise.race = function (list) {
    return new SyncPromise(function (resolve, reject) {
      var arr = Array.prototype.slice.call(list || [])
      for (var i = 0; i < arr.length; i++) SyncPromise.resolve(arr[i]).then(resolve, reject)
    })
  }

  var root = typeof globalThis !== 'undefined' ? globalThis : this
  root.Promise = SyncPromise
  root.queueMicrotask = function (fn) { fn() }
  // lx 里少数 setTimeout 只用于「超时放弃」，同步模式下不会有机会触发；
  // 真正的网络超时由宿主 OkHttp 负责。
  root.setTimeout = function () { return 0 }
  root.clearTimeout = function () {}
  root.setInterval = function () { return 0 }
  root.clearInterval = function () {}

  root.console = {
    log: function () { __lxHost && __lxHost.log('debug', 'LxJS', args(arguments)) },
    info: function () { __lxHost && __lxHost.log('info', 'LxJS', args(arguments)) },
    warn: function () { __lxHost && __lxHost.log('warn', 'LxJS', args(arguments)) },
    error: function () { __lxHost && __lxHost.log('error', 'LxJS', args(arguments)) },
    debug: function () {},
    trace: function () {},
  }

  function args(a) {
    var out = []
    for (var i = 0; i < a.length; i++) {
      var v = a[i]
      try { out.push(typeof v === 'string' ? v : JSON.stringify(v)) } catch (e) { out.push(String(v)) }
    }
    return out.join(' ')
  }

  // lx 的全局约定（见 lx-mobile src/config/globalData.ts 与 src/store/setting/state.ts）
  root.global = root
  root.lx = root.lx || {
    qualityList: {},
    apis: {},
    apiInitPromise: [SyncPromise.resolve(true), true, function () {}],
  }
  root.i18n = root.i18n || { t: function (key) { return key } }
  root.process = root.process || {
    versions: { app: '2.1.0-lx1.9.4' },
    platform: 'android',
    env: {},
  }
  root.window = root.window || root
})()

import { Buffer as NodeBuffer } from 'buffer'

var root = typeof globalThis !== 'undefined' ? globalThis : this
if (typeof root.Buffer === 'undefined') root.Buffer = NodeBuffer
