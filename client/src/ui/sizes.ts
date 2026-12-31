export const controlSizes = { '1': 'small', '2': 'medium', '3': 'large', '4': 'large' } as const

export type ControlSize = Exclude<keyof typeof controlSizes, '4'>
