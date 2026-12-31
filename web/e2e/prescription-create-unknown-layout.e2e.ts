// #1507（リスクA）：処方を作れたか分からないときの知らせと、開いた下書きの知らせ・注意が、押した所から見えること（#1507 の【画面の設計】4節の表の5行目と、PR #1529 の画面の確認。UI-6-9、HZ-104・HZ-140）。開発担当が書いた。
// 下書きの並び（サーバーは処方のIDの順で返すので、新しい下書きが何番目かは毎回変わる）は、応答で決めて、先頭と最後の両方を見る。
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

type Place = '先頭' | '最後'
/** 途中で変える、サーバーの答え。sourceGone は、最後に写した処方が写す元の一覧からなくなったこと。listFails は、処方の一覧が次の1回だけ読めないこと（true は通信の失敗、500 はサーバーの失敗）。posts は、作る要求への答え（先頭から順に使う。尽きたら本物のサーバーへ送る）。 */
type Answers = { sourceGone: boolean; listFails: boolean | 500; posts: ('届かない' | '権限なし')[] }

/**
 * 準備：確定した処方が3件と、2行の下書き（写しでない）が others 件ある、診察中の受付を医師で開く。
 * 差し替えるのは、写す元の一覧の薬の名前（上限の長さにする）、一覧の下書きの並び（写した下書きを place に置く）、Answers に書いたもの。
 */
async function prepare(page: Page, drugName: string, others: number, place: Place): Promise<{ v: Visit; answers: Answers }> {
  const answers: Answers = { sourceGone: false, listFails: false, posts: [] }
  await page.goto('/')
  await sameDay(page, 240000)
  await loginByScreen(page, 'dev-clerk')
  const v = await prepareLongPatient(page)
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  await startExamination(page, v)
  const rows = await lines(page, '1', 2)
  for (let i = 0; i < 3; i++) await prescribe(page, { ...v, birthDate: '1958-03-14' }, 2)
  for (let i = 0; i < others; i++) {
    const made = await apiOk(page, 'POST', `/api/encounters/${v.encounterId}/prescriptions`, { requestId: crypto.randomUUID(), patientId: v.patientId })
    await apiOk(page, 'PUT', `/api/prescriptions/${String(made.prescriptionId)}/draft`, { ...own(v), versionNumber: 1, attemptNumber: 1, expectedRevision: made.revision, dispensing: 'outside', lines: rows })
  }
  await page.route(`**/api/encounters/${v.encounterId}/prescription-sources`, async (route) => {
    const response = await route.fetch()
    const json = (await response.json()) as { items: { lines: Json[] }[] }
    for (const i of json.items) i.lines[0].drugName = drugName
    if (answers.sourceGone) json.items.pop()
    await route.fulfill({ response, json })
  })
  await page.route(`**/api/encounters/${v.encounterId}/prescriptions`, async (route) => {
    if (route.request().method() === 'POST') {
      const next = answers.posts.shift()
      if (next === '届かない') return route.abort('connectionreset')
      if (next === '権限なし') return route.fulfill({ status: 403, json: { type: 'urn:zero:problem:forbidden', title: 'x', status: 403 } })
      return route.fallback()
    }
    if (answers.listFails !== false) {
      const { listFails } = answers
      answers.listFails = false
      return listFails === 500 ? route.fulfill({ status: 500, json: { title: 'x', status: 500 } }) : route.abort('connectionreset')
    }
    const response = await route.fetch()
    const json = (await response.json()) as { myDrafts: { copiedFrom: Json | null }[] }
    const copied = json.myDrafts.filter((d) => d.copiedFrom !== null)
    const rest = json.myDrafts.filter((d) => d.copiedFrom === null)
    json.myDrafts = place === '先頭' ? [...copied, ...rest] : [...rest, ...copied]
    await route.fulfill({ response, json })
  })
  await openExam(page, v)
  await expect(openDrafts(page)).toHaveCount(others)
  await pane(page).getByRole('button', { name: '前回の処方を写す' }).click()
  await expect(copyButtons(page)).toHaveCount(3)
  await copyButtons(page).last().scrollIntoViewIfNeeded()
  return { v, answers }
}

