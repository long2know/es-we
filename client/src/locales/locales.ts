import { isEqual } from 'es-toolkit'
import en from './en.json' with { type: 'json' }

export const locales = [
  { code: 'cs', name: 'Čeština' },
  { code: 'de', name: 'Deutsch' },
  { code: 'en', name: 'English' },
  { code: 'es', name: 'Español' },
  { code: 'fr', name: 'Français' },
  { code: 'it', name: 'Italiano' },
  { code: 'ja', name: '日本語' },
  { code: 'ko', name: '한국어' },
  { code: 'pt', name: 'Português' },
  { code: 'ru', name: 'Русский' },
  { code: 'zh-CN', name: '简体中文' },
  { code: 'zh-TW', name: '繁體中文' },
] as const

export const localeCodes = locales.map(({ code }) => code)
export type LocalCode = (typeof localeCodes)[number]

const translations = import.meta.glob<Record<string, string>>(['./*.json', '!./en.json'], { import: 'default' })

export async function loadTranslation(language: string) {
  const load = translations[`./${language}.json`]
  const translation = load ? await load() : en
  if (import.meta.env.DEV && !isEqual(Object.keys(translation), Object.keys(en))) {
    throw new Error(`Locale ${language} does not have the same keys as locale en`)
  }
  return translation
}
