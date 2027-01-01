import { atom, useAtom } from 'jotai'
import { createContext, useContext, useMemo, useSyncExternalStore } from 'react'
import type { Rom } from '#@/api/models.ts'
import { useGlobalLoaderData } from '#@/pages/hooks/use-global-loader-data.ts'
import { parseThemeJson, resolveTheme, type ThemeView } from './theme-converter.ts'
import { type ThemePack, useThemeResources } from './theme-files.ts'

const afterglow: ThemePack = {
  theme: {
    version: 1,
    views: [
      {
        names: ['system'],
        elements: [{ kind: 'carousel', name: 'systems', textColor: '#F3F7FF', textSelectedColor: '#7BE7CF' }],
      },
      {
        names: ['gamelist'],
        elements: [{ kind: 'textlist', name: 'games', primaryColor: '#F3F7FF', selectedColor: '#7BE7CF' }],
      },
      {
        names: ['grid'],
        elements: [{ kind: 'grid', name: 'covers', textColor: '#F3F7FF', textSelectedColor: '#7BE7CF' }],
      },
    ],
  },
}

const selectionAtom = atom<{ key: string; pack: ThemePack }>()

function subscribe(resize: () => void) {
  const controller = new AbortController()
  globalThis.addEventListener('resize', resize, { signal: controller.signal })
  return () => controller.abort()
}

function viewportRatio() {
  return globalThis.innerWidth / Math.max(1, globalThis.innerHeight)
}

function restoreTheme(key: string): ThemePack {
  try {
    const json = localStorage.getItem(key)
    if (json) return { theme: parseThemeJson(json) }
  } catch {
    // Browser storage is optional and may contain an obsolete theme.
  }
  return afterglow
}

export function useThemeState(view: ThemeView, system: string, rom?: Rom) {
  const { basePath, currentUser } = useGlobalLoaderData()
  const key = `es-we:${basePath}:${currentUser?.id ?? 'demo'}:theme`
  const [selection, setSelection] = useAtom(selectionAtom)
  const saved = useMemo(() => restoreTheme(key), [key])
  const pack = selection?.key === key ? selection.pack : saved
  const resource = useThemeResources(pack.files)
  const viewport = useSyncExternalStore(subscribe, viewportRatio)
  const resolved = useMemo(() => resolveTheme(pack.theme, view, viewport), [pack.theme, view, viewport])

  function apply(pack: ThemePack = afterglow) {
    setSelection({ key, pack })
    try {
      if (pack.files || pack === afterglow) localStorage.removeItem(key)
      else localStorage.setItem(key, JSON.stringify(pack.theme))
    } catch {
      // The active tab can continue using a theme without local storage.
    }
  }

  return { ...resolved, apply, builtIn: pack === afterglow, pack, resource, rom, system }
}

export const ThemeContext = createContext<ReturnType<typeof useThemeState> | null>(null)

export function useRoomTheme() {
  const state = useContext(ThemeContext)
  if (!state) throw new Error('Expected EsdeTheme')
  return state
}
