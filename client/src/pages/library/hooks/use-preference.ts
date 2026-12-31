import { useAtom } from 'jotai'
import useSWRMutation from 'swr/mutation'
import { client, type InferRequestType, parseResponse } from '#@/api/client.ts'
import type { PreferenceSnippet } from '#@/constants/preference.ts'
import { preferenceAtom } from '#@/pages/atoms.ts'
import { useGlobalLoaderData } from '#@/pages/hooks/use-global-loader-data.ts'

const { $post } = client.preference

export function usePreference() {
  const page = useGlobalLoaderData()
  const [updatedPreference, setPreference] = useAtom(preferenceAtom)
  const preference = updatedPreference ?? page.preference

  const { isMutating: isLoading, trigger } = useSWRMutation(
    { endpoint: 'preference', method: 'post' },
    (_key, { arg: json }: { arg: InferRequestType<typeof $post>['json'] }) => parseResponse($post({ json })),
  )

  async function update(value: PreferenceSnippet) {
    if (value) {
      const newPreference = await trigger(value)
      setPreference(newPreference)
      return newPreference
    }
    return preference
  }

  return { isLoading, preference, setPreference, update }
}
