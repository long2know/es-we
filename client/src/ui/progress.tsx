import { ProgressBar, useDialogContext_unstable } from '@fluentui/react-components'
import type { ComponentProps } from 'react'

export function Progress({ size, ...props }: ComponentProps<typeof ProgressBar> & { size?: '3' }) {
  const titleId = useDialogContext_unstable((dialog) => dialog.dialogTitleId)
  return (
    <ProgressBar
      aria-labelledby={titleId}
      bar={{ className: 'fui-ProgressBar-bar' }}
      {...props}
      thickness={size === '3' ? 'large' : 'medium'}
    />
  )
}
