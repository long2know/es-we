import { attemptAsync } from 'es-toolkit'
import type { ComponentProps } from 'react'
import useSWRImmutable from 'swr/immutable'
import type { Rom } from '#@/api/models.ts'
import { imageLoaded } from '#@/utils/client/image.ts'
import { getRomLibretroThumbnail } from '#@/utils/client/library.ts'

async function getRomLogo(rom: Rom) {
  const url = getRomLibretroThumbnail(rom, 'logo', 'libretro')
  const [error] = await attemptAsync(() => imageLoaded(url))
  if (!error) {
    return url
  }
  const response = await fetch(url)
  const text = await response.text()
  if (!text.endsWith('.png')) {
    return ''
  }

  const replacedUrl = new URL(text, url).href
  const [replacedUrlError] = await attemptAsync(() => imageLoaded(replacedUrl))
  if (!replacedUrlError) {
    return replacedUrl
  }
  return ''
}

interface GameLogoProps extends ComponentProps<'img'> {
  goodcodes: { rom: string }
  rom: Rom
}

export function GameLogo({ goodcodes, rom, ...props }: Readonly<GameLogoProps>) {
  const { data } = useSWRImmutable(getRomLibretroThumbnail(rom, 'logo', 'libretro'), () => getRomLogo(rom))

  if (data) {
    return <img alt={`${goodcodes.rom}`} loading='lazy' src={data} {...props} />
  }
}
