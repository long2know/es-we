import { Dropdown, Listbox, makeStyles, mergeClasses, Option, shorthands, type SlotRenderFunction, tokens } from '@fluentui/react-components'
import {
  Children,
  cloneElement,
  type ComponentProps,
  createContext,
  isValidElement,
  type KeyboardEvent,
  type PropsWithChildren,
  type ReactElement,
  type ReactNode,
  useContext,
} from 'react'
import { type ControlSize, controlSizes } from './sizes.ts'
import { useFieldValue } from './use_field_value.ts'

export { Divider as Separator, OptionGroup as Group } from '@fluentui/react-components'

type SelectContent = ReactElement<ComponentProps<typeof Listbox>>

export interface RootProps {
  children?: [ReactElement, SelectContent]
  defaultValue?: string
  disabled?: boolean
  name?: string
  onValueChange?(value: string): void
  size?: ControlSize
  value?: string
}

interface TriggerProps extends Omit<ComponentProps<'button'>, 'type' | 'name' | 'value'> {
  variant?: 'surface' | 'ghost'
}

const SelectContext = createContext<(Omit<RootProps, 'children'> & { options: SelectContent }) | null>(null)

const useStyles = makeStyles({
  control: { minWidth: 0, maxWidth: '100%' },
  button: {
    gap: tokens.spacingHorizontalS,
    ':focus-visible': { outline: `2px solid ${tokens.colorStrokeFocus2}`, outlineOffset: '2px' },
  },
  list: { maxHeight: 'min(60dvh, 24rem)', maxWidth: 'calc(100vw - 1rem)', overscrollBehavior: 'contain' },
  ghost: {
    backgroundColor: 'transparent',
    ...shorthands.borderStyle('none'),
    ':hover': { backgroundColor: tokens.colorSubtleBackgroundHover },
    '::after': { display: 'none' },
  },
})

function textOf(children: ReactNode): string {
  const parts: string[] = []
  Children.forEach(children, (child) => {
    if (typeof child === 'string' || typeof child === 'number') {
      parts.push(String(child))
    } else if (isValidElement<PropsWithChildren>(child)) {
      parts.push(textOf(child.props.children))
    }
  })
  return parts.join('').trim()
}

// Options can be nested inside groups, fragments or shader-preview tooltips.
function selectedLabel(options: ReactNode, value: string): ReactNode {
  for (const option of Children.toArray(options)) {
    if (!isValidElement<PropsWithChildren<{ value?: string }>>(option)) {
      continue
    }
    if (option.type === Item) {
      if (option.props.value === value) {
        return option.props.children
      }
    } else {
      const label = selectedLabel(option.props.children, value)
      if (label !== undefined) {
        return label
      }
    }
  }
}

export function Root({ children, ...props }: RootProps) {
  if (!children) {
    return null
  }
  const [trigger, options] = children
  return <SelectContext.Provider value={{ ...props, options }}>{trigger}</SelectContext.Provider>
}

export function Trigger({ children, className, disabled, onKeyDown, ref, variant, ...props }: TriggerProps) {
  const context = useContext(SelectContext)
  if (!context) {
    throw new Error('Select.Trigger requires a Select.Root')
  }
  const { defaultValue, name, onValueChange, options, size = '2', value } = context
  const selection = useFieldValue(ref, value, defaultValue ?? '')
  const styles = useStyles()
  const inactive = disabled || context.disabled
  const label = children ?? selectedLabel(options, selection.value) ?? selection.value
  const renderList: SlotRenderFunction<ComponentProps<typeof Listbox>> = (_, slotProps) => cloneElement(options, slotProps)
  const button = {
    ...props,
    'data-ui-autofocus': props.autoFocus || undefined,
    children: label,
    className: mergeClasses(styles.button, className),
    onKeyDown(event: KeyboardEvent<HTMLButtonElement>) {
      onKeyDown?.(event)
      if (event.defaultPrevented || event.currentTarget.getAttribute('aria-expanded') === 'true') {
        event.stopPropagation()
      }
    },
  }

  return (
    <>
      <Dropdown
        button={button}
        className={mergeClasses(styles.control, variant === 'ghost' && styles.ghost)}
        disabled={inactive}
        listbox={{ ...options.props, children: renderList }}
        onOptionSelect={(_, { optionValue }) => {
          if (!inactive && optionValue !== undefined && optionValue !== selection.value) {
            selection.change(optionValue)
            onValueChange?.(optionValue)
          }
        }}
        ref={selection.field}
        selectedOptions={selection.value === '' ? [] : [selection.value]}
        size={controlSizes[size]}
        value={textOf(label) || selection.value}
      >
        {options.props.children}
      </Dropdown>
      {name ? <input disabled={inactive} name={name} type='hidden' value={selection.value} /> : null}
    </>
  )
}

export function Content({ className, ...props }: ComponentProps<typeof Listbox>) {
  const styles = useStyles()
  return <Listbox {...props} className={mergeClasses(styles.list, className)} />
}

export function Item({ children, value, ...props }: ComponentProps<'div'> & { value: string; disabled?: boolean }) {
  return (
    <Option {...props} text={textOf(children) || value} value={value}>
      {children}
    </Option>
  )
}
