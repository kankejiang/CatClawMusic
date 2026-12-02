/**
 * `@/utils/nativeModules/crypto` 的宿主替身。
 *
 * 入参与返回与 lx 的 Android CryptoModule 完全一致：
 *   - 文本入参是 base64（Buffer 字节的 base64）
 *   - key/iv 也是 base64
 *   - 加密返回 base64 密文；解密返回 UTF-8 明文
 */
export const AES_MODE = {
  CBC_128_PKCS7Padding: 'AES/CBC/PKCS7Padding',
  ECB_128_NoPadding: 'AES',
}

/** 与 lx CryptoModule 的枚举一致；未实现 RSA 的路径不会走到这里。 */
export const RSA_PADDING = {
  OAEPWithSHA1AndMGF1Padding: 'RSA/ECB/OAEPWithSHA1AndMGF1Padding',
  NoPadding: 'RSA/ECB/NoPadding',
}

export const aesEncryptSync = (text, key, vi, mode) =>
  __lxHost.aesEncrypt(text, key, vi || '', mode)

export const aesDecryptSync = (text, key, vi, mode) =>
  __lxHost.aesDecrypt(text, key, vi || '', mode)

export const aesEncrypt = (text, key, vi, mode) =>
  Promise.resolve(aesEncryptSync(text, key, vi, mode))

export const aesDecrypt = (text, key, vi, mode) =>
  Promise.resolve(aesDecryptSync(text, key, vi, mode))

export const generateRsaKey = () => Promise.reject(new Error('rsa unsupported'))
export const rsaEncrypt = () => Promise.reject(new Error('rsa unsupported'))
export const rsaDecrypt = () => Promise.reject(new Error('rsa unsupported'))
export const rsaEncryptSync = () => ''
export const rsaDecryptSync = () => ''
export const hashSHA1 = () => Promise.reject(new Error('sha1 unsupported'))
