import {
  Dialog as FluentDialog,
  DialogContent,
  type DialogProps,
  DialogSurface,
  DialogTitle,
  DialogTrigger,
  makeStyles,
  mergeClasses,
  tokens,
  useDialogContext_unstable,
  useEventCallback,
  useFocusFinders,
  useMergedRefs,
} from '@fluentui/react-components'
import {
  type ButtonHTMLAttributes,
  Children,
  cloneElement,
  type ComponentProps,
  createContext,
  isValidElement,
  type PropsWithChildren,
  type RefObject,
  useContext,
  useEffect,
  useLayoutEffect,
  useRef,
} from 'react'
import { useTranslation } from 'react-i18next'

export interface RootProps extends PropsWithChildren {
  defaultOpen?: boolean
  onOpenChange?: (open: boolean) => void
  open?: boolean
}

interface ContentProps extends ComponentProps<typeof DialogSurface> {
  maxWidth?: string
  onEscapeKeyDown?: (event: Event) => void
  onOpenAutoFocus?: (event: Event) => void
  onPointerDownOutside?: (event: Event) => void
  width?: string
}

const useStyles = makeStyles({
  surface: {
    width: 'min(600px, calc(100vw - 2rem))',
    maxWidth: 'calc(100vw - 2rem)',
    maxHeight: 'calc(100dvh - 2rem)',
    overflowY: 'auto',
    overscrollBehavior: 'contain',
    '@media (max-width: 480px)': { padding: tokens.spacingHorizontalL },
  },
  title: { marginBottom: tokens.spacingVerticalM, paddingInlineEnd: tokens.spacingHorizontalXXXL },
  description: { fontSize: tokens.fontSizeBase300, lineHeight: tokens.lineHeightBase300 },
})

type FocusScope = RefObject<{ surface: HTMLElement; opener: HTMLElement } | null>
const RestoreContext = createContext<FocusScope | null>(null)

function restoreFocus(scope: FocusScope | null) {
  if (!scope?.current) {
    return
  }
  const { surface, opener } = scope.current
  scope.current = null
  const doc = surface.ownerDocument
  if (opener.isConnected && (surface.contains(doc.activeElement) || doc.activeElement === doc.body)) {
    opener.focus({ preventScroll: true })
  }
}

export function Root({ children, onOpenChange, ...props }: RootProps & Pick<DialogProps, 'modalType'>) {
  const scope: FocusScope = useRef(null)
  // When the route unmounts, return focus before Fluent disposes its last focus manager.
  useLayoutEffect(() => () => restoreFocus(scope), [])
  const [first, second] = Children.toArray(children).filter(isValidElement)
  if (!first) {
    return null
  }
  return (
    <RestoreContext.Provider value={scope}>
      <FluentDialog {...props} onOpenChange={(_, { open }) => onOpenChange?.(open)}>
        {second ? [first, second] : first}
      </FluentDialog>
    </RestoreContext.Provider>
  )
}

export function Trigger({ children }: PropsWithChildren) {
  const open = useDialogContext_unstable((dialog) => dialog.open)
  const titleId = useDialogContext_unstable((dialog) => dialog.dialogTitleId)
  if (!isValidElement<ButtonHTMLAttributes<HTMLButtonElement>>(children)) {
    return null
  }
  return (
    <DialogTrigger action='open' disableButtonEnhancement>
      {cloneElement(children, {
        'aria-controls': open ? `${titleId}-surface` : undefined,
        'aria-expanded': open,
        'aria-haspopup': 'dialog',
      })}
    </DialogTrigger>
  )
}

export function Close({ children }: PropsWithChildren) {
  const { t } = useTranslation()
  if (!isValidElement<ButtonHTMLAttributes<HTMLButtonElement>>(children)) {
    return null
  }
  const content = children.props.children
  const iconOnly = isValidElement<PropsWithChildren>(content) && !content.props.children
  return (
    <DialogTrigger action='close' disableButtonEnhancement>
      {iconOnly && !children.props['aria-label']
        ? cloneElement(children, { 'aria-label': children.props.title ?? t('common.close') })
        : children}
    </DialogTrigger>
  )
}

