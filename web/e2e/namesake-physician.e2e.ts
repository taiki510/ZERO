// #1451（受付の担当医の候補で、同じ氏名の医師を利用者ID で見分ける。リスクA）の実装前の受入テスト（通し試験）。
// 画面の試験（jsdom。src/reception/namesakePhysician.acceptance.test.tsx）では測れない、「選んだ後に、どちらを選んだかが切れずに読める」ことだけを本物のブラウザで確かめる。
// 選択の欄は幅を超えた文字を黙って切る。利用者ID は氏名の後ろに来ると真っ先に切れ、2人の表示が同じになる（HZ-805）。
// 患者と担当医の候補の応答だけをブラウザの中で差し替え、サーバーには書かない（同じ氏名の医師を開発用の DB に足すと、ほかの通し試験の候補が変わるため）。
// 確かめていないこと：開いた候補の並び（ブラウザの外の部品で描かれ、撮影・測定ができない）。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e --grep 1451
import type { Locator, Page, Route } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { loginByScreen } from './support/devApp.ts'
import { hiddenBecause } from './support/visible.ts'

type Json = Record<string, unknown>
type Physician = { staffId: string; displayName: string; userId: string }

const TODAY = '2026-12-15'
const staff = { staffId: 's-1451', displayName: '試験 事務' }
const patient = { patientId: 'p1451-1', patientNumber: '145101', name: '試験　患者一', nameKana: 'シケン　カンジャイチ', birthDate: '1951-02-11', age: 75, sex: 'male', hasSameKana: false, hasActiveIdentityLink: false }

/** 利用者ID は使える最も長い64文字で、2人の違いは最後の1文字だけ。氏名も最も長い40文字（staff-administration.md 20.5）。 */
const longId = (last: string) => `${'test-physician-with-a-long-user-id-'.repeat(2).slice(0, 63)}${last}`
const cases: { name: string; pair: [Physician, Physician] }[] = [
  {
    name: 'ふつうの長さ（氏名5字・利用者ID 16文字ほど）',
    pair: [
      { staffId: 'd-old', displayName: '試験 一郎', userId: 'test-ichiro-2019' },
      { staffId: 'd-new', displayName: '試験 一郎', userId: 'test-ichiro-2026' },
    ],
  },
  {
    name: '最も長い氏名（40字）と利用者ID（64文字。違いは最後の1文字だけ）',
    pair: [
      { staffId: 'd-old', displayName: '試験の長い名字と長い名前の医師'.repeat(3).slice(0, 40), userId: longId('1') },
      { staffId: 'd-new', displayName: '試験の長い名字と長い名前の医師'.repeat(3).slice(0, 40), userId: longId('2') },
    ],
  },
]

const reply = (route: Route, body: Json, status = 200) => route.fulfill({ status, contentType: 'application/json', body: JSON.stringify(body) })

async function serve(page: Page, physicians: readonly Physician[]): Promise<void> {
  await page.route('**/api/reception/options', (route) => reply(route, { departments: [{ id: 'dep-1', code: '01', name: '内科' }], physicians }))
  await page.route('**/api/patients/**', (route) => {
    const { pathname } = new URL(route.request().url())
    if (pathname === '/api/patients/search') return reply(route, { results: [patient], truncated: false })
    if (pathname === `/api/patients/${patient.patientId}`)
      return reply(route, {
        ...patient,
        demographicsVersion: { versionId: 'v-1', version: 1, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: staff },
        postalCode: null,
        address: null,
        phone: null,
        registeredAt: '2026-12-01T00:00:00Z',
        registeredBy: staff,
        identityLinks: [],
        pendingCorrectionReview: false,
        versions: [],
        identityLinkHistory: [],
      })
    if (pathname === `/api/patients/${patient.patientId}/appointments`) return reply(route, { serverToday: TODAY, items: [] })
    if (pathname === `/api/patients/${patient.patientId}/encounters/today`) return reply(route, { patientId: patient.patientId, serviceDate: TODAY, items: [] })
    if (pathname.startsWith(`/api/patients/${patient.patientId}/`)) return reply(route, {}, 404)
    return route.fallback()
  })
}

