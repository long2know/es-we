import {
  makeStyles,
  Menu,
  MenuDivider,
  MenuGroup,
  MenuGroupHeader,
  MenuItem,
  menuItemClassNames,
  MenuList,
  MenuPopover,
  type MenuProps,
  MenuTrigger,
  mergeClasses,
  tokens,
  useMenuItem_unstable,
  useMenuItemStyles_unstable,
  useModalAttributes,
} from '@fluentui/react-components'
import { ChevronDown16Regular } from '@fluentui/react-icons'
import {
  Children,
  cloneElement,
  type ComponentProps,
  createContext,
  type HTMLAttributes,
  isValidElement,
  type PropsWithChildren,
  type ReactElement,
  type ReactNode,
  useContext,
} from 'react'
import { Slot } from './slot.tsx'

export { MenuDivider as Separator, MenuGroupHeader as Label }

interface RootProps extends Pick<MenuProps, 'children' | 'open' | 'defaultOpen'> {
  modal?: boolean
  onOpenChange?: (open: boolean) => void
}

const ModalContext = createContext<ReturnType<typeof useModalAttributes> | undefined>(undefined)

const useStyles = makeStyles({
  surface: {
    maxHeight: 'min(75dvh, 32rem)',
    maxWidth: 'calc(100vw - 1rem)',
    overflowY: 'auto',
    overscrollBehavior: 'contain',
  },
  solid: {
    [`& .${menuItemClassNames.root}:is(:focus-visible, :hover, [aria-expanded="true"])`]: {
      backgroundColor: tokens.colorBrandBackground,
      color: tokens.colorNeutralForegroundOnBrand,
    },
  },
  row: {
    display: 'flex',
    gap: tokens.spacingHorizontalS,
    alignItems: 'center',
    textDecorationLine: 'none',
  },
  danger: {
    color: tokens.colorStatusDangerForeground1,
    ':hover': { backgroundColor: tokens.colorStatusDangerBackground1, color: tokens.colorStatusDangerForeground1 },
  },
})

export function Root({ modal = true, onOpenChange, ...props }: RootProps) {
  const attributes = useModalAttributes({ trapFocus: modal })
  return (
    <ModalContext.Provider value={modal ? attributes : undefined}>
      <Menu {...props} onOpenChange={(_, { open }) => onOpenChange?.(open)} />
    </ModalContext.Provider>
  )
}

export function Trigger({ children }: { children: ReactElement<HTMLAttributes<HTMLElement>> }) {
  const modal = useContext(ModalContext)
  function trigger(child: ReactElement<HTMLAttributes<HTMLElement>>) {
    return (
      <MenuTrigger disableButtonEnhancement>
        {cloneElement(child, {
          ...modal?.triggerAttributes,
          onKeyDown(event) {
            child.props.onKeyDown?.(event)
            if (['ArrowDown', 'Enter', ' ', 'Escape'].includes(event.key)) {
              event.stopPropagation()
            }
          },
        })}
      </MenuTrigger>
    )
  }
  // A positioned wrapper can own hover styling, but the button inside must own focus and aria-expanded.
  if (children.type === 'div' && isValidElement<HTMLAttributes<HTMLElement>>(children.props.children)) {
    return cloneElement(children, {}, trigger(children.props.children))
  }
  return trigger(children)
}

export function TriggerIcon() {
  return <ChevronDown16Regular aria-hidden />
}

function groupMenuItems(children: ReactNode) {
  const items = Children.toArray(children)
  const result: ReactNode[] = []
  for (let i = 0; i < items.length; i++) {
    const header = items[i]
    if (!isValidElement(header) || header.type !== MenuGroupHeader) {
      result.push(header)
      continue
    }
    const group: ReactNode[] = [header]
    while (i + 1 < items.length) {
      const next = items[i + 1]
      if (isValidElement(next) && (next.type === MenuDivider || next.type === MenuGroupHeader)) {
        break
      }
      group.push(next)
      i++
    }
    result.push(<MenuGroup key={header.key}>{group}</MenuGroup>)
  }
  return result
}

export function Content({ children, variant }: PropsWithChildren<{ variant?: 'solid' }>) {
  const modal = useContext(ModalContext)
  const styles = useStyles()
  return (
    <MenuPopover
      className={mergeClasses(styles.surface, variant === 'solid' && styles.solid)}
      onKeyDown={(event) => event.stopPropagation()}
    >
      <div {...modal?.modalAttributes}>
        <MenuList>{groupMenuItems(children)}</MenuList>
      </div>
    </MenuPopover>
  )
}

function LinkItem({ ref, ...props }: ComponentProps<typeof MenuItem>) {
  const styles = useStyles()
  const state = useMenuItem_unstable(props, ref ?? null)
  useMenuItemStyles_unstable(state)
  return (
    <Slot {...state.root} className={mergeClasses(state.root.className, styles.row)}>
      {props.children}
    </Slot>
  )
}

export function Item({ asChild, className, color, ...props }: ComponentProps<typeof MenuItem> & { asChild?: boolean }) {
  const styles = useStyles()
  const Component = asChild ? LinkItem : MenuItem
  return (
    <Component
      {...props}
      className={mergeClasses(color === 'red' && styles.danger, className)}
      content={{ className: styles.row }}
    />
  )
}

export function Sub({ children }: Pick<MenuProps, 'children'>) {
  return <Menu hoverDelay={180}>{children}</Menu>
}

export function SubTrigger({ children }: PropsWithChildren) {
  return (
    <MenuTrigger disableButtonEnhancement>
      <Item>{children}</Item>
    </MenuTrigger>
  )
}

export { Content as SubContent }
