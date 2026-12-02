/** lx 只把它用于「请求超时放弃」；同步模式下真正的超时在宿主 OkHttp 里。 */
const noopTimer = {
  setTimeout() { return 0 },
  clearTimeout() {},
  setInterval() { return 0 },
  clearInterval() {},
  runBackgroundTimer() {},
  stopBackgroundTimer() {},
}

export default noopTimer
