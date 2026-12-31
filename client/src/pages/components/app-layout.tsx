import { Provider } from 'jotai'
import { useLayoutEffect } from 'react'
import { Outlet, ScrollRestoration, useMatches, useRouteLoaderData } from 'react-router'
import { SWRConfig } from 'swr'
import type { CommonLoaderData } from '#@/utils/client/loader-data.ts'
import { i18n } from '#@/utils/isomorphic/i18n.ts'
import { getGlobalCSSVars } from '#@/utils/isomorphic/misc.ts'
import { useIsDemo } from '../library/hooks/use-demo.ts'
import { CookieConsent } from './cookie-consent.tsx'
import { Head } from './head.tsx'

const accountCache = { provider: () => new Map() }

export function AppLayout() {
  const pageId = useMatches().at(-1)?.id
  const page = useRouteLoaderData<CommonLoaderData>(pageId ?? '')
  const isDemo = useIsDemo()
  const preference = page?.preference
  const language = page?.language

  useLayoutEffect(() => {
    if (language && i18n.language !== language) {
      void i18n.changeLanguage(language)
    }
  }, [language])

  useLayoutEffect(() => {
    for (const [key, value] of Object.entries(getGlobalCSSVars(preference))) {
      document.body.style.setProperty(key, value)
    }
  }, [preference])

  return (
    <SWRConfig key={isDemo ? 'demo' : page?.currentUser?.id} value={accountCache}>
      <Provider>
        <Head />
        <Outlet />
        {page?.isOfficialHost ? <CookieConsent cookieConsentStatus={page.cookieConsentStatus} /> : null}
        <ScrollRestoration getKey={({ pathname, search }) => `${pathname}${search}`} />
      </Provider>
    </SWRConfig>
  )
}
