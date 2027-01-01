import { attempt, attemptAsync } from 'es-toolkit'
import NoSleep from 'nosleep.js'

let fallback: NoSleep | undefined

export function keepScreenAwake() {
  // NoSleep's native path attaches permanent document listeners. Only use its legacy video fallback.
  if (!('wakeLock' in navigator)) {
    void attemptAsync(async () => {
      fallback ??= new NoSleep()
      await fallback.enable()
    })
    return () => {
      attempt(() => fallback?.disable())
    }
  }

  const controller = new AbortController()
  let held: WakeLockSentinel | undefined
  let pending = false

  function release(lock: WakeLockSentinel) {
    if (!lock.released) void attemptAsync(() => lock.release())
  }

  async function acquire() {
    if (document.hidden || pending || (held && !held.released)) return
    pending = true
    const [, lock] = await attemptAsync(() => navigator.wakeLock.request('screen'))
    pending = false
    if (!lock) return
    if (controller.signal.aborted) release(lock)
    else held = lock
  }

  document.addEventListener('visibilitychange', acquire, { signal: controller.signal })
  void acquire()
  return () => {
    controller.abort()
    if (held) release(held)
  }
}
