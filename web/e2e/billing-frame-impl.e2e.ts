// #822 実装者の通し試験：レセコンの受付（L1）の一覧の列が、長い値・状態の文のどれでも隣の列に重ならない（PR #1076 の M1 と同じ形を防ぐ。HZ-001・HZ-108）。
// 一覧の応答だけをブラウザの中で差し替え、書き込みはしない。架空のデータだけを使う。
import type { Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { loginByScreen } from './support/devApp.ts'
import { cellsOverflowing } from './support/cells.ts'
import { resizeAndSettle } from './support/layout.ts'

const today = () => new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Tokyo' }).format(new Date())
const longName = '試験　長い名前の太郎左衛門之助輔'
const longKana = 'シケン　ナガイナマエノタロウザエモンノスケ'

function row(i: number, over: Record<string, unknown> = {}, patient: Record<string, unknown> | null = {}): Record<string, unknown> {
  return {
    externalVisitRef: `ref-822i-${i}`,
    externalPatientNumber: `RS8220${i}`,
    serviceDate: today(),
    receiptDepartmentCode: '01',
    receiptPhysicianCode: 'D0001',
    visitTime: `09:0${i}`,
    receiptIdentity: { nameKana: longKana, birthDate: '1958-03-14' },
    receiptDepartment: { code: '01', departmentId: 'dep-822', name: '糖尿病内科' },
    receiptPhysician: { code: 'D0001', staffId: 'd-822', displayName: '架空　医師の長い表示名' },
    zeroPatient: patient === null ? null : { patientId: `p-822i-${i}`, patientNumber: String(9_999_990 + i), name: longName, nameKana: longKana, birthDate: '1958-03-14', hasSameKana: true, hasActiveIdentityLink: true, ...patient },
    zeroEncounters: patient === null ? null : [],
    identityMatch: patient === null ? 'not_comparable' : 'match',
    linkedEncounterId: null,
    linkedToOtherPatient: false,
    ...over,
  }
}
const encounter = (over: Record<string, unknown>) => ({ encounterId: 'e-822i', acceptedAt: `${today()}T00:05:00Z`, department: { id: 'dep-822', code: '01', name: '糖尿病内科' }, attendingPhysician: { staffId: 'd-822', displayName: '架空　医師の長い表示名' }, visitKind: 'return', status: 'accepted', linked: false, submitted: false, sameDepartment: true, ...over })
const items = () => [
  row(0),
  row(1, { zeroEncounters: [encounter({})] }),
  row(2, { linkedToOtherPatient: true }),
  row(3, { identityMatch: 'mismatch' }),
  row(4, { identityMatch: 'not_comparable', receiptIdentity: { nameKana: null, birthDate: null } }),
  row(5, {}, null),
  row(6, { receiptDepartment: { code: '01', departmentId: null, name: null }, receiptPhysician: { code: 'D0009', staffId: null, displayName: null } }),
]

async function openList(page: Page): Promise<void> {
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  await page.route('**/api/billing/settings', (route) => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ receiptVisitOwner: 'receipt_system', receiptVisitOwnerRevision: 1 }) }))
  await page.route('**/api/billing/receipt-visits?*', (route) => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ date: today(), items: items() }) }))
  await page.reload()
  await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: 'レセコンの受付' }).click()
  await expect(page.getByRole('row').filter({ hasText: 'RS82200' })).toBeVisible()
}

test('#822 HZ-001・HZ-108：レセコンの受付の一覧は、長い氏名・カナ、印が2つの行、比べられない・合わない・別の患者に結び付いた・対応のない行が並んでも、1366 と 1920 の幅で文字が隣の列に重ならず、横に送れない', async ({ page }) => {
  await page.setViewportSize({ width: 1366, height: 768 })
  await openList(page)
  const rows = page.getByRole('row').filter({ hasText: /RS8220\d/ })
  await expect(rows).toHaveCount(items().length)
  for (const size of [{ width: 1366, height: 768 }, { width: 1920, height: 1080 }]) {
    await resizeAndSettle(page, size)
    expect.soft(await cellsOverflowing(rows), `${size.width}：文字が列からはみ出している`).toEqual([])
    const wide = await page.getByRole('main').getByRole('table').evaluate((t) => {
      let n = t.parentElement
      while (n !== null && !/(auto|scroll)/.test(getComputedStyle(n).overflowX)) n = n.parentElement
      return n === null ? 0 : n.scrollWidth - n.clientWidth
    })
    expect.soft(wide, `${size.width}：一覧が横に送れる`).toBeLessThanOrEqual(1)
  }
})
