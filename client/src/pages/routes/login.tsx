import { defaultRedirectTo } from '#@/constants/auth.ts'
import { loadPageData, type CommonLoaderData } from '#@/utils/client/loader-data.ts'
import { getPublicRedirectPath, withBasePath } from '#@/utils/isomorphic/base-url.ts'

interface LoginData extends CommonLoaderData {
  error?: { message: string }
  formType: 'login' | 'register' | 'oauth' | 'oidc'
  redirectTo: string
}

export async function loader(args: Parameters<typeof loadPageData>[0]) {
  const data = await loadPageData<LoginData>(args)
  data.redirectTo = getPublicRedirectPath(data.redirectTo) ?? withBasePath(defaultRedirectTo)
  return data
}

export { LoginPage as Component } from '../login/page.tsx'
