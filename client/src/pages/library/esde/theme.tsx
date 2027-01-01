import type { CSSProperties, ReactNode } from 'react'
import type { Rom } from '#@/api/models.ts'
import type { ThemeElement, ThemeView } from './theme-converter.ts'
import { ThemeContext, useThemeState } from './theme-state.ts'
import './theme.css'

export { ThemeButton } from './theme-button.tsx'
export { parseThemeXml, serializeThemeXml } from './theme-converter.ts'
export { ThemeLayers } from './theme-layers.tsx'

interface ThemeProps {
  children: ReactNode
  rom?: Rom
  system: string
  view: ThemeView
}

type ThemeStyle = CSSProperties & Record<`--esde-${string}`, string | number | undefined>

function primaryStyle(element: ThemeElement, font?: string): ThemeStyle {
  const { pos, origin = [0, 0], size, itemSize, itemSpacing } = element
  const style: ThemeStyle = {
    '--esde-text': element.primaryColor ?? element.textColor,
    '--esde-accent': element.selectedColor ?? element.textSelectedColor,
    '--esde-font': font,
    '--esde-font-size': element.fontSize && `max(.75rem, ${element.fontSize * 100}vmin)`,
    '--esde-line-height': element.lineSpacing,
    '--esde-case': element.letterCase,
    '--esde-align': element.horizontalAlignment,
    '--esde-primary-bg': element.color,
    '--esde-item-bg': element.textBackgroundColor ?? element.backgroundColor,
    '--esde-selector': element.selectedBackgroundColor ?? element.textSelectedBackgroundColor ?? element.selectorColor,
    '--esde-item-width': itemSize && `${itemSize[0] * 100}vw`,
    '--esde-item-height': itemSize && `${itemSize[1] * 100}dvh`,
    '--esde-gap-x': itemSpacing && `${itemSpacing[0] * 100}vw`,
    '--esde-gap-y': itemSpacing && `${itemSpacing[1] * 100}dvh`,
    '--esde-item-scale': element.itemScale,
    '--esde-item-opacity': element.unfocusedItemOpacity,
  }

  if (pos || size) {
    // The primary is the user's only navigation surface. Keep it inside the stage.
    const [x, y] = pos ?? [0, 0]
    const width = Math.min(1, Math.max(0.16, size?.[0] || 1 - x))
    const height = Math.min(1, Math.max(0.12, size?.[1] || 1 - y))
    style['--esde-left'] = `${100 * Math.max(0, Math.min(1 - width, x - width * origin[0]))}%`
    style['--esde-top'] = `${100 * Math.max(0, Math.min(1 - height, y - height * origin[1]))}%`
    style['--esde-width'] = `${100 * width}%`
    style['--esde-height'] = `${100 * height}%`
  }
  return style
}

export function EsdeTheme({ children, rom, system, view }: Readonly<ThemeProps>) {
  const state = useThemeState(view, system, rom)
  const controls = state.elements.filter(({ kind }) => kind === 'carousel' || kind === 'grid' || kind === 'textlist')
  const preferred = view === 'system' ? 'carousel' : view === 'grid' ? 'grid' : 'textlist'
  const primary = controls.find(({ kind }) => kind === preferred) ?? controls[0]
  const style = primary && primaryStyle(primary, state.resource(primary.fontPath, system, 'font'))

  return (
    <ThemeContext value={state}>
      <div
        className='esde-theme'
        data-aspect-ratio={state.ratio}
        data-orientation={primary?.type?.startsWith('vertical') ? 'vertical' : 'horizontal'}
        data-positioned={primary?.pos || primary?.size ? true : undefined}
        data-primary={primary?.kind}
        data-testid='esde-theme'
        data-theme-name={state.builtIn ? 'afterglow' : 'custom'}
        data-view={view}
        style={style}
      >
        {children}
      </div>
    </ThemeContext>
  )
}
