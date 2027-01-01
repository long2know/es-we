import type { CSSProperties } from 'react'
import { useTranslation } from 'react-i18next'
import type { Rom } from '#@/api/models.ts'
import { isPlatformName, platformMap } from '#@/constants/platform.ts'
import { getRomGoodcodes } from '#@/utils/client/library.ts'
import type { ThemeElement } from './theme-converter.ts'
import { themeResource } from './theme-files.ts'
import { ThemeMedia } from './theme-media.tsx'
import { useRoomTheme } from './theme-state.ts'

function layerStyle(element: ThemeElement): CSSProperties {
  const { pos = [0, 0], origin = [0, 0], cropPos = [0.5, 0.5] } = element
  const [width, height] = element.size ?? element.maxSize ?? element.cropSize ?? [1, element.kind === 'text' ? 0 : 1]
  return {
    left: `${pos[0] * 100}%`,
    top: `${pos[1] * 100}%`,
    width: width ? `${width * 100}%` : 'auto',
    height: height ? `${height * 100}%` : 'auto',
    transform: `translate(${-100 * origin[0]}%, ${-100 * origin[1]}%) rotate(${element.rotation ?? 0}deg)`,
    zIndex: Math.min(99, Math.max(0, Math.round(element.zIndex ?? (element.kind === 'text' ? 20 : 10)))),
    opacity: element.opacity,
    objectFit: element.size ? 'fill' : !element.maxSize && element.cropSize ? 'cover' : 'contain',
    objectPosition: `${cropPos[0] * 100}% ${cropPos[1] * 100}%`,
  }
}

function metadata(key: string, rom: Rom) {
  switch (key) {
    case 'name': return rom.gameName || getRomGoodcodes(rom).rom
    case 'description': return rom.gameDescription
    case 'developer': return rom.gameDeveloper
    case 'publisher': return rom.gamePublisher
    case 'genre': return rom.gameGenres
    case 'players': return rom.gamePlayers
    case 'rating': return rom.gameRating
    case 'releaseyear': return rom.gameReleaseYear
    case 'releasedate': return rom.gameReleaseDate
  }
}

export function ThemeLayers() {
  const { t } = useTranslation()
  const { elements, system, rom, resource } = useRoomTheme()
  const fullName = isPlatformName(system) ? t(platformMap[system].displayNameI18nKey) : system
  return (
    <>
      {elements.map((element) => {
        if (element.visible === false || element.opacity === 0) return null
        const { kind, name } = element
        const key = `${kind}:${name}`
        if (kind === 'video' || kind === 'image') {
          return <ThemeMedia element={element} key={key} style={layerStyle(element)} />
        }
        if (kind !== 'text') return null
        const field = element.metadata ?? (name.startsWith('md_') ? name.slice(3) : '')
        let value = element.text && themeResource(element.text.replaceAll('${system.fullName}', fullName), system)
        if (element.systemdata === 'name') value = system
        if (element.systemdata === 'fullname') value = fullName
        if (rom && field) value = metadata(field, rom)?.toString()
        if (!value && !element.defaultValue) return null
        return (
          <div
            aria-hidden
            className='esde-layer esde-layer-text'
            data-esde-element={name}
            data-esde-field={field || undefined}
            key={key}
            style={{
              ...layerStyle(element),
              color: element.color,
              backgroundColor: element.backgroundColor,
              fontFamily: resource(element.fontPath, system, 'font'),
              fontSize: element.fontSize ? `${element.fontSize * 100}vmin` : undefined,
              lineHeight: element.lineSpacing,
              textAlign: element.horizontalAlignment,
              alignContent: element.verticalAlignment === 'bottom' ? 'end' : element.verticalAlignment === 'top' ? 'start' : 'center',
              textTransform: element.letterCase,
            }}
          >
            {value || element.defaultValue}
          </div>
        )
      })}
    </>
  )
}
