import {
  makeStyles,
  mergeClasses,
  Popover as FluentPopover,
  PopoverSurface,
  PopoverTrigger,
  tokens,
  useMergedRefs,
  usePopoverContext_unstable,
} from '@fluentui/react-components'
import { cloneElement, type ComponentProps, type HTMLAttributes, isValidElement, type ReactElement, type RefAttributes } from 'react'

interface ContentProps extends ComponentProps<typeof PopoverSurface> {
  align?: 'center'
  hideWhenDetached?: boolean
  side?: 'top' | 'bottom'
  size?: '1'
}

interface RootProps {
  children: [ReactElement<HTMLAttributes<HTMLElement>>, ReactElement<ContentProps>]
  defaultOpen?: boolean
  onOpenChange?: (open: boolean) => void
  open?: boolean
}

const useStyles = makeStyles({
  compact: { padding: tokens.spacingHorizontalS },
  hideWhenDetached: { '&[data-popper-reference-hidden]': { visibility: 'hidden' } },
})

function Root({ children, defaultOpen, onOpenChange, open, hover = false }: RootProps & { hover?: boolean }) {
  const [trigger, surface] = children
  const { align, side, size } = surface.props
  const target = trigger.props.children
  const label = isValidElement<HTMLAttributes<HTMLElement>>(target) ? target.props['aria-label'] ?? target.props.title : undefined
  return (
    <FluentPopover
      defaultOpen={defaultOpen}
      mouseLeaveDelay={200}
      onOpenChange={(_, data) => onOpenChange?.(data.open)}
      open={open}
      openOnHover={hover}
      positioning={{ align: align ?? 'center', position: side === 'top' ? 'above' : 'below' }}
      size={size === '1' ? 'small' : 'medium'}
      trapFocus={!hover}
      unstable_disableAutoFocus={hover}
    >
      {trigger}
      {!hover && label && !surface.props['aria-label'] ? cloneElement(surface, { 'aria-label': label }) : surface}
    </FluentPopover>
  )
}

function Trigger({ children }: { children: ReactElement<HTMLAttributes<HTMLElement>> }) {
  return (
    <PopoverTrigger disableButtonEnhancement>
      {cloneElement(children, { 'aria-haspopup': 'dialog' })}
    </PopoverTrigger>
  )
}

function Content({ align, side, size, className, hideWhenDetached, ...props }: ContentProps) {
  const styles = useStyles()
  return (
    <PopoverSurface
      {...props}
      className={mergeClasses(size === '1' && styles.compact, hideWhenDetached && styles.hideWhenDetached, className)}
    />
  )
}

function HoverRoot(props: RootProps) {
  return <Root {...props} hover />
}

type PreviewProps = HTMLAttributes<HTMLElement> & RefAttributes<HTMLElement>

// A save thumbnail already sits inside the launch button; it must not become a second button.
function HoverTrigger({ children }: { children: ReactElement<PreviewProps> }) {
  const trigger = usePopoverContext_unstable((popover) => popover.triggerRef)
  const setOpen = usePopoverContext_unstable((popover) => popover.setOpen)
  const ref = useMergedRefs(trigger, children.props.ref)
  return cloneElement(children, {
    ref,
    onFocus(event) {
      children.props.onFocus?.(event)
      setOpen(event, true)
    },
    onBlur(event) {
      children.props.onBlur?.(event)
      setOpen(event, false)
    },
    onKeyDown(event) {
      children.props.onKeyDown?.(event)
      if (!event.defaultPrevented && event.key === 'Escape') {
        setOpen(event, false)
        event.preventDefault()
      }
    },
    onMouseEnter(event) {
      children.props.onMouseEnter?.(event)
      setOpen(event, true)
    },
    onMouseLeave(event) {
      children.props.onMouseLeave?.(event)
      setOpen(event, false)
    },
  })
}

export const Popover = { Root, Trigger, Content }
export const HoverCard = { Root: HoverRoot, Trigger: HoverTrigger, Content }
