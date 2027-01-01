import { z } from 'zod'

export type ThemeView = 'system' | 'basic' | 'detailed' | 'grid' | 'video'

export const maxThemeBytes = 512 * 1024
const kinds = ['carousel', 'grid', 'textlist', 'image', 'video', 'text'] as const
const views = ['system', 'gamelist', 'basic', 'detailed', 'grid', 'video', 'all'] as const
const paths = new Set(['path', 'default', 'defaultImage', 'fontPath'])
const identifier = z.string().regex(/^[\w.-]{1,96}$/u)
const text = z.string().max(2048)
const color = z.string().regex(/^#?[\da-f]{6}(?:[\da-f]{2})?$/iu).transform((value) =>
  `#${value.replace(/^#/u, '').toUpperCase()}`,
)
const localPath = z.string().max(256).refine((value) =>
  /^[\p{L}\p{N} .$(){}_\-/]+$/u.test(value) && value.split('/').every((part) => part && part !== '.' && part !== '..'),
)

function number(min: number, max: number) {
  return z.preprocess(
    (value) => typeof value === 'string' && /^-?(?:\d+\.?\d*|\.\d+)$/u.test(value) ? Number(value) : value,
    z.number().min(min).max(max),
  )
}

function pair(min: number, max: number) {
  return z.preprocess(
    (value) => typeof value === 'string' ? value.split(/\s+/u) : value,
    z.tuple([number(min, max), number(min, max)]),
  )
}

const properties = z.object({
  pos: pair(-3, 3),
  size: pair(0, 3),
  origin: pair(0, 1),
  maxSize: pair(0, 3),
  cropSize: pair(0, 3),
  cropPos: pair(0, 1),
  opacity: number(0, 1),
  visible: z.preprocess((value) => {
    if (value === 'false' || value === '0') return false
    if (value === 'true' || value === '1') return true
    return value
  }, z.boolean()),
  rotation: number(-360, 360),
  zIndex: number(-1000, 1000),
  color,
  backgroundColor: color,
  primaryColor: color,
  selectedColor: color,
  selectedBackgroundColor: color,
  selectorColor: color,
  textColor: color,
  textSelectedColor: color,
  textBackgroundColor: color,
  textSelectedBackgroundColor: color,
  fontPath: localPath,
  fontSize: number(0.001, 1.5),
  lineSpacing: number(0.5, 3),
  letterCase: z.enum(['none', 'uppercase', 'lowercase', 'capitalize']),
  horizontalAlignment: z.enum(['left', 'center', 'right']),
  verticalAlignment: z.enum(['top', 'center', 'bottom']),
  type: z.enum(['horizontal', 'horizontalWheel', 'vertical', 'verticalWheel']),
  itemSize: pair(0.01, 1),
  itemScale: number(0.2, 3),
  itemSpacing: pair(0, 1),
  unfocusedItemOpacity: number(0, 1),
  path: localPath,
  default: localPath,
  defaultImage: localPath,
  imageType: text,
  text,
  systemdata: text,
  metadata: text,
  defaultValue: text,
}).partial()

const themeElement = z.strictObject({ kind: z.enum(kinds), name: identifier, ...properties.shape })
const themeGroup = z.strictObject({
  names: z.array(z.enum(views)).min(1).max(8),
  ratios: z.array(z.string().regex(/^[1-9]\d{0,3}:[1-9]\d{0,3}$/u)).max(32).optional(),
  variants: z.array(identifier).max(32).optional(),
  elements: z.array(themeElement).min(1).max(256),
})
const themeSchema = z.strictObject({ version: z.literal(1), views: z.array(themeGroup).min(1).max(128) })
  .refine((theme) => theme.views.flatMap((group) => group.elements).length <= 256)
  .refine((theme) => new TextEncoder().encode(JSON.stringify(theme)).byteLength <= maxThemeBytes)

export type ThemeElement = z.infer<typeof themeElement>
export type Theme = z.infer<typeof themeSchema>
type Filters = Pick<z.infer<typeof themeGroup>, 'variants' | 'ratios'>

function names(element: Element) {
  return (element.getAttribute('name') ?? '').split(/[,\s]+/u).filter(Boolean)
}

function relativePath(directory: string, value: string) {
  const parts = directory ? directory.split('/') : []
  for (const part of value.split('/')) {
    if (!part || (part === '..' && !parts.length)) throw new Error('Not a local theme path')
    if (part === '.') continue
    if (part === '..') parts.pop()
    else parts.push(part)
  }
  return localPath.parse(parts.join('/'))
}

export function parseThemeJson(json: string): Theme {
  if (json.length > maxThemeBytes) throw new Error('Theme too large')
  return themeSchema.parse(JSON.parse(json))
}

