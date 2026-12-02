// 通し試験の共通の土台（#165）。どの試験でも、開ける先を手元で起動したアプリだけに限る（自動で効く）。
// 試験は @playwright/test ではなく、ここの test を使う。
import { test as base } from '@playwright/test'
import { restrictToApp } from './devApp.ts'

export { expect } from '@playwright/test'

export const test = base.extend<{ restrictedToApp: void }>({
  restrictedToApp: [
    async ({ context }, use) => {
      await restrictToApp(context)
      await use()
    },
    { auto: true },
  ],
})