const unknownNotice = (page: Page) => pane(page).getByRole('status').filter({ has: page.getByRole('button', { name: '作れたか確かめる' }) })
/** 知らせの文の全部（薬の名前のところから、足した文まで）と［作れたか確かめる］が、一緒に見えている。 */
async function expectUnknownSeen(page: Page, text: RegExp) {
  await expect(unknownNotice(page)).toBeVisible()
  await expect(async () => {
    expect(await unseen(unknownNotice(page), text)).toBeNull()
  }).toPass({ timeout: 10_000 })
  await expectSeen([['［作れたか確かめる］', check(page)]])
}
const focusIn = (page: Page) => unknownNotice(page).evaluate((el) => document.activeElement !== null && document.activeElement !== document.body && (document.activeElement.contains(el) || el.contains(document.activeElement)))
/** 写した下書きの見出し。番号は並び順で変わるので、前からある下書き（写しでない）との違いで指す。 */
const COPIED = /下書き.*写し（元：/
const copiedHead = (page: Page) => pane(page).getByRole('heading', { name: COPIED })
const WHOLE = /処方を作れたか確かめられませんでした。（.*写す操作）.*ほかの処方を作る・写す操作は押せません。/
const GONE = '写した元の処方は、写す元の一覧に今はありません（訂正・取消された可能性があります）。薬と量を確かめてください。'

for (const [height, name, drugName, shown, place] of [
  [660, '薬の名前200文字', LONG_DRUG, '受診の処方を写す操作', '最後'],
  [768, '薬の名前200文字', LONG_DRUG, '受診の処方を写す操作', '最後'],
  [768, '省かれない最も長い薬の名前', SHOWN_DRUG, `受診の、${SHOWN_DRUG} ほか1剤を写す操作`, '先頭'],
  [660, '省かれない最も長い薬の名前', SHOWN_DRUG, `受診の、${SHOWN_DRUG} ほか1剤を写す操作`, '先頭'],
] as const)
  test(`#1507・HZ-104・UI-6-9・UI-6-2：処方を写した応答が届かないとき、写す元の一覧を下まで送った所から押しても、知らせの全文と［作れたか確かめる］が同時に見え、フォーカスがそこにある。確かめ直しが 403 で文が増えても同じ。作れたら、新しい下書きの見出しと「開きました」が見え、フォーカスが見出しにある（1366×${height}。前からある下書き2行、${name}、新しい下書きは並びの${place}）`, async ({ page }) => {
    await page.setViewportSize({ width: 1366, height })
    const { answers } = await prepare(page, drugName, 1, place)
    answers.posts.push('届かない', '権限なし')
    await copyButtons(page).last().click()
    await expect(unknownNotice(page)).toContainText(shown)
    await expectUnknownSeen(page, WHOLE)
    expect(await focusIn(page)).toBe(true)
    const kind = `${height}${drugName === SHOWN_DRUG ? '-name' : ''}`
    await snap(page, `rx-create-unknown-${kind}`)

    await check(page).click()
    await expect(unknownNotice(page)).toContainText('処方を書く権限がありません。')
    await expectUnknownSeen(page, /処方を作れたか確かめられませんでした。（.*受診の処方を写す操作）.*押せません。処方を書く権限がありません。/)
    expect(await focusIn(page)).toBe(true)
    await snap(page, `rx-create-forbidden-${kind}`)

    await check(page).click()
    await expect(openDrafts(page)).toHaveCount(2)
    const opened = pane(page).getByText(/の受診の処方を写した下書きを開きました。/)
    await expect(opened).toBeVisible()
    await expect(pane(page).getByText('処方を作れたか確かめられませんでした')).toHaveCount(0)
    await expect(copiedHead(page)).toBeFocused()
    await expectSeen([['新しい下書きの見出し', copiedHead(page)], ['「開きました」', opened]])
    await snap(page, `rx-create-opened-${kind}`)
  })

test('#1507・UI-6-9：処方を写した応答も、続く一覧の読み直しも届かないとき、「処方を読み込めませんでした」が上に入っても、知らせの全文と［作れたか確かめる］が見え、フォーカスがそこにある（1366×768）', async ({ page }) => {
  await page.setViewportSize({ width: 1366, height: 768 })
  const { answers } = await prepare(page, LONG_DRUG, 1, '最後')
  answers.posts.push('届かない')
  answers.listFails = true
  await copyButtons(page).last().click()
  await expect(pane(page).getByText('処方を読み込めませんでした。通信を確かめて、もう一度試してください。')).toHaveCount(1)
  await expectUnknownSeen(page, WHOLE)
  expect(await focusIn(page)).toBe(true)
  await snap(page, 'rx-create-unknown-list-failed')
})

