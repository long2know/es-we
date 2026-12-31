import { useMergedRefs } from '@fluentui/react-components'
import { type Ref, useEffect, useState } from 'react'

// Fluent maintains input state internally, so a native form.reset() alone cannot clear it.
export function useFieldValue<T extends HTMLInputElement | HTMLTextAreaElement | HTMLButtonElement, Value>(
  ref: Ref<T> | undefined,
  value: Value | undefined,
  defaultValue: Value,
) {
  const field = useMergedRefs(ref)
  const [current, setCurrent] = useState(defaultValue)
  const controlled = value !== undefined

  useEffect(() => {
    const form = field.current?.form
    if (!form || controlled) {
      return
    }
    const controller = new AbortController()
    form.addEventListener('reset', () => setCurrent(defaultValue), { signal: controller.signal })
    return () => controller.abort()
  }, [controlled, defaultValue, field])

  function change(next: Value) {
    if (!controlled) {
      setCurrent(next)
    }
  }

  return { change, field, value: value ?? current }
}
