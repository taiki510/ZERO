// #531（画面MS：測定の項目の設定。管理者。リスクA。REQ-106 の1・3）の通し試験。実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。
// 設計は docs/specs/preinterview.md 15.8・15.9。確かめの表のうち「通し試験」の項目と、本物のサーバーでしか分からないこと：
//   - V-MS-1・V-MS-2：1366×660 と 1366×768 で、手で送らずに見えるもの（行の数と長さをそろえるため、項目の一覧の応答だけを決まった中身にする）
//   - V-MS-3：範囲を入れると予診の入力と訂正で確かめが出て、消すと出ない。記録した予診は変わらない
//   - 範囲のある項目を、範囲を残したまま「使わない」にできる（読みの範囲は文字、書く範囲は数。文字のまま送ると本物のサーバーは 400。PR #1279 の動作確認の既存の問題）
//   - V-MS-6 の一部：足す応答が届かず送り直しても、サーバーの項目は1つ
// ほかの状態・職種は画面の試験（web/src/records/measurementItemSettings.acceptance.test.tsx）と API の試験（Issue531MeasurementItemSettingsTests）。
// 項目は医療機関で1つの設定なので、試験ごとに違う名前で足し、終わりに「使わない」にする（ほかの通し試験の予診の欄に出さない）。患者・項目・範囲はすべて架空。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e measurement-items
import type { Browser, Locator, Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { apiOk, button, expectText, main, nav, prepareVisit, rowOf, sameDay, staffPage, suffix, uniqueKana, type Json, type Staff, type Visit } from './support/nutrition.ts'
import { hiddenBecause, unseen } from './support/visible.ts'

const heading = '測定の項目の設定'
const heights = [660, 768] as const
type Item = { itemId: string; code: string; standardKind: string | null; name: string; unit: string; decimalPlaces: number; rangeLow: string | null; rangeHigh: string | null; displayOrder: number; active: boolean; revision: number }

// ---- 準備（API） ----

const listed = async (who: Page) => (await apiOk(who, 'GET', '/api/measurement-items?includeInactive=true')).items as Item[]
async function itemOf(admin: Page, name: string): Promise<Item> {
  const found = (await listed(admin)).filter((i) => i.name === name)
  expect(found, `「${name}」の項目の数`).toHaveLength(1)
  return found[0]!
}
/** 医療機関の項目（cm・小数1桁）を足す。 */
const addByApi = (admin: Page, name: string) =>
  apiOk(admin, 'POST', '/api/admin/measurement-items', { requestId: crypto.randomUUID(), code: `item_${crypto.randomUUID().replaceAll('-', '')}`, name, unit: 'cm', decimalPlaces: 1, displayOrder: 9000 })
/** 使った項目を「使わない」にする（試験の終わりに）。範囲も消す。 */
async function retire(admin: Page, name: string): Promise<void> {
  for (const i of (await listed(admin)).filter((x) => x.name === name && x.active))
    await apiOk(admin, 'PUT', `/api/admin/measurement-items/${i.itemId}`, { name: i.name, displayOrder: i.displayOrder, active: false, rangeLow: null, rangeHigh: null, expectedRevision: i.revision })
}
/** 使い終わったら必ず閉じる、職員ごとのブラウザの枠。 */
async function withStaff(browser: Browser, run: (open: (user: 'dev-admin' | 'dev-clerk' | 'dev-nurse') => Promise<Page>) => Promise<void>): Promise<void> {
  const opened: Staff[] = []
  try {
    await run(async (user) => {
      const staff = await staffPage(browser, user)
      opened.push(staff)
      return staff.page
    })
  } finally {
    for (const s of opened) await s.close()
  }
}

// ---- 画面の操作 ----

async function openSettings(admin: Page): Promise<void> {
  await button(nav(admin), heading).click()
  await expect(admin.getByRole('heading', { level: 1, name: heading })).toBeVisible()
  await expect(table(admin)).toBeVisible()
}
const table = (admin: Page) => admin.getByRole('region', { name: '測定の項目', exact: true }).getByRole('table')
const row = (admin: Page, name: string) => table(admin).getByRole('row').filter({ hasText: name }).filter({ has: admin.getByRole('button', { name: '変える', exact: true }) })
const editing = (admin: Page) => admin.getByRole('group', { name: /を変える$/ })
const box = (where: Locator, name: string) => where.getByRole('textbox', { name: new RegExp(`^${name}`) })
const list = (where: Locator, name: string) => where.getByRole('combobox', { name: new RegExp(`^${name}`) })
async function edit(admin: Page, name: string): Promise<Locator> {
  await button(row(admin, name), '変える').click()
  await expect(editing(admin)).toBeVisible()
  return editing(admin)
}
async function save(admin: Page, name: string): Promise<void> {
  await button(editing(admin), '保存する').click()
  await expectText(admin, `「${name}」を保存しました`)
  await expect(editing(admin)).toHaveCount(0)
}

async function openP(nurse: Page, v: Visit): Promise<Locator> {
  await button(nav(nurse), '受付一覧').click()
  await rowOf(nurse, v).click()
  await button(nurse.getByRole('region', { name: '選んだ行の操作' }), '予診を開く').click()
  await expect(nurse.getByRole('heading', { name: new RegExp(`^予診\\s*対象：患者ID\\s*${v.number}`) })).toBeVisible()
  const form = nurse.getByRole('form', { name: '予診を記録する' })
  await expect(form).toBeVisible()
  return form
}
/** ［予診を記録する］を押し、サーバーの答えの状態を返す。 */
async function record(nurse: Page, form: Locator, v: Visit): Promise<number> {
  const answered = nurse.waitForResponse((r) => r.request().method() === 'POST' && new URL(r.url()).pathname === `/api/encounters/${v.encounterId}/preinterviews`)
  await button(form, '予診を記録する').click()
  return (await answered).status()
}
const recorded = async (nurse: Page, v: Visit) => (await apiOk(nurse, 'GET', `/api/encounters/${v.encounterId}/preinterviews?patientId=${v.patientId}`)).preinterviews as (Json & { preinterviewId: string; measurements: { itemName: string; value: string }[] })[]
/** その予診の訂正の窓で、項目に値を入れて欄を離れる。 */
async function typeInCorrection(nurse: Page, preinterviewId: string, item: string, value: string): Promise<Locator> {
  await button(main(nurse).locator(`[data-preinterview-id="${preinterviewId}"]`), '訂正する').click()
  const dialog = nurse.getByRole('dialog', { name: '予診を訂正する' })
  const field = dialog.getByRole('row').filter({ has: nurse.getByRole('rowheader', { name: item, exact: true }) }).getByRole('textbox')
  await field.fill(value)
  await field.press('Tab')
  await expect(field).toHaveValue(value)
  return dialog
}

// ---- 見え方（V-MS-1・V-MS-2） ----

const long = '架空の医療機関が足した左の太ももの周囲の長さを立って測ったときの測定の項目の名前' // 40文字
const base = (n: number, name: string, unit: string, decimalPlaces: number, rangeLow: string, rangeHigh: string, standardKind: string | null): Item => ({
  itemId: `00000000-0000-4000-8000-0000000000${String(n).padStart(2, '0')}`, code: standardKind ?? `item_${n}`, standardKind, name, unit, decimalPlaces, rangeLow, rangeHigh, displayOrder: n * 10, active: true, revision: 1,
})
/** 標準の7つ（範囲は架空。最後は画面に出る範囲。小数の「.0」を出すかは決めない）。 */
const standards: [Item, RegExp][] = [
  [base(1, '血圧（上）', 'mm[Hg]', 0, '50', '280', 'systolic_bp'), /50〜280mmHg/],
  [base(2, '血圧（下）', 'mm[Hg]', 0, '20', '180', 'diastolic_bp'), /20〜180mmHg/],
  [base(3, '脈拍', '/min', 0, '30', '200', 'pulse_rate'), /30〜200回\/分/],
  [base(4, '体温', 'Cel', 1, '30.0', '45.0', 'body_temperature'), /30(\.0)?〜45(\.0)?℃/],
  [base(5, '身長', 'cm', 1, '50.0', '250.0', 'body_height'), /50(\.0)?〜250(\.0)?cm/],
  [base(6, '体重', 'kg', 1, '10.0', '300.0', 'body_weight'), /10(\.0)?〜300(\.0)?kg/],
  [base(7, 'SpO2', '%', 0, '50', '100', 'spo2'), /50〜100%/],
]
const own = ['腹囲', '首の太さ', '握力（右）', '握力（左）', long].map((name, n) => base(8 + n, name, 'cm', 1, '40.0', '200.0', null))
const serveList = (admin: Page) => admin.route('**/api/measurement-items?*', (route) => route.fulfill({ json: { items: [...standards.map(([i]) => i), ...own] } }))

test('V-MS-1（1366×660 と 1366×768。標準の7つと医療機関の項目5つ）：開いた直後に、見出し・列の見出し・標準の7つの名前・範囲・状態・［変える］の全部が見える', async ({ browser }) => {
  test.setTimeout(120_000)
  expect([...long]).toHaveLength(40)
  await withStaff(browser, async (open) => {
    const admin = await open('dev-admin')
    await serveList(admin)
    for (const height of heights) {
      const at = `1366×${height}：`
      await admin.setViewportSize({ width: 1366, height })
      await admin.reload()
      await openSettings(admin)
      await expect(row(admin, long)).toHaveCount(1)
      expect.soft(await hiddenBecause(admin.getByRole('heading', { level: 1, name: heading })), `${at}見出しの全部が見えない`).toBeNull()
      const head = table(admin).getByRole('row').filter({ hasText: '並び順' }).first()
      for (const t of ['並び順', '名前', '単位', '小数の桁', '範囲', '状態']) expect.soft(await unseen(head, t), `${at}列の見出し「${t}」の全部が見えない`).toBeNull()
      for (const [item, range] of standards) {
        const line = row(admin, item.name)
        await expect(line, `${at}「${item.name}」の行`).toHaveCount(1)
        for (const t of [item.name, range, '使う']) expect.soft(await unseen(line, t), `${at}「${item.name}」の行の「${String(t)}」の全部が見えない`).toBeNull()
        expect.soft(await hiddenBecause(button(line, '変える')), `${at}「${item.name}」の［変える］の全部が見えない`).toBeNull()
      }
    }
  })
})

test('V-MS-2・HZ-132（1366×660 と 1366×768。最後の行の、名前が40文字の医療機関の項目と、標準の体重。範囲を消して「使わない」にしたところ）：［変える］の欄・知らせの全文・［保存する］［やめる］が、手で送らずに一緒に見える', async ({ browser }) => {
  test.setTimeout(150_000)
  await withStaff(browser, async (open) => {
    const admin = await open('dev-admin')
    await serveList(admin)
    for (const height of heights)
      for (const [name, range] of [[long, /40(\.0)?〜200(\.0)?cm/], ['体重', /10(\.0)?〜300(\.0)?kg/]] as const) {
        const at = `1366×${height}、${name}：`
        await admin.setViewportSize({ width: 1366, height })
        await admin.reload()
        await openSettings(admin)
        const group = await edit(admin, name)
        expect.soft(await hiddenBecause(button(group, '保存する')), `${at}開いた直後に［保存する］の全部が見えない`).toBeNull()
        await box(group, '範囲の下限').fill('')
        await box(group, '範囲の上限').fill('')
        await list(group, '状態').selectOption({ label: '使わない' })
        const off = `これから記録する予診に、「${name}」の欄が出なくなります。`
        const texts: (string | RegExp)[] = [
          new RegExp(`入力の確かめの範囲（${range.source}）を使わないようにします。`), '桁の打ち間違いがあっても、値の確かめを求めなくなります。', off, '記録した値は消えません。「使う」に戻せます。',
          ...(name === '体重' ? ['管理栄養士も「体重」を記録できなくなります。', '標準の項目の名前は変えられません'] : ['名前は変えられません。直すときは、この項目を「使わない」にして、新しい名前の項目を足してください']),
        ]
        await expect.poll(() => unseen(group, off), { message: `${at}知らせが見える位置に出る` }).toBeNull()
        for (const t of texts) expect.soft(await unseen(group, t), `${at}「${String(t)}」の全部が見えない`).toBeNull()
        const parts: [string, Locator][] = [['範囲の下限', box(group, '範囲の下限')], ['範囲の上限', box(group, '範囲の上限')], ['並び順', box(group, '並び順')], ['状態', list(group, '状態')], ['［保存する］', button(group, '保存する')], ['［やめる］', button(group, 'やめる')]]
        for (const [part, target] of parts) expect.soft(await hiddenBecause(target), `${at}${part} の全部が見えない`).toBeNull()
      }
  })
})

// ---- 本物のサーバー（V-MS-3・範囲を残した「使わない」・V-MS-6 の一部） ----

test('V-MS-3・HZ-132：画面で範囲を入れると、予診の入力と訂正で確かめが出て、確かめるまで記録されない。画面で範囲を消すと出ない。記録した予診は変わらない', async ({ browser, page: clock }) => {
  const name = `架空の周囲${suffix()}`
  await sameDay(clock, 240_000) // ログインの前に待つ（待ちの間に無操作でロックされ 401 になるため。#714）
  await withStaff(browser, async (open) => {
    const admin = await open('dev-admin')
    const clerk = await open('dev-clerk')
    const nurse = await open('dev-nurse')
    const v = await prepareVisit(clerk, '架空 測子', '1960-05-06', uniqueKana())
    await addByApi(admin, name)
    try {
      // 範囲のないうちに1件記録する
      let form = await openP(nurse, v)
      await form.getByLabel(name).fill('8.5')
      expect(await record(nurse, form, v)).toBe(201)
      const first = (await recorded(nurse, v))[0]!
      expect(first.measurements.map((m) => [m.itemName, m.value])).toEqual([[name, '8.5']])

      // 管理者が画面で範囲を入れる
      await openSettings(admin)
      const group = await edit(admin, name)
      await box(group, '範囲の下限').fill('40')
      await box(group, '範囲の上限').fill('200')
      await save(admin, name)
      expect(await itemOf(admin, name)).toMatchObject({ rangeLow: '40.0', rangeHigh: '200.0', active: true, name })

      // 入力：確かめを求め、まだ記録しない
      await nurse.reload()
      form = await openP(nurse, v)
      await form.getByLabel(name).fill('8.4')
      expect(await record(nurse, form, v)).toBe(422)
      await expect(form).toContainText(/入力の確かめ：範囲（40(\.0)?〜200(\.0)?）の外です/)
      await expect(button(form, '値を確かめたので保存する')).toBeVisible()
      expect(await recorded(nurse, v), '範囲の変更で、記録した予診が変わった・増えた').toEqual([first])
      await form.getByLabel(name).fill('')
      // 訂正：同じ範囲で確かめを求める
      let dialog = await typeInCorrection(nurse, first.preinterviewId, name, '8.6')
      await expect(dialog.getByRole('group', { name: `${name}の入力の確かめ` })).toBeVisible()

      // 管理者が画面で範囲を消す
      await box(await edit(admin, name), '範囲の下限').fill('')
      await box(editing(admin), '範囲の上限').fill('')
      await save(admin, name)
      expect(await itemOf(admin, name)).toMatchObject({ rangeLow: null, rangeHigh: null, active: true })

      // 訂正・入力とも、確かめなしで進む
      await nurse.reload()
      form = await openP(nurse, v)
      dialog = await typeInCorrection(nurse, first.preinterviewId, name, '8.6')
      await expect(dialog).toContainText('変更あり') // 入れた値は受け取られている
      await expect(dialog.getByRole('group', { name: `${name}の入力の確かめ` })).toHaveCount(0)
      await nurse.reload()
      form = await openP(nurse, v)
      await form.getByLabel(name).fill('8.4')
      expect(await record(nurse, form, v)).toBe(201)
      const after = await recorded(nurse, v)
      expect(after).toHaveLength(2)
      expect(after.find((p) => p.preinterviewId === first.preinterviewId), '前に記録した予診が変わった').toEqual(first)
    } finally {
      await retire(admin, name)
    }
  })
})

test('範囲のある項目を、範囲を残したまま画面で「使わない」にし、「使う」に戻せる（本物のサーバー）。予診の欄が消えて戻り、範囲と名前は変わらない（HZ-188・HZ-132）', async ({ browser, page: clock }) => {
  const name = `架空の周囲${suffix()}`
  await sameDay(clock, 180_000) // ログインの前に待つ（#714）
  await withStaff(browser, async (open) => {
    const admin = await open('dev-admin')
    const clerk = await open('dev-clerk')
    const nurse = await open('dev-nurse')
    const v = await prepareVisit(clerk, '架空 測子', '1960-05-06', uniqueKana())
    await addByApi(admin, name)
    try {
      const made = await itemOf(admin, name)
      await apiOk(admin, 'PUT', `/api/admin/measurement-items/${made.itemId}`, { name, displayOrder: made.displayOrder, active: true, rangeLow: 40, rangeHigh: 200.5, expectedRevision: made.revision })
      await expect((await openP(nurse, v)).getByLabel(name)).toBeVisible()
      await openSettings(admin)
      for (const [label, active] of [['使わない', false], ['使う', true]] as const) {
        await list(await edit(admin, name), '状態').selectOption({ label })
        await save(admin, name)
        expect(await itemOf(admin, name)).toMatchObject({ name, active, rangeLow: '40.0', rangeHigh: '200.5', displayOrder: made.displayOrder })
        await nurse.reload()
        const form = await openP(nurse, v)
        await expect(form.getByLabel('脈拍')).toBeVisible() // 欄が出そろってから数える
        await expect(form.getByLabel(name)).toHaveCount(active ? 1 : 0)
      }
    } finally {
      await retire(admin, name)
    }
  })
})

test('V-MS-6（足す。本物のサーバー）・HZ-189：サーバーは足したのに応答が届かないとき、［もう一度送って確かめる］で完了し、項目は1つのまま。単位・桁は選んだとおり', async ({ browser }) => {
  test.setTimeout(120_000)
  const name = `架空の周囲${suffix()}`
  await withStaff(browser, async (open) => {
    const admin = await open('dev-admin')
    const path = '**/api/admin/measurement-items'
    try {
      await openSettings(admin)
      const card = admin.getByRole('region', { name: '項目を足す', exact: true })
      await box(card, '名前').fill(name)
      await list(card, '単位').selectOption({ label: 'cm' })
      await list(card, '小数の桁').selectOption({ label: '小数1桁' })
      let reached = 0
      await admin.route(path, async (route) => {
        reached = (await route.fetch()).status()
        await route.abort('connectionreset')
      })
      await button(card, '項目を足す').click()
      const again = admin.getByRole('button', { name: 'もう一度送って確かめる' })
      await expect(again).toBeVisible()
      expect(reached, '1回目はサーバーに届いている').toBe(201)
      await expect(admin.getByText(`「${name}」を足しました`)).toHaveCount(0)
      await admin.unroute(path)
      await again.click()
      await expectText(admin, `「${name}」を足しました`)
      expect(await itemOf(admin, name)).toMatchObject({ unit: 'cm', decimalPlaces: 1, rangeLow: null, rangeHigh: null, active: true, revision: 1 })
      await expect(row(admin, name)).toHaveCount(1)
      await expect(button(row(admin, name), '変える')).toBeFocused()
    } finally {
      await retire(admin, name)
    }
  })
})