const UNREAD = 'この受付の処方を読み込めませんでした。確定した処方も下書きも、今は見えていません。処方は作れています。［読み直す］を押すと、一覧に出ます。'
for (const [height, fails, how] of [
  [660, true, '通信の失敗'],
  [768, true, '通信の失敗'],
  [660, 500, 'サーバーの 500'],
  [768, 500, 'サーバーの 500'],
] as const)
  test(`#1507・#821・HZ-104・UI-6-2・UI-7-6：処方は作れた（201）が、続く一覧の読み直しだけが読めないとき（${how}）、「この受付の処方を読み込めませんでした。…処方は作れています」の全文と、名指しした［読み直す］が同時に見える。［読み直す］は1つだけで、また届かなくても見えたまま。読めたら、書きかけの下書きがほかに2件あっても、作れた下書きの見出しと「開きました」が見え、フォーカスが見出しにある（1366×${height}）`, async ({ page }) => {
    await page.setViewportSize({ width: 1366, height })
    const { answers } = await prepare(page, LONG_DRUG, 2, '最後')
    const made = pane(page).locator('[data-rx-create-made]')
    const reread = made.getByRole('button', { name: '読み直す', exact: true })
    const expectMadeSeen = async () => {
      await expect(pane(page).getByText('処方を読み込めませんでした。通信を確かめて、もう一度試してください。')).toHaveCount(fails === true ? 1 : 0)
      await expect(async () => {
        expect(await unseen(made, UNREAD)).toBeNull()
      }).toPass({ timeout: 10_000 })
      await expectSeen([['［読み直す］', reread]])
      await expect(pane(page).getByRole('button', { name: '読み直す', exact: true })).toHaveCount(1)
    }
    answers.listFails = fails
    await copyButtons(page).last().click()
    await expectMadeSeen()
    expect(await made.evaluate((el) => document.activeElement !== document.body && document.activeElement?.contains(el) === true)).toBe(true)
    await snap(page, `rx-create-made-unread-${height}${fails === 500 ? '-500' : ''}`)

    answers.listFails = fails
    await reread.click()
    await expect(reread).toBeVisible()
    await expectMadeSeen()
    await expect(reread).toBeFocused()

    await reread.click()
    await expect(openDrafts(page)).toHaveCount(3)
    await expect(made).toHaveCount(0)
    await expect(copiedHead(page)).toBeFocused()
    const opened = pane(page).getByText(/の受診の処方を写した下書きを開きました。/)
    await expectSeen([['新しい下書きの見出し', copiedHead(page)], ['「開きました」', opened]])
    await snap(page, `rx-create-made-opened-${height}${fails === 500 ? '-500' : ''}`)
  })

for (const height of [660, 768])
  test(`#1507・HZ-140・HZ-104・UI-6-9：開いた下書きの写した元が今の一覧にないとき、書きかけの下書きがほかに2件あって新しい下書きが最後に並んでも、注意の全文が見え、フォーカスは下書きの見出しにある。確定の窓を開いて閉じても、保存しても、注意はそのカードに残る（1366×${height}）`, async ({ page }) => {
    await page.setViewportSize({ width: 1366, height })
    const { answers } = await prepare(page, LONG_DRUG, 2, '最後')
    answers.posts.push('届かない')
    await copyButtons(page).last().click()
    await expectUnknownSeen(page, WHOLE)
    answers.sourceGone = true
    await check(page).click()
    await expect(openDrafts(page)).toHaveCount(3)
    await expect(copiedHead(page)).toBeFocused()
    const card = pane(page).getByRole('article').filter({ has: page.getByRole('heading', { name: COPIED }) })
    const warning = card.getByText(GONE)
    await expect(warning).toHaveCount(1)
    await expect(async () => {
      expect(await unseen(card, GONE)).toBeNull()
    }).toPass({ timeout: 10_000 })
    await expect(copiedHead(page)).toBeFocused()
    await snap(page, `rx-create-source-gone-${height}`)

    await card.getByRole('button', { name: '内容を確かめて確定する' }).click()
    const dialog = page.getByRole('dialog', { name: '処方を確定する' })
    await dialog.getByRole('button', { name: 'やめる' }).click()
    await expect(dialog).toHaveCount(0)
    await expect(warning).toBeVisible()
    await card.getByRole('textbox', { name: '日数' }).first().fill('14')
    await card.getByRole('button', { name: '下書きを保存する' }).click()
    await expect(card.getByText(/保存しました/)).toHaveCount(1)
    await expect(warning).toBeVisible()
    await expect(pane(page).getByText(GONE)).toHaveCount(1)
  })

