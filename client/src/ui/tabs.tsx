import { makeStyles, mergeClasses, Tab, TabList, tokens } from '@fluentui/react-components'
import { type ComponentProps, createContext, type PropsWithChildren, useContext, useId, useState } from 'react'

interface TabsProps extends PropsWithChildren {
  asChild?: boolean
  defaultValue?: string
  onValueChange?: (value: string) => void
  value?: string
}

interface TabsState {
  id: string
  select: (value: string) => void
  value: string
}

const TabsContext = createContext<TabsState | null>(null)

function useTabs() {
  const state = useContext(TabsContext)
  if (!state) {
    throw new Error('Tabs components require a Tabs.Root')
  }
  return state
}

const useStyles = makeStyles({
  list: { borderBottom: `1px solid ${tokens.colorNeutralStroke2}`, minWidth: 0 },
  wrap: { flexWrap: 'wrap' },
  tab: { flexShrink: 0 },
  label: { display: 'inline-flex', alignItems: 'center' },
  panel: {
    minWidth: 0,
    ':focus-visible': { outline: `2px solid ${tokens.colorStrokeFocus2}`, outlineOffset: '-2px' },
  },
})

export function Root({ asChild, children, defaultValue, onValueChange, value }: TabsProps) {
  const id = useId()
  const [current, setCurrent] = useState(defaultValue ?? '')
  const selected = value ?? current
  function select(next: string) {
    if (next !== selected) {
      if (value === undefined) {
        setCurrent(next)
      }
      onValueChange?.(next)
    }
  }
  return (
    <TabsContext.Provider value={{ id, select, value: selected }}>
      {asChild ? children : <div>{children}</div>}
    </TabsContext.Provider>
  )
}

export function List({ className, wrap, ...props }: ComponentProps<'div'> & { wrap?: 'wrap' }) {
  const styles = useStyles()
  const { select, value } = useTabs()
  return (
    <TabList
      {...props}
      className={mergeClasses(styles.list, wrap === 'wrap' && styles.wrap, className)}
      onTabSelect={(event, data) => {
        if (!event.defaultPrevented && typeof data.value === 'string') {
          select(data.value)
        }
      }}
      reserveSelectedTabSpace={false}
      selectedValue={value}
      selectTabOnFocus
    />
  )
}

export function Trigger({ className, onClick, onFocus, value, ...props }: ComponentProps<typeof Tab> & { value: string }) {
  const styles = useStyles()
  const { id } = useTabs()
  return (
    <Tab
      {...props}
      aria-controls={onClick ? undefined : `${id}-panel-${value}`}
      className={mergeClasses(styles.tab, className)}
      content={{ className: styles.label }}
      id={`${id}-tab-${value}`}
      onClick={onClick}
      onFocus={(event) => {
        onFocus?.(event)
        // An action tab (e.g. Add user) opens a dialog instead of replacing the active panel.
        if (onClick) {
          event.preventDefault()
        }
      }}
      value={value}
    />
  )
}

export function Content({ children, className, value, ...props }: ComponentProps<'div'> & { value: string }) {
  const styles = useStyles()
  const { id, value: selected } = useTabs()
  return (
    <div
      {...props}
      aria-labelledby={`${id}-tab-${value}`}
      className={mergeClasses(styles.panel, className)}
      hidden={value !== selected}
      id={`${id}-panel-${value}`}
      role='tabpanel'
      tabIndex={0}
    >
      {value === selected ? children : null}
    </div>
  )
}
