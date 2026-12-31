import { useLoaderData } from 'react-router'
import type { CommonLoaderData } from '#@/utils/client/loader-data.ts'

export const useGlobalLoaderData = useLoaderData<CommonLoaderData>
