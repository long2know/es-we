import { useEffect, useState } from 'react'
import { maxThemeBytes, parseThemeJson, parseThemeXml, type Theme } from './theme-converter.ts'

const mediaTypes = new Map([
  ['png', 'image/png'],
  ['jpg', 'image/jpeg'],
  ['jpeg', 'image/jpeg'],
  ['webp', 'image/webp'],
  ['avif', 'image/avif'],
  ['webm', 'video/webm'],
  ['mp4', 'video/mp4'],
  ['ttf', 'font/ttf'],
  ['otf', 'font/otf'],
  ['woff', 'font/woff'],
  ['woff2', 'font/woff2'],
])

export interface ThemePack {
  theme: Theme
  files?: Map<string, Blob>
}

export async function loadThemeFiles(selected: File[]): Promise<ThemePack> {
  if (selected.length > 256) throw new Error('Too many files')
  const files = new Map<string, Blob>()
  const documents = new Map<string, string>()
  let bytes = 0
  let documentBytes = 0
  for (const file of selected) {
    const path = file.webkitRelativePath ? file.webkitRelativePath.split('/').slice(1).join('/') : file.name
    if (path.length > 256 || files.has(path) || documents.has(path)) throw new Error('Invalid filename')
    const extension = path.split('.').at(-1)?.toLowerCase() ?? ''
    if (extension === 'xml' || extension === 'json') {
      documentBytes += file.size
      if (documentBytes > maxThemeBytes) throw new Error('Theme too large')
      documents.set(path, await file.text())
    } else {
      const mime = mediaTypes.get(extension)
      if (!mime) continue
      bytes += file.size
      if (bytes > 32 * 1024 * 1024 || files.size >= 64) throw new Error('Theme resources too large')
      files.set(path, file.slice(0, file.size, mime))
    }
  }
  const root = documents.size === 1 ? documents.keys().next().value : documents.has('theme.xml') ? 'theme.xml' : 'theme.json'
  const content = root && documents.get(root)
  if (!root || !content) throw new Error('Missing theme')
  const theme = /\.json$/iu.test(root) ? parseThemeJson(content) : parseThemeXml(content, documents)
  return { theme, files: files.size ? files : undefined }
}

export function themeResource(path: string, system: string) {
  return path.replaceAll(/\$\{system\.(?:name|theme)\}/gu, system)
}

export function useThemeResources(files?: Map<string, Blob>) {
  const [resources, setResources] = useState(new Map<string, string>())
  useEffect(() => {
    if (!files) return
    const urls = new Map<string, string>()
    const faces: FontFace[] = []
    let active = true

    async function loadFont(path: string, blob: Blob, index: number) {
      try {
        const font = await new FontFace(`EsweThemeFont${index}`, await blob.arrayBuffer()).load()
        if (active) {
          document.fonts.add(font)
          faces.push(font)
          urls.set(path, font.family)
          setResources(new Map(urls))
        }
      } catch {
        // A missing or unsupported typeface should not prevent navigation.
      }
    }

    let index = 0
    for (const [path, blob] of files) {
      if (blob.type.startsWith('font/')) void loadFont(path, blob, index++)
      else urls.set(path, URL.createObjectURL(blob))
    }
    setResources(new Map(urls))
    return () => {
      active = false
      for (const url of urls.values()) {
        if (url.startsWith('blob:')) URL.revokeObjectURL(url)
      }
      for (const face of faces) document.fonts.delete(face)
    }
  }, [files])

  return function resource(path: string | undefined, system: string, type: 'image' | 'video' | 'font') {
    if (!path) return
    const key = themeResource(path, system)
    if (files?.get(key)?.type.startsWith(`${type}/`)) return resources.get(key)
  }
}

export function downloadTheme(filename: string, content: string) {
  const link = document.createElement('a')
  const type = filename.endsWith('.json') ? 'application/json' : 'application/xml'
  const url = URL.createObjectURL(new Blob([content], { type }))
  link.href = url
  link.download = filename
  link.click()
  setTimeout(() => URL.revokeObjectURL(url), 1000)
}
