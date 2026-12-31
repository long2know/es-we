import '#@/styles/index.ts'
import '#@/utils/client/global.ts'
import { ThemeProvider } from 'next-themes'
import { createRoot } from 'react-dom/client'
import { I18nextProvider } from 'react-i18next'
import { RouterProvider } from 'react-router/dom'
import { AppTheme } from '#@/pages/components/app-theme.tsx'
import { router } from '#@/pages/root.tsx'
import { i18n } from '#@/utils/isomorphic/i18n.ts'

const container = document.getElementById('root')
if (!container) {
  throw new Error('Missing application root')
}

createRoot(container).render(
  <I18nextProvider i18n={i18n}>
    <ThemeProvider attribute='class' defaultTheme='system'>
      <AppTheme>
        <RouterProvider router={router} />
      </AppTheme>
    </ThemeProvider>
  </I18nextProvider>,
)
