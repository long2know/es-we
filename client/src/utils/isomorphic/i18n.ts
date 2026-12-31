import i18next, { type BackendModule } from 'i18next'
import en from '#@/locales/en.json' with { type: 'json' }
import { loadTranslation, type LocalCode, localeCodes } from '#@/locales/locales.ts'

export const defaultLanguage = 'en'

const browserTranslations: BackendModule = {
  type: 'backend',
  init() {},
  async read(language, _namespace, callback) {
    let translation
    try {
      translation = await loadTranslation(language)
    } catch (error) {
      callback(error instanceof Error ? error : new Error(`Failed to load ${language}`), false)
      return
    }
    callback(null, translation)
  },
}

i18next.on('languageChanged', (language) => {
  document.documentElement.lang = language
})

void i18next.use(browserTranslations).init({
  debug: false,
  fallbackLng: defaultLanguage,
  initAsync: false,
  lng: defaultLanguage,
  load: 'currentOnly',
  partialBundledLanguages: true,
  resources: { en: { translation: en } },
  supportedLngs: localeCodes,
})

export { i18next as i18n }

const euDateFormat = 'dd/MM/yyyy'
const dotDateFormat = 'dd.MM.yyyy'
const usDateFormat = 'MM/dd/yyyy'
const isoDateFormat = 'yyyy-MM-dd'
const asiaDateFormat = 'yyyy/MM/dd'
export const dateFormats = [asiaDateFormat, dotDateFormat, euDateFormat, isoDateFormat, usDateFormat]

export const dateFormatMap: Record<LocalCode, string> = {
  cs: euDateFormat,
  de: dotDateFormat,
  en: usDateFormat,
  es: euDateFormat,
  fr: euDateFormat,
  it: euDateFormat,
  ja: asiaDateFormat,
  ko: asiaDateFormat,
  pt: euDateFormat,
  ru: dotDateFormat,
  'zh-CN': asiaDateFormat,
  'zh-TW': asiaDateFormat,
}

export function getDefaultDateFormat(language: string) {
  const locale = localeCodes.find((code) => code === language) ?? defaultLanguage
  return dateFormatMap[locale]
}
