import { FluentProvider, type Theme, tokens, webDarkTheme, webLightTheme } from '@fluentui/react-components'
import { makeStyles } from '@griffel/react'
import { useTheme } from 'next-themes'
import type { PropsWithChildren } from 'react'

function withSaturation(theme: Theme) {
  if (!CSS.supports('color', 'hsl(from red h s l)')) {
    return theme
  }
  const colors: Record<string, string> = {}
  for (const [key, color] of Object.entries(theme)) {
    if (key.startsWith('colorBrand') && typeof color === 'string' && color.startsWith('#')) {
      colors[key] = `hsl(from ${color} h calc(s * (var(--saturate, 100%) / 100)) l / alpha)`
    }
  }
  return { ...theme, ...colors }
}

const darkTheme = withSaturation(webDarkTheme)
const lightTheme = withSaturation(webLightTheme)

const useStyles = makeStyles({
  root: {
    '--accent-3': tokens.colorBrandBackground2,
    '--accent-4': tokens.colorBrandBackground2Hover,
    '--accent-9': tokens.colorBrandBackground,
    '--accent-11': tokens.colorBrandForeground1,
    '--amber-11': tokens.colorStatusWarningForeground1,
    '--color-background': tokens.colorNeutralBackground1,
    '--color-overlay': tokens.colorBackgroundOverlay,
    '--color-text': tokens.colorNeutralForeground1,
    '--gray-1': tokens.colorNeutralBackground1,
    '--gray-2': tokens.colorNeutralBackground2,
    '--gray-3': tokens.colorNeutralBackground3,
    '--gray-4': tokens.colorNeutralBackground4,
    '--gray-5': tokens.colorNeutralBackground5,
    '--gray-6': tokens.colorNeutralStroke2,
    '--gray-8': tokens.colorNeutralStrokeAccessible,
    '--gray-9': tokens.colorNeutralForeground4,
    '--gray-10': tokens.colorNeutralForeground3,
    '--gray-11': tokens.colorNeutralForeground2,
    '--gray-a3': `color-mix(in srgb, ${tokens.colorNeutralForeground1} 6%, transparent)`,
    '--gray-a4': `color-mix(in srgb, ${tokens.colorNeutralForeground1} 10%, transparent)`,
    '--gray-a6': `color-mix(in srgb, ${tokens.colorNeutralForeground1} 20%, transparent)`,
    '--green-11': tokens.colorStatusSuccessForeground1,
    '--red-11': tokens.colorStatusDangerForeground1,
    '--space-8': tokens.spacingHorizontalXXXL,
    fontFamily: tokens.fontFamilyBase,
    fontSize: tokens.fontSizeBase400,
    lineHeight: tokens.lineHeightBase400,
  },
})

export function AppTheme({ children }: Readonly<PropsWithChildren>) {
  const { resolvedTheme } = useTheme()
  const styles = useStyles()
  return (
    <FluentProvider applyStylesToPortals className={styles.root} theme={resolvedTheme === 'dark' ? darkTheme : lightTheme}>
      {children}
    </FluentProvider>
  )
}