export function parseThemeXml(xml: string, includes: ReadonlyMap<string, string> = new Map()): Theme {
  const groups: unknown[] = []
  const variables = new Map<string, string>()
  let remaining = maxThemeBytes
  let elementCount = 0

  function valueOf(node: Element) {
    if (node.childElementCount) throw new Error('Expected a theme value')
    const value = text.parse(node.textContent.trim())
    return text.parse(value.replace(/\$\{([\w.-]+)\}/gu, (token, name) => variables.get(name) ?? token))
  }

  function readView(node: Element, directory: string, filters: Filters) {
    const elements = []
    for (const child of node.children) {
      if (!kinds.some((kind) => kind === child.tagName)) continue
      const values: Record<string, string> = {}
      for (const property of child.children) {
        const key = property.tagName
        if (!Object.hasOwn(properties.shape, key)) continue
        const value = valueOf(property)
        values[key] = paths.has(key) ? relativePath(directory, value) : value
      }
      for (const name of names(child)) {
        if (++elementCount > 256) throw new Error('Too many elements')
        elements.push({ kind: child.tagName, name, ...values })
      }
    }
    if (elements.length) groups.push({ names: names(node), ...filters, elements })
  }

  function readGroup(root: Element, directory: string, filters: Filters, depth: number) {
    if (depth > 8) throw new Error('Nested theme limit')
    for (const node of root.children) {
      switch (node.tagName) {
        case 'variables':
          for (const variable of node.children) variables.set(variable.tagName, valueOf(variable))
          break
        case 'view':
          readView(node, directory, filters)
          break
        case 'aspectRatio':
          readGroup(node, directory, { ...filters, ratios: names(node) }, depth + 1)
          break
        case 'variant':
          readGroup(node, directory, { ...filters, variants: names(node) }, depth + 1)
          break
        case 'include': {
          const path = relativePath(directory, valueOf(node))
          const included = includes.get(path)
          if (!included) throw new Error('Missing local include')
          const parent = path.split('/').slice(0, -1).join('/')
          readFile(included, parent, filters, depth + 1)
          break
        }
      }
    }
  }

  function readFile(source: string, directory: string, filters: Filters, depth: number) {
    remaining -= source.length
    if (remaining < 0 || /<!\s*(?:DOCTYPE|ENTITY)|<\?xml-stylesheet/iu.test(source)) throw new Error('Unsafe XML')
    const doc = new DOMParser().parseFromString(source, 'application/xml')
    if (doc.documentElement.tagName !== 'theme' || doc.querySelector('parsererror') || doc.getElementsByTagName('*').length > 4096) {
      throw new Error('Invalid theme XML')
    }
    readGroup(doc.documentElement, directory, filters, depth)
  }

  readFile(xml, '', {}, 0)
  return themeSchema.parse({ version: 1, views: groups })
}

export function serializeThemeXml(theme: Theme) {
  const doc = document.implementation.createDocument(null, 'theme')
  function named(parent: Element, tag: string, names: string[]) {
    const node = doc.createElement(tag)
    node.setAttribute('name', names.join(', '))
    parent.append(node)
    return node
  }
  for (const group of themeSchema.parse(theme).views) {
    let parent = doc.documentElement
    if (group.variants) parent = named(parent, 'variant', group.variants)
    if (group.ratios) parent = named(parent, 'aspectRatio', group.ratios)
    const view = named(parent, 'view', group.names)
    for (const { kind, name, ...values } of group.elements) {
      const node = named(view, kind, [name])
      for (const [key, value] of Object.entries(values)) {
        const property = doc.createElement(key)
        if (Array.isArray(value)) property.textContent = value.join(' ')
        else if (/color$/iu.test(key)) property.textContent = String(value).slice(1)
        else if (paths.has(key)) property.textContent = `./${value}`
        else property.textContent = String(value)
        node.append(property)
      }
    }
  }
  return new XMLSerializer().serializeToString(doc)
}

function ratioDistance(name: string, viewport: number) {
  const [width, height] = name.split(':').map(Number)
  return Math.abs(Math.log(width / height / viewport))
}

export function resolveTheme(theme: Theme, view: ThemeView, viewport: number) {
  const groups = theme.views.filter(({ names }) =>
    names.includes('all') || names.includes(view) || (view !== 'system' && names.includes('gamelist')),
  )
  const variants = groups.flatMap((group) => group.variants ?? []).filter((name) => name !== 'all')
  const variant = variants.includes(view) ? view : variants[0]
  const active = groups.filter(({ variants }) => !variants || variants.includes('all') || variants.includes(variant))
  const ratios = ['16:9', '9:16', ...active.flatMap((group) => group.ratios ?? [])]
  const ratio = ratios.sort((a, b) => ratioDistance(a, viewport) - ratioDistance(b, viewport))[0]
  const elements = new Map<string, ThemeElement>()
  // ES-DE evaluates shared properties first, even when a variant is declared before them.
  function priority(group: Filters) {
    return (group.variants ? 2 : 0) + (group.ratios ? 1 : 0)
  }
  for (const group of active.sort((a, b) => priority(a) - priority(b))) {
    if (group.ratios && !group.ratios.includes(ratio)) continue
    for (const entry of group.elements) {
      const id = `${entry.kind}:${entry.name}`
      elements.set(id, { ...elements.get(id), ...entry })
    }
  }
  return { ratio, elements: [...elements.values()] }
}
