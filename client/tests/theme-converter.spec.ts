import { expect, test } from '@playwright/test'
import { parseThemeJson, resolveTheme } from '../src/pages/library/esde/theme-converter.ts'

test('named overrides inherit shared properties regardless of variant and aspect group order', () => {
  const title = { kind: 'text', name: 'title' }
  const shared = { ...title, metadata: 'name', pos: [0.6, 0.1], fontSize: 0.05, color: '#FFFFFF' }
  const subtitle = { kind: 'text', name: 'subtitle', metadata: 'developer' }
  const narrow = { names: ['gamelist'], ratios: ['4:3', '5:4'] }
  const views = [
    { names: ['system', 'gamelist'], elements: [shared, subtitle] },
    { ...narrow, elements: [{ ...title, pos: [0.4, 0.2] }] },
    { names: ['gamelist'], variants: ['detailed'], elements: [{ ...title, color: 'FFEEAA' }] },
    { names: ['gamelist'], variants: ['video'], elements: [{ ...title, color: '00ccff80' }] },
    { ...narrow, variants: ['video'], elements: [{ ...title, fontSize: 0.03 }] },
  ]

  for (const groups of [views, views.toReversed()]) {
    const theme = parseThemeJson(JSON.stringify({ version: 1, views: groups }))
    expect(resolveTheme(theme, 'video', 4 / 3)).toEqual({
      ratio: '4:3',
      elements: [{ ...shared, pos: [0.4, 0.2], fontSize: 0.03, color: '#00CCFF80' }, subtitle],
    })
    expect(resolveTheme(theme, 'detailed', 5 / 4).elements).toEqual([
      { ...shared, pos: [0.4, 0.2], color: '#FFEEAA' }, subtitle,
    ])
    expect(resolveTheme(theme, 'video', 16 / 9).elements).toEqual([{ ...shared, color: '#00CCFF80' }, subtitle])
    expect(resolveTheme(theme, 'system', 4 / 3).elements).toEqual([shared, subtitle])
  }
})

test('JSON cannot introduce remote resources, traversal, raw CSS or invalid geometry', () => {
  for (const property of [
    { path: 'https://themes.invalid/banner.png' },
    { fontPath: '../outside.ttf' },
    { color: 'url(https://themes.invalid/style)' },
    { origin: [0, 1.2] },
  ]) {
    const elements = [{ kind: 'image', name: 'banner', ...property }]
    const json = JSON.stringify({ version: 1, views: [{ names: ['system'], elements }] })
    expect(() => parseThemeJson(json), JSON.stringify(property)).toThrow()
  }
})
