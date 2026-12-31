import { makeStyles, mergeClasses, tokens } from '@fluentui/react-components'
import type { ComponentProps } from 'react'

const useStyles = makeStyles({
  code: {
    fontFamily: tokens.fontFamilyMonospace,
    color: tokens.colorBrandForeground2,
    backgroundColor: tokens.colorBrandBackground2,
    paddingInline: tokens.spacingHorizontalXS,
    borderRadius: tokens.borderRadiusSmall,
  },
})

export function Code({ className, ...props }: ComponentProps<'code'>) {
  const styles = useStyles()
  return <code {...props} className={mergeClasses(styles.code, className)} />
}
