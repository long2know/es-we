import { Tooltip as FluentTooltip } from '@fluentui/react-components'
import { cloneElement, type HTMLAttributes, isValidElement, type ReactElement, type ReactNode, useState } from 'react'

interface TooltipProps {
  children: ReactElement<HTMLAttributes<HTMLElement>>
  content: ReactNode
  defaultOpen?: boolean
  delayDuration?: number
  maxWidth?: string
  open?: boolean
  side?: 'right' | 'top'
  width?: string
}

export function Tooltip({ children, content, defaultOpen, delayDuration, maxWidth, open, side, width }: TooltipProps) {
  const [visible, setVisible] = useState(defaultOpen ?? false)
  if (open === false) {
    return children
  }
  const preview = isValidElement(content) && content.type === 'img'
  const trigger = children.type === 'span' ? cloneElement(children, { tabIndex: children.props.tabIndex ?? 0 }) : children
  return (
    <FluentTooltip
      content={{ children: content, style: { width, maxWidth } }}
      onVisibleChange={(_, data) => setVisible(data.visible)}
      positioning={side === 'right' ? 'after' : 'above'}
      relationship={preview ? 'inaccessible' : 'description'}
      showDelay={delayDuration}
      visible={open ?? visible}
      withArrow
    >
      {trigger}
    </FluentTooltip>
  )
}