/** 閉じた選択の欄に、選んだ候補の文字が切れずに入っているか。入っていれば null。 */
const cutInSelect = (select: Locator, userId: string) =>
  select.evaluate((el, id) => {
    const s = el as HTMLSelectElement
    const text = (s.selectedOptions[0]?.textContent ?? '').trim()
    if (!text.includes(id)) return `欄に利用者ID がない（「${text}」）`
    const style = getComputedStyle(s)
    const context = document.createElement('canvas').getContext('2d') as CanvasRenderingContext2D
    context.font = `${style.fontStyle} ${style.fontWeight} ${style.fontSize} ${style.fontFamily}`
    // 右端の開くしるし（appearance が none でなければブラウザが描く）の分を引く
    const arrow = style.appearance === 'none' ? 0 : 16
    const room = s.clientWidth - parseFloat(style.paddingLeft) - parseFloat(style.paddingRight) - arrow
    const width = context.measureText(text).width
    return width <= room ? null : `欄の幅 ${Math.round(room)}px に対して文字が ${Math.round(width)}px`
  }, userId)

/** 選んだ人の利用者ID の全部が、選択の欄か、段の中のほかの文字（候補の要素を除く）で読めるか。読めれば null。 */
async function unreadable(panel: Locator, select: Locator, userId: string): Promise<string | null> {
  const cut = (await cutInSelect(select, userId)) ?? (await hiddenBecause(select))
  if (cut === null) return null
  const texts = panel.locator(`xpath=.//*[not(self::option)][text()[contains(., "${userId}")]]`)
  const reasons = await Promise.all((await texts.all()).map(hiddenBecause))
  return reasons.includes(null) ? null : `${cut}。欄の外の文字：${reasons.length === 0 ? 'なし' : reasons.join('、')}`
}

for (const { name, pair } of cases) {
  test(`#1451・HZ-805（受付を作る段の、選んだ後の表示だけ。1366×768 と 1366×660）：${name}の同じ氏名の医師2人のどちらを選んでも、選んだ人の利用者ID の全部が切れずに読め、もう1人のものは欄の外に出ない。欄は段からはみ出さない`, async ({ page }) => {
    await page.setViewportSize({ width: 1366, height: 768 })
    await serve(page, pair)
    await page.goto('/')
    await loginByScreen(page, 'dev-clerk')
    await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: /患者を探す/ }).click()
    await page.getByLabel('患者ID', { exact: true }).fill(patient.patientNumber)
    await page.keyboard.press('Enter')
    await page.getByRole('row', { name: /0145101/ }).press('Enter')
    await page.getByRole('button', { name: '受付する', exact: true }).click()
    const panel = page.getByRole('region', { name: /^受付を作る/ })
    const select = panel.getByLabel('担当医*')

    for (const height of [768, 660]) {
      await page.setViewportSize({ width: 1366, height })
      for (const [self, twin] of [pair, [pair[1], pair[0]]] as [Physician, Physician][]) {
        const where = `1366×${height}、${self.staffId} を選んだ後`
        await select.selectOption(self.staffId)
        await select.scrollIntoViewIfNeeded()
        await expect.poll(() => unreadable(panel, select, self.userId), { message: `${where}に、利用者ID の全部を読めない` }).toBeNull()
        await expect(panel.locator(`xpath=.//*[not(self::option)][text()[contains(., "${twin.userId}")]]`), `${where}に、もう1人の利用者ID が選んだ人のもののように出ている`).toHaveCount(0)
        const over = await select.evaluate((el) => Math.round(el.getBoundingClientRect().right - (el.closest('section') as HTMLElement).getBoundingClientRect().right))
        expect(over, `${where}に、担当医の欄が受付の段の右へはみ出している`).toBeLessThanOrEqual(0)
      }
    }
  })
}
