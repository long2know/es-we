import { isBrowser } from 'es-toolkit'

if (isBrowser()) {
  try {
    if (navigator.webdriver) {
      Reflect.deleteProperty(globalThis, 'showOpenFilePicker')
    }
  } catch {}
}