export function Content({
  children,
  className,
  maxWidth,
  onEscapeKeyDown,
  onFocusCapture,
  onKeyDown,
  onOpenAutoFocus,
  onPointerDownOutside,
  ref,
  style,
  width,
  ...props
}: ContentProps) {
  const styles = useStyles()
  const open = useDialogContext_unstable((dialog) => dialog.open)
  const titleId = useDialogContext_unstable((dialog) => dialog.dialogTitleId)
  const hasDescription = Children.toArray(children).some((child) => isValidElement(child) && child.type === Description)
  const surfaceRef = useMergedRefs(ref)
  const scope = useContext(RestoreContext)
  const { findFirstFocusable } = useFocusFinders()
  const blockDismiss = useRef(false)
  const notifyOpen = useEventCallback((event: Event) => onOpenAutoFocus?.(event))

  useLayoutEffect(() => {
    if (open) {
      return () => restoreFocus(scope)
    }
  }, [open, scope])

  useEffect(() => {
    const surface = surfaceRef.current
    if (!open || !surface) {
      return
    }
    const event = new Event('openAutoFocus', { cancelable: true })
    notifyOpen(event)
    // Fluent initially focuses the first field. An explicit edit target takes precedence.
    const target = event.defaultPrevented ? surface : surface.querySelector<HTMLElement>('[data-ui-autofocus]')
    const frame = requestAnimationFrame(() => {
      if (target) {
        target.focus()
      } else if (!surface.ownerDocument.activeElement?.closest('[aria-modal="true"]')) {
        // Route-level focus restoration can run just after a persistent dialog remounts.
        const first = findFirstFocusable(surface) ?? surface
        first.focus({ preventScroll: true })
      }
    })
    return () => cancelAnimationFrame(frame)
  }, [findFirstFocusable, notifyOpen, open, surfaceRef])

  return (
    <DialogSurface
      aria-describedby={hasDescription ? `${titleId}-description` : undefined}
      id={`${titleId}-surface`}
      {...props}
      backdrop={{
        onPointerDown(event) {
          onPointerDownOutside?.(event.nativeEvent)
          blockDismiss.current = event.nativeEvent.defaultPrevented
        },
        onClick(event) {
          if (blockDismiss.current) {
            event.preventDefault()
            blockDismiss.current = false
          }
        },
      }}
      className={mergeClasses(styles.surface, className)}
      onFocusCapture={(event) => {
        const { currentTarget: surface, relatedTarget } = event
        if (scope && !scope.current && !surface.contains(relatedTarget)) {
          // Menu-launched dialogs have no Dialog.Trigger; capture the actual focus handoff.
          const opener = surface.ownerDocument.querySelector(`[aria-controls="${CSS.escape(surface.id)}"]`) ?? relatedTarget
          if (opener instanceof HTMLElement) {
            scope.current = { surface, opener }
          }
        }
        onFocusCapture?.(event)
      }}
      onKeyDown={(event) => {
        event.stopPropagation()
        onKeyDown?.(event)
        if (event.key === 'Escape' && !event.defaultPrevented) {
          onEscapeKeyDown?.(event.nativeEvent)
          if (event.nativeEvent.defaultPrevented) {
            event.preventDefault()
          }
        }
      }}
      ref={surfaceRef}
      style={{ width, maxWidth, ...style }}
    >
      {children}
    </DialogSurface>
  )
}

export function Title({ className, ...props }: ComponentProps<typeof DialogTitle>) {
  const styles = useStyles()
  return <DialogTitle {...props} className={mergeClasses(styles.title, className)} />
}

export function Description({ className, size, ...props }: ComponentProps<typeof DialogContent> & { size?: '2' }) {
  const styles = useStyles()
  const titleId = useDialogContext_unstable((dialog) => dialog.dialogTitleId)
  return (
    <DialogContent
      {...props}
      className={mergeClasses(size === '2' && styles.description, className)}
      id={`${titleId}-description`}
    />
  )
}
