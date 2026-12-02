/** react-native-quick-base64 的宿主替身（btoa/atob 走 JDK Base64）。 */
export const btoa = text => __lxHost.base64EncodeUtf8(String(text))
export const atob = base64 => __lxHost.base64DecodeUtf8(String(base64))

export const fromBase64 = atob
export const toBase64 = btoa

export default { btoa, atob, fromBase64, toBase64 }
