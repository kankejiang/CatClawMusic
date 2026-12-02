/** react-native-quick-md5 的宿主替身（同步原生实现）。 */
export const stringMd5 = text => __lxHost.md5(String(text))
export const fileMd5 = () => ''
export default { stringMd5, fileMd5 }
