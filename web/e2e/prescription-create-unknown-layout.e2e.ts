// #1507（リスクA）：処方を作れたか分からないときの知らせが、押した所から見えること（#1507 の【画面の設計】4節の表の5行目。UI-6-9、HZ-104）。開発担当が書いた。
// 写す元の一覧を下まで送った状態から押す。面の中で最も高くなる値：前からある下書きが2行、写す元の薬の名前がマスタの上限（200文字。知らせでは省く）か、省かれない最も長いもの。
// 画面の試験（jsdom）では測れない、送った後に文の全部とボタンが同時に見えるかを、本物のブラウザで見る。架空の患者だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e prescription-create-unknown-layout
import type { Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { snap } from './support/album.ts'
import { loginByScreen } from './support/devApp.ts'
import { apiOk, openExam, own, prepareLongPatient, sameDay, startExamination, type Json, type Visit } from './support/nutrition.ts'
import { lines, logout, prescribe } from './support/prescriptionSlips.ts'
import { expectSeen, unseen } from './support/visible.ts'

const pane = (page: Page) => page.getByRole('tabpanel', { name: /^処方/ })
const copyButtons = (page: Page) => pane(page).getByRole('button', { name: 'この処方を写す' })
const openDrafts = (page: Page) => pane(page).getByRole('button', { name: '内容を確かめて確定する' })
const check = (page: Page) => pane(page).getByRole('button', { name: '作れたか確かめる' })
/** マスタの上限（200文字）。知らせでは省かれる。 */
const LONG_DRUG = `架空の${'長い名前の'.repeat(38)}薬錠 250mg`.slice(0, 200)
/** 知らせに名前がそのまま出る、いちばん長い幅（「 ほか1剤」を足して correctionText.ts の上限22の手前）。 */
const SHOWN_DRUG = `架空の${'長'.repeat(14)}`

/** 準備：確定した処方が3件と、2行の下書きが1件ある、診察中の受付を医師で開く。写す元の一覧の薬の名前だけを、上限の長さに差し替える。 */
async function prepare(page: Page, drugName: string): Promise<Visit> {
  await page.goto('/')
  await sameDay(page, 240000)
  await loginByScreen(page, 'dev-clerk')
  const v = await prepareLongPatient(page)
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  await startExamination(page, v)
  const rows = await lines(page, '1', 2)
  for (let i = 0; i < 3; i++) await prescribe(page, { ...v, birthDate: '1958-03-14' }, 2)
  const made = await apiOk(page, 'POST', `/api/encounters/${v.encounterId}/prescriptions`, { requestId: crypto.randomUUID(), patientId: v.patientId })
  await apiOk(page, 'PUT', `/api/prescriptions/${String(made.prescriptionId)}/draft`, { ...own(v), versionNumber: 1, attemptNumber: 1, expectedRevision: made.revision, dispensing: 'outside', lines: rows })
  await page.route(`**/api/encounters/${v.encounterId}/prescription-sources`, async (route) => {
    const response = await route.fetch()
    const json = (await response.json()) as { items: { lines: Json[] }[] }
    for (const i of json.items) i.lines[0].drugName = drugName
    await route.fulfill({ response, json })
  })
  return v
}

for (const [height, name, drugName, shown] of [
  [660, '薬の名前200文字', LONG_DRUG, '受診の処方を写す操作'],
  [768, '薬の名前200文字', LONG_DRUG, '受診の処方を写す操作'],
  [660, '省かれない最も長い薬の名前', SHOWN_DRUG, `受診の、${SHOWN_DRUG} ほか1剤を写す操作`],
] as const)
  test(`#1507・HZ-104・UI-6-9：処方を写した応答が届かないとき、写す元の一覧を下まで送った所から押しても、知らせの全文と［作れたか確かめる］が同時に見え、フォーカスがそこにある。確かめると、新しい下書きの見出しが見え、フォーカスがそこにある（768 では「開きました」も一緒に見える）（1366×${height}。前からある下書き2行、${name}）`, async ({ page }) => {
    await page.setViewportSize({ width: 1366, height })
    const v = await prepare(page, drugName)
    await openExam(page, v)
    await expect(openDrafts(page)).toHaveCount(1)
    await pane(page).getByRole('button', { name: '前回の処方を写す' }).click()
    await expect(copyButtons(page)).toHaveCount(3)
    let first = true
    await page.route(`**/api/encounters/${v.encounterId}/prescriptions`, (route) => {
      if (route.request().method() !== 'POST' || !first) return route.fallback()
      first = false
      return route.abort('connectionreset')
    })
    await copyButtons(page).last().scrollIntoViewIfNeeded()
    await copyButtons(page).last().click()

    const notice = pane(page).getByRole('status').filter({ has: page.getByRole('button', { name: '作れたか確かめる' }) })
    await expect(notice).toBeVisible()
    await expect(notice).toContainText(shown)
    await expect(async () => {
      expect(await unseen(notice, /処方を作れたか確かめられませんでした。（.*写す操作）.*ほかの処方を作る・写す操作は押せません。/)).toBeNull()
    }).toPass({ timeout: 10_000 })
    await expectSeen([['［作れたか確かめる］', check(page)]])
    expect(await notice.evaluate((el) => document.activeElement !== null && document.activeElement !== document.body && document.activeElement.contains(el))).toBe(true)
    await snap(page, `rx-create-unknown-${height}${drugName === SHOWN_DRUG ? '-name' : ''}`)

    await check(page).click()
    await expect(openDrafts(page)).toHaveCount(2)
    const opened = pane(page).getByText(/の受診の処方を写した下書きを開きました。/)
    await expect(opened).toBeVisible()
    await expect(pane(page).getByText('処方を作れたか確かめられませんでした')).toHaveCount(0)
    // 番号は並び順で変わるので、前からある下書き（写しでない）との違いで指す
    const head = pane(page).getByRole('heading', { name: /下書き.*写し（元：/ })
    await expect(head).toBeFocused()
    await expectSeen([['新しい下書きの見出し', head]])
    if (height === 768) await expectSeen([['「開きました」', opened]])
    await snap(page, `rx-create-opened-${height}${drugName === SHOWN_DRUG ? '-name' : ''}`)
  })
