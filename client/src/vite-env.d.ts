/// <reference types="vite/client" />

declare module 'atropos/css'

declare module 'gamepad.js' {
  export interface GamepadButtonEvent {
    button: number
    gamepad: Gamepad
    index: number
    pressed: boolean
    value: number
  }

  export class GamepadListener {
    constructor(options: { button: { analog: boolean } })
    start(): void
    on(name: 'gamepad:button', handler: (event: CustomEvent<GamepadButtonEvent>) => void): void
  }
}
