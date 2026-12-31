import { useTranslation } from 'react-i18next'
import { useLocation } from 'react-router'
import { metadata } from '#@/constants/metadata.ts'
import { localeCodes } from '#@/locales/locales.ts'
import { withBasePath } from '#@/utils/isomorphic/base-url.ts'
import { cdnHost, libretroThumbnailsHost } from '#@/utils/isomorphic/cdn.ts'
import { getHomePath } from '#@/utils/isomorphic/misc.ts'

export function Head() {
  const { t } = useTranslation()
  const { pathname } = useLocation()
  const canonical = new URL(withBasePath(pathname), location.origin).href
  const isHome = localeCodes.some((code) => getHomePath(code) === pathname)
  return (
    <>
      <meta content={t(metadata.descriptionI18nKey)} name='description' />
      <meta content='website' property='og:type' />
      <meta content={canonical} property='og:url' />
      <meta content={metadata.fullTitle} property='og:title' />
      <meta content={t(metadata.descriptionI18nKey)} property='og:description' />
      <link href={canonical} rel='canonical' />
      {[cdnHost, libretroThumbnailsHost].map((host) => (
        <link key={host} href={host} rel='dns-prefetch' />
      ))}
      {isHome
        ? localeCodes.map((code) => (
            <link href={withBasePath(getHomePath(code))} hrefLang={code} key={code} rel='alternate' />
          ))
        : null}
    </>
  )
}
