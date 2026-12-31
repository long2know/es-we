import { withBasePath } from '#@/utils/isomorphic/base-url.ts'

interface UrlInput {
  param?: Record<string, string>
  query?: Record<string, string | number | undefined>
}

type FormFields = Record<string, string | number | Blob | undefined>

interface RequestInput extends UrlInput {
  form?: FormFields
  header?: Record<string, string>
  json?: unknown
}

interface RequestOptions {
  fetch?: typeof fetch
  headers?: HeadersInit | (() => HeadersInit | Promise<HeadersInit>)
  init?: RequestInit
}

interface ApiResponse<T> extends Response {
  json(): Promise<T>
}

type Empty = Record<string, never>
type RequestArgs<Input> = Empty extends Input
  ? [input?: Input, options?: RequestOptions]
  : [input: Input, options?: RequestOptions]

export type InferRequestType<T> = T extends (input: infer Input, ...args: never[]) => unknown
  ? NonNullable<Input>
  : never
export type InferResponseType<T> = T extends (...args: never[]) => Promise<ApiResponse<infer Output>> ? Output : never

export function apiUrl(path: string, { param, query }: UrlInput = {}) {
  const route = path.replace(/:(\w+)(\{\.\+\})?/gu, (_, key: string, catchAll?: string) => {
    const value = param?.[key]
    if (!value) {
      throw new TypeError(`Missing API path parameter: ${key}`)
    }
    const segments = catchAll ? value.split('/') : [value]
    if (segments.some((segment) => segment === '.' || segment === '..')) {
      throw new TypeError(`Invalid API path parameter: ${key}`)
    }
    return segments.map(encodeURIComponent).join('/')
  })
  const pathname = withBasePath(`/api/v1/${route}`, typeof document === 'undefined' ? '/' : undefined)
  const url = new URL(pathname, globalThis.location?.origin ?? 'http://localhost')
  for (const [name, value] of Object.entries(query ?? {})) {
    if (value !== undefined) {
      url.searchParams.set(name, String(value))
    }
  }
  return url
}

function encodeForm(fields: FormFields) {
  const form = new FormData()
  for (const [name, value] of Object.entries(fields)) {
    if (value !== undefined) {
      form.append(name, value instanceof Blob ? value : String(value))
    }
  }
  return form
}

async function throwResponseError(response: Response): Promise<never> {
  let error: unknown
  try {
    error = await response.json()
  } catch {
    throw response
  }
  throw error ?? response
}

async function send(method: string, path: string, input: RequestInput = {}, options: RequestOptions = {}) {
  const url = apiUrl(path, input)
  const headers = new Headers(input.header)
  const extra = typeof options.headers === 'function' ? await options.headers() : options.headers
  for (const [name, value] of new Headers(extra)) {
    headers.set(name, value)
  }
  let body: BodyInit | undefined
  if (input.json !== undefined) {
    headers.set('Content-Type', 'application/json')
    body = JSON.stringify(input.json)
  } else if (input.form) {
    body = encodeForm(input.form)
  }
  const request = options.fetch ?? fetch
  const response = await request(url.href, { body, credentials: 'same-origin', headers, method, ...options.init })
  // An explicit fetch override handles its own status codes, notably the in-game save conflict (409).
  if (!response.ok && !options.fetch) {
    return throwResponseError(response)
  }
  return response
}

function method(verb: string) {
  return function endpoint<Output, Input extends RequestInput = Empty>(path: string) {
    return async function (...[input, options]: RequestArgs<Input>): Promise<ApiResponse<Output>> {
      return await send(verb, path, input, options)
    }
  }
}

export const get = method('GET')
export const post = method('POST')
export const put = method('PUT')
export const patch = method('PATCH')
export const remove = method('DELETE')

export function file<Input extends UrlInput>(path: string) {
  type ReadInput = Input & { header?: Record<string, string> }
  return {
    $get: get<unknown, ReadInput>(path),
    $head: method('HEAD')<unknown, ReadInput>(path),
    $url(input: Input) {
      return apiUrl(path, input)
    },
  }
}

export function parseResponse<T>(input: ApiResponse<T> | Promise<ApiResponse<T>>): Promise<T>
export async function parseResponse(input: Response | Promise<Response>): Promise<unknown> {
  const response = await input
  if (!response.ok) {
    return throwResponseError(response)
  }
  if (!response.body) {
    return
  }
  const type = response.headers.get('Content-Type')?.split(';', 1)[0].trim().toLowerCase()
  return type === 'application/json' || type?.endsWith('+json') ? response.json() : response.text()
}
