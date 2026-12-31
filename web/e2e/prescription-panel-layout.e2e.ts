// #821 の (1)（リスクA）：処方の面と操作の列の置き方を、本物のブラウザで測る（画面の設計 2026-12-30 の8節と、実装の前の3点の決定の「実装のPRで確かめること」）。開発担当が書いた。
//   V-03（処方を書きながら、アレルギーと SOAP が見える）、横のはみ出し、操作の列、Tab の順、投与総量の行、V-07 の2つの窓、文書の面の知らせ。
// 折れない「時点と量の組」は prescription-dose-pairs、作れたか分からない知らせは prescription-create-unknown-layout が見る。
// 文は1つずつ「全部の行が見えるか」で見る（visible.ts。toBeInViewport は一部が入るだけで通るため使わない）。架空の患者だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e prescription-panel-layout
import type { Locator, Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { snap } from './support/album.ts'
import { loginByScreen } from './support/devApp.ts'
import { layoutSettled } from './support/layout.ts'
import { addAllergy, apiOk, openExam, own, physicianDraft, prepareLongPatient, prepareVisit, sameDay, startExamination, uniqueKana, type Json, type Visit } from './support/nutrition.ts'
import { lines, logout, masters, prescribe } from './support/prescriptionSlips.ts'
import { expectSeen, unseen } from './support/visible.ts'

type Size = { width: number; height: number }
const SMALL: Size = { width: 1366, height: 660 }
const STANDARD: Size = { width: 1366, height: 768 }
const WIDE: Size = { width: 1920, height: 1080 }
const NARROW: Size = { width: 1280, height: 800 }
const at = (s: Size) => `${s.width}×${s.height}`

const CONFIRM = '内容を確かめて確定する'
const SAVE = '下書きを保存する'
const DISCARD = '下書きを破棄する'
const ALLERGY = /アレルギー[：:]\s*あり/
/** マスタの上限（200文字）の薬の名前。 */
const LONG_DRUG = `架空の${'長い名前の'.repeat(38)}薬錠 250mg`.slice(0, 200)
const LONG_TEXT = '架空の長い文。'.repeat(60)

/** 指示の面のタブ（参照の面にも「検査結果」のタブがある）。 */
const tab = (page: Page, name: RegExp) => page.getByRole('tablist', { name: '指示の面' }).getByRole('tab', { name })
const pane = (page: Page, name: RegExp = /^処方/) => page.getByRole('tabpanel', { name })
/** 行 n の薬の段（薬・量・用法・日数）。 */
const row = (page: Page, n: number) => pane(page).getByRole('row').filter({ has: page.getByRole('cell', { name: String(n), exact: true }) })
const control = (page: Page, n: number, role: 'combobox' | 'textbox', name: string) => row(page, n).getByRole(role, { name, exact: true })

const dose = (amount: string, unit = 'tablet') => ({ mode: 'uniform', amount, unit, per: 'once', substance: 'product' })
const byTiming = { mode: 'per_timing', unit: 'tablet', substance: 'product', doses: [{ timing: 'morning', amount: '1' }, { timing: 'noon', amount: '0.5' }, { timing: 'evening', amount: '1' }] }
const days = { duration: { kind: 'days', value: '28' }, note: '' }

/** 準備：架空の患者（アレルギーあり）の受付を、医師が［診察を始める］まで進める。 */
async function startedVisit(page: Page, size: Size, long = false): Promise<Visit> {
  await page.setViewportSize(size)
  await page.goto('/')
  await sameDay(page, 240000)
  await loginByScreen(page, 'dev-clerk')
  const v = long ? await prepareLongPatient(page) : await prepareVisit(page, '試験 桜子', '1959-04-04', uniqueKana(6))
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  await addAllergy(page, v)
  await startExamination(page, v)
  return v
}

/** 準備（API。医師で）：処方の下書きを1件作る。 */
async function draftRx(page: Page, v: Visit, rows: Json[]): Promise<void> {
  const made = await apiOk(page, 'POST', `/api/encounters/${v.encounterId}/prescriptions`, { requestId: crypto.randomUUID(), patientId: v.patientId })
  await apiOk(page, 'PUT', `/api/prescriptions/${String(made.prescriptionId)}/draft`, { ...own(v), versionNumber: 1, attemptNumber: 1, expectedRevision: made.revision, dispensing: 'outside', lines: rows.map((r, i) => ({ ...r, lineNo: i + 1 })) })
}

/** 準備（API。医師で）：検査の指示の下書き（本日・外注）を1件作る。 */
async function draftLab(page: Page, v: Visit, count: number): Promise<void> {
  const tests = (await apiOk(page, 'GET', '/api/order-masters/lab-tests?q=&limit=50')).items as { code: string; releaseId: string }[]
  const made = await apiOk(page, 'POST', `/api/encounters/${v.encounterId}/lab-orders`, { requestId: crypto.randomUUID(), patientId: v.patientId })
  await apiOk(page, 'PUT', `/api/lab-orders/${String(made.labOrderId)}/draft`, { ...own(v), expectedRevision: made.revision, timing: 'same_day', destination: 'outside', items: tests.slice(0, count).map((t, i) => ({ itemNo: i + 1, testReleaseId: t.releaseId, testCode: t.code })) })
}

/** 診察画面で処方の面を開き、下書きの行が出て配置が落ち着くまで待つ。 */
async function openRx(page: Page, v: Visit): Promise<void> {
  await openExam(page, v)
  await tab(page, /^処方/).click()
  await expect(pane(page).getByRole('button', { name: CONFIRM }).first()).toBeVisible()
  await layoutSettled(page)
}

/** 投与総量の要らない薬2行（V-03 の約束の範囲）。 */
async function twoTablets(page: Page): Promise<Json[]> {
  const m = await masters(page)
  return [
    { ...m.drug('ZX0002'), dose: dose('1'), ...m.usage('ZU0102'), ...days },
    { ...m.drug('ZX0004'), dose: dose('0.5'), ...m.usage('ZU0102'), ...days },
  ]
}

const rowItems = (page: Page, n: number): [string, Locator][] => [
  [`${n}行目の薬`, control(page, n, 'combobox', '薬')],
  [`${n}行目の量の基準`, control(page, n, 'combobox', '量の基準')],
  [`${n}行目の量`, control(page, n, 'textbox', '量')],
  [`${n}行目の単位`, control(page, n, 'combobox', '単位')],
  [`${n}行目の日数`, control(page, n, 'textbox', '日数')],
]
const frameItems = (page: Page): [string, Locator][] => [
  ['帯2のアレルギーの印', page.getByRole('region', { name: '開いている患者' }).getByText(ALLERGY)],
  ['面の先頭のアレルギーの文', pane(page).getByText(ALLERGY)],
  ...['S（患者の訴え）', 'O（診察・検査で分かったこと）', 'A（評価）', 'P（計画）'].map((label): [string, Locator] => [`SOAP の見出し ${label}`, page.getByText(label, { exact: true })]),
]
const heads = (page: Page): [string, Locator][] => ['行', '薬', '量', '用法', '日数'].map((name) => [`列の見出し「${name}」`, pane(page).getByRole('columnheader', { name, exact: true })])

/** 中身の幅が、面の幅に収まっているか（面の中の区画も）。はみ出しているものを返す。 */
const wider = (scope: Locator) =>
  scope.evaluate((root) => {
    const right = root.getBoundingClientRect().left + root.clientWidth
    const out: string[] = root.scrollWidth > root.clientWidth + 1 ? [`面の中身 ${root.scrollWidth}px > 面 ${root.clientWidth}px`] : []
    for (const el of root.querySelectorAll<HTMLElement>('td, th, input, select, button, p, li, label, span')) {
      const r = el.getBoundingClientRect()
      if (r.width > 0 && r.right > right + 1) out.push(`${el.tagName}「${(el.getAttribute('aria-label') ?? el.textContent ?? '').trim().slice(0, 20)}」の右端 ${Math.round(r.right)} > ${Math.round(right)}`)
    }
    return out
  })

/** 操作の列：確定が1行の高さで、面の幅の中にあり、同じ段なら保存から24px以上離れている。破棄は、確定と縦に並ばず、保存とは端の8px以内しか重ならない（上の文が伸び縮みしても、同じ所の押しが破棄に当たらない）。 */
async function expectActions(scope: Locator, when: string): Promise<void> {
  const save = scope.getByRole('button', { name: SAVE })
  const confirm = scope.getByRole('button', { name: CONFIRM })
  await expect(save).toHaveCount(1)
  await expect(confirm).toHaveCount(1)
  await confirm.scrollIntoViewIfNeeded()
  const shape = await scope.evaluate((root, names) => {
    const buttons = Array.from(root.querySelectorAll('button'))
    const [s, c] = names.map((n) => buttons.find((b) => b.textContent?.trim() === n)!)
    const lineCount = (b: HTMLElement) => {
      const range = document.createRange()
      range.selectNodeContents(b)
      return new Set(Array.from(range.getClientRects(), (r) => Math.round(r.top))).size
    }
    const [sr, cr, pr] = [s, c, root].map((e) => e.getBoundingClientRect())
    const others = buttons.filter((b) => b !== c && b.getBoundingClientRect().width > 0).map((b) => b.getBoundingClientRect())
    // 確定に最も近い、ほかのボタンとの間（縦に離れているか、横に離れているか）
    const gaps = others.map((o) => Math.max(o.left - cr.right, cr.left - o.right, o.top - cr.bottom, cr.top - o.bottom))
    return {
      saveLines: lineCount(s), confirmLines: lineCount(c),
      inside: cr.left >= pr.left - 1 && cr.right <= pr.left + root.clientWidth + 1,
      sameRow: Math.abs(sr.top + sr.height / 2 - cr.top - cr.height / 2) < 4,
      fromSave: Math.round(Math.max(cr.left - sr.right, cr.top - sr.bottom)),
      nearest: Math.round(Math.min(...gaps)),
    }
  }, [SAVE, CONFIRM])
  expect(shape, when).toMatchObject({ saveLines: 1, confirmLines: 1, inside: true })
  if (shape.sameRow) expect(shape.fromSave, `${when}：保存と確定の間`).toBeGreaterThanOrEqual(24)
  expect(shape.nearest, `${when}：確定と、最も近いほかのボタンの間`).toBeGreaterThan(0)
  const [s, d, c] = await Promise.all([SAVE, DISCARD, CONFIRM].map(async (name) => (await scope.getByRole('button', { name }).boundingBox())!))
  expect(c.x - (d.x + d.width), `${when}：破棄と確定の横の間`).toBeGreaterThanOrEqual(24)
  expect(s.x + s.width - d.x, `${when}：保存と破棄の横の重なり`).toBeLessThanOrEqual(8)
}

/** Tab で進み、フォーカスのある欄・ボタンの名前を順に返す。 */
async function tabOrder(page: Page, from: Locator, count: number): Promise<string[]> {
  await from.focus()
  const names: string[] = []
  for (let i = 0; i < count; i++) {
    names.push(
      await page.evaluate(() => {
        const el = document.activeElement as HTMLElement
        return (el.getAttribute('aria-label') ?? (el as HTMLInputElement).labels?.[0]?.textContent ?? el.textContent ?? '').trim()
      }),
    )
    await page.keyboard.press('Tab')
  }
  return names
}

test(`#821 V-03・P-14・HZ-408：${at(STANDARD)} で処方の下書き2行（投与総量の要らない薬。氏名の短い患者、問診の申告なし）を書きながら、帯2のアレルギーの印・面の先頭のアレルギーの文・列の見出し・1行目と2行目の薬と量・SOAP の見出し4つが、面を送らずに、項目ごとに全部見える`, async ({ page }) => {
  const v = await startedVisit(page, STANDARD)
  await draftRx(page, v, await twoTablets(page))
  await openRx(page, v)
  await expectSeen([...frameItems(page), ...heads(page), ...rowItems(page, 1), ...rowItems(page, 2)])
  await snap(page, 'rx-panel-768')
})

test(`#821 V-03・P-14・HZ-408：${at(SMALL)} では1行目の薬と量まで見え、2行目は面を送って読む（送った後も、帯2の印・アレルギーの文は1つは見えたまま）`, async ({ page }) => {
  const v = await startedVisit(page, SMALL)
  await draftRx(page, v, await twoTablets(page))
  await openRx(page, v)
  await expectSeen([...frameItems(page), ...heads(page), ...rowItems(page, 1)])
  await control(page, 2, 'textbox', '量').scrollIntoViewIfNeeded()
  await expectSeen([frameItems(page)[0], ...rowItems(page, 2)])
})

test(`#821 2節：${at(WIDE)} では、欄ごとに名前（薬・量・用法・日数）が見え、2行とも操作の列まで面を送らずに入る`, async ({ page }) => {
  const v = await startedVisit(page, WIDE)
  await draftRx(page, v, await twoTablets(page))
  await openRx(page, v)
  await expectSeen([...frameItems(page), ...rowItems(page, 1), ...rowItems(page, 2), ['確定のボタン', pane(page).getByRole('button', { name: CONFIRM })]])
  // 欄の名前は CSS で出す（::before）ので、出ている字を計算した値で見る
  for (const n of [1, 2])
    expect(await row(page, n).evaluate((tr) => Array.from(tr.querySelectorAll('td[data-label]'), (td) => getComputedStyle(td, '::before').content.split('/')[0].replaceAll('"', '').trim()))).toEqual(['薬', '量', '用法', '日数'])
  await snap(page, 'rx-panel-1080')
})

for (const size of [STANDARD, WIDE])
  test(`#821 2節・HZ-104：${at(size)} で、薬の名前200文字・時点ごとの量・投与総量（桁の案内と、半角に直した知らせ）・処方と検査の下書きがあっても、指示の面は横にはみ出さず、投与総量の行は薬の下の段の先頭に全部見える`, async ({ page }) => {
    const v = await startedVisit(page, size)
    const m = await masters(page)
    // 名前だけを上限の長さに差し替える（中身と番号は本物のサーバーのまま）
    await page.route(`**/api/encounters/${v.encounterId}/prescriptions`, async (route) => {
      if (route.request().method() !== 'GET') return route.fallback()
      const response = await route.fetch()
      const json = (await response.json()) as { myDrafts: { lines: Json[] }[] }
      for (const d of json.myDrafts) for (const l of d.lines) l.drugName = LONG_DRUG
      await route.fulfill({ response, json })
    })
    await draftRx(page, v, [
      { ...m.drug('ZX0001'), dose: byTiming, ...m.usage('ZU0103'), ...days },
      { ...m.drug('ZX0101'), dose: dose('6', 'unit'), ...m.usage('ZU0201'), ...days },
    ])
    await draftLab(page, v, 3)
    await openRx(page, v)
    await expect(control(page, 1, 'combobox', '薬')).toHaveValue(LONG_DRUG)

    const total = pane(page).getByRole('textbox', { name: '投与総量（製剤量）' })
    const unit = pane(page).getByRole('combobox', { name: '投与総量の単位' })
    await expect(total).toHaveCount(1)
    await total.fill('３') // 全角。保存すると半角に直した知らせが出る
    await pane(page).getByRole('button', { name: SAVE }).click()
    await expect(pane(page).getByText(/保存しました/)).toBeVisible()
    await expect(total).toHaveValue('3')
    await layoutSettled(page)
    expect(await wider(pane(page))).toEqual([])
    const cell = pane(page).getByRole('cell').filter({ has: page.getByRole('textbox', { name: '投与総量（製剤量）' }) })
    await total.scrollIntoViewIfNeeded()
    await expectSeen([['投与総量の数', total], ['投与総量の単位', unit], ['桁の案内', cell.getByText(/^(整数で|小数は\d桁まで)$/).first()], ['半角に直した知らせ', cell.getByRole('status')]])
    // 補足とは別の1行で、その上にある
    const box = (await total.boundingBox())!
    expect(box.y + box.height).toBeLessThanOrEqual((await cell.getByRole('textbox', { name: '補足' }).boundingBox())!.y + 1)
    await snap(page, `rx-panel-total-${size.height}`)

    await tab(page, /^検査（/).click()
    await expect(pane(page, /^検査（/).getByRole('button', { name: CONFIRM })).toBeVisible()
    await layoutSettled(page)
    expect(await wider(pane(page, /^検査（/))).toEqual([])
  })

/** 量の欄の中身が、欄の見えている幅に収まっているか。切れていれば「中身 > 見える幅」を返す（末尾の桁が切れると、別の数に見える）。 */
const cut = (input: Locator) => input.evaluate((el: HTMLInputElement) => (el.scrollWidth > el.clientWidth ? `「${el.value}」中身 ${el.scrollWidth}px > 見える幅 ${el.clientWidth}px` : null))
/** 選ぶ欄の、選んでいる文字が切れずに見えるか。その文字だけを持つ同じ見た目の欄が要る幅と比べる。 */
const cutSelect = (select: Locator) =>
  select.evaluate((el: HTMLSelectElement) => {
    const probe = el.cloneNode(false) as HTMLSelectElement
    const text = el.selectedOptions[0].textContent ?? ''
    probe.add(new Option(text))
    probe.style.cssText = 'position: absolute; visibility: hidden; width: max-content'
    el.after(probe)
    const need = probe.getBoundingClientRect().width
    probe.remove()
    const has = el.getBoundingClientRect().width
    return need > has + 0.5 ? `「${text}」要る幅 ${Math.round(need)}px > 欄 ${Math.round(has)}px` : null
  })

for (const size of [STANDARD, WIDE])
  test(`#821・HZ-114（PR #1571 の臨床安全 M1・R2）：${at(size)} で、量・時点ごとの量・投与総量の欄は、6桁と小数3桁（全角でも）の末尾まで見え、用法の名前は長くても切れず、面は横にはみ出さない`, async ({ page }) => {
    const v = await startedVisit(page, size)
    const m = await masters(page)
    // 開発用のマスタの用法に、時点を並べた長い名前を1つ混ぜる（番号は本物のまま）
    const LONG_USAGE = '1日2回 朝食後・夕食後'
    await page.route('**/api/order-masters/usages*', async (route) => {
      const response = await route.fetch()
      const json = (await response.json()) as { items: { code: string; name: string }[] }
      for (const u of json.items) if (u.code === 'ZU0104') u.name = LONG_USAGE
      await route.fulfill({ response, json })
    })
    await draftRx(page, v, [
      { ...m.drug('ZX0002'), dose: dose('1'), ...m.usage('ZU0102'), ...days },
      { ...m.drug('ZX0001'), dose: byTiming, ...m.usage('ZU0103'), ...days },
      { ...m.drug('ZX0101'), dose: dose('6', 'unit'), ...m.usage('ZU0201'), ...days },
    ])
    await openRx(page, v)

    const fields: [string, Locator][] = [
      ['量', control(page, 1, 'textbox', '量')],
      ...['朝の量', '昼の量', '夕の量'].map((name): [string, Locator] => [name, control(page, 2, 'textbox', name)]),
      ['投与総量', pane(page).getByRole('textbox', { name: '投与総量（製剤量）' })],
    ]
    for (const value of ['0.375', '10000', '100000', '1000.5', '123.45', '123456.789', '１２３４５６．７８９'])
      for (const [name, field] of fields) {
        await field.fill(value)
        expect.soft(await cut(field), `${name}`).toBeNull()
      }
    await control(page, 1, 'textbox', '日数').fill('999')
    expect.soft(await cut(control(page, 1, 'textbox', '日数')), '日数').toBeNull()
    for (const [, field] of fields) await field.fill('123456.789')
    await layoutSettled(page)
    expect(await wider(pane(page))).toEqual([])
    await control(page, 1, 'combobox', '薬').scrollIntoViewIfNeeded()
    await snap(page, `rx-panel-long-amount-${size.height}`)

    const usage = control(page, 1, 'combobox', '用法')
    const names = (await usage.locator('option').allTextContents()).slice(1)
    expect(names).toContain(LONG_USAGE)
    for (const name of names) {
      await usage.selectOption({ label: name })
      expect.soft(await cutSelect(usage), '用法').toBeNull()
      // 日数は、いつも用法の右の同じ段にある（Tab の順と見た目が同じ）
      const [u, d] = [(await usage.boundingBox())!, (await control(page, 1, 'textbox', '日数').boundingBox())!]
      expect.soft(Math.abs(u.y - d.y), `「${name}」：用法と日数の段`).toBeLessThanOrEqual(4)
      expect.soft(d.x, `「${name}」：日数は用法の右`).toBeGreaterThanOrEqual(u.x + u.width)
    }
    await usage.selectOption({ label: LONG_USAGE })
    await layoutSettled(page)
    expect(await wider(pane(page))).toEqual([])
    await snap(page, `rx-panel-long-usage-${size.height}`)
  })

for (const size of [NARROW, SMALL, STANDARD, WIDE])
  test(`#821 2節・VD-4-2・UI-2-6：${at(size)} で、処方と検査の操作の列は、保存の前も「保存しました」の後も、確定のボタンが1行の高さで面の中にあり、保存から24px以上離れ、破棄は確定と縦に並ばず、保存とは端の8px以内しか重ならない`, async ({ page }) => {
    const v = await startedVisit(page, size)
    await draftRx(page, v, await twoTablets(page))
    await draftLab(page, v, 1)
    await openRx(page, v)
    for (const [name, title] of [['処方', /^処方/], ['検査', /^検査（/]] as const) {
      await tab(page, title).click()
      const p = pane(page, title)
      await expect(p.getByRole('button', { name: CONFIRM })).toBeVisible()
      await layoutSettled(page)
      await expectActions(p, `${name}・保存の前`)
      if (name === '処方') await p.getByRole('textbox', { name: '日数' }).first().fill('14')
      else await p.getByRole('radiogroup', { name: /^外注・院内/ }).getByRole('radio').nth(1).click()
      await p.getByRole('button', { name: SAVE }).click()
      await expect(p.getByText(/保存しました/)).toBeVisible()
      await layoutSettled(page)
      await expectActions(p, `${name}・「保存しました」の後`)
    }
  })

/** 下の段の［時点ごとに量を変える］（文字も）と［行を消す］の、表の左上から測った場所。 */
async function lowerButtons(page: Page, n: number) {
  await layoutSettled(page)
  const table = pane(page).getByRole('table').first()
  const lower = table.getByRole('row').filter({ has: page.getByRole('button', { name: '行を消す' }) }).nth(n - 1)
  const [t, c, r] = await Promise.all([table, lower.locator('label').filter({ hasText: '時点ごとに量を変える' }), lower.getByRole('button', { name: '行を消す' })].map(async (l) => (await l.boundingBox())!))
  const at = (b: { x: number; y: number; width: number; height: number }) => ({ left: Math.round(b.x - t.x), right: Math.round(b.x + b.width - t.x), top: Math.round(b.y - t.y), bottom: Math.round(b.y + b.height - t.y) })
  return { check: at(c), remove: at(r) }
}
/** 自動の保存（欄を離れたとき）が済むのを待つ。 */
const saved = (page: Page) => page.waitForResponse((r) => r.request().method() === 'PUT' && /\/api\/prescriptions\/[^/]+\/draft$/.test(r.url()) && r.ok())
const NOTE = '架空の長めの補足です'

for (const size of [NARROW, STANDARD, WIDE])
  test(`#821・UI-2-6（PR #1571 の画面の確認 U1）：${at(size)} で、量を打った瞬間も、保存できた後も、［行を消す］は動かず${size === STANDARD ? '（時点ごとの行は、左右に動かず）' : ''}、［時点ごとに量を変える］のどの場所とも重ならない（補足なし・長い補足・投与総量・時点ごと）`, async ({ page }) => {
    const v = await startedVisit(page, size)
    const m = await masters(page)
    const [a, b] = await twoTablets(page)
    await draftRx(page, v, [
      a,
      { ...b, note: NOTE },
      { ...m.drug('ZX0101'), dose: dose('6', 'unit'), ...m.usage('ZU0201'), ...days, note: NOTE },
      { ...m.drug('ZX0001'), dose: byTiming, ...m.usage('ZU0103'), ...days },
    ])
    await openRx(page, v)
    for (const [n, name, value] of [[1, '量', '2'], [2, '量', '1'], [3, '量', '8'], [4, '朝の量', '2']] as const) {
      const seen = [await lowerButtons(page, n)]
      const field = control(page, n, 'textbox', name)
      await field.fill(value)
      seen.push(await lowerButtons(page, n))
      const done = saved(page)
      await field.blur()
      await done
      await expect(pane(page).getByText(/保存しました/)).toBeVisible()
      seen.push(await lowerButtons(page, n))
      for (const [i, when] of ['保存した形', '打った直後', '保存できた後'].entries()) {
        const [now, first] = [seen[i].remove, seen[0].remove]
        // 1366 の幅の「変換できない（時点ごとに量が違う）」は長く、保存の後だけ下の段が2段になる。左右の場所は、いつも同じ
        if (n === 4 && size === STANDARD) expect.soft([now.left, now.right], `行${n}の${when}の［行を消す］の左右`).toEqual([first.left, first.right])
        else expect.soft(now, `行${n}の${when}の［行を消す］`).toEqual(first)
        for (const { check } of seen) expect.soft(seen[i].remove.left, `行${n}の${when}の［行を消す］は、チェックのどの場所よりも右`).toBeGreaterThanOrEqual(check.right)
      }
    }
    if (size !== WIDE) return
    // 撮影集：1行目は打った直後、ほかの行は保存した形
    await control(page, 1, 'textbox', '量').fill('3')
    await layoutSettled(page)
    await snap(page, 'rx-panel-typing')
  })

for (const size of [STANDARD, WIDE])
  test(`#821（PR #1571 の動作確認 M1）：${at(size)} で、2行とも長い補足のある処方の量・日数・補足を直し、すぐ［内容を確かめて確定する］を押すと（押している間に自動の保存が済む）、確定の窓が開く。半角に直した知らせ・補足の量の案内で行が伸びるときも、押しは失われない`, async ({ page }) => {
    const v = await startedVisit(page, size)
    const m = await masters(page)
    const [a] = await twoTablets(page)
    await draftRx(page, v, [{ ...a, note: NOTE }, { ...m.drug('ZX0101'), dose: dose('6', 'unit'), ...m.usage('ZU0201'), ...days, note: NOTE, total: { amount: '3', unit: 'kit' } }])
    await openRx(page, v)
    const p = pane(page)
    const button = p.getByRole('button', { name: CONFIRM })
    const heightOf = async () => Math.round((await p.getByRole('table').first().boundingBox())!.height)
    for (const [name, value, same] of [
      ['量', '2', true], ['量', '0.5', true], ['日数', '14', true], ['補足', '架空の補足を書き直しました', true],
      // 上の文が増える：押している間は動かさない
      ['量', '３', false], ['補足', '痛むとき1日3錠まで', false],
    ] as const) {
      const what = `${name}を「${value}」に直す`
      const field = name === '補足' ? p.getByRole('textbox', { name: '補足' }).first() : control(page, 1, 'textbox', name)
      await field.fill(value)
      await button.scrollIntoViewIfNeeded()
      await layoutSettled(page)
      const typed = await heightOf()
      const box = (await button.boundingBox())!
      await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2)
      const done = saved(page)
      await page.mouse.down()
      await done
      await page.waitForTimeout(100)
      expect((await button.boundingBox())!, `${what}：押している間、確定のボタンは動かない`).toEqual(box)
      await page.mouse.up()
      const dialog = page.getByRole('dialog', { name: '処方を確定する' })
      await expect(dialog, what).toBeVisible()
      await dialog.getByRole('button', { name: 'やめる' }).click()
      await expect(dialog).toHaveCount(0)
      await expect(p.getByText(/保存しました/)).toBeVisible()
      await layoutSettled(page)
      if (same) expect(await heightOf(), `${what}：保存の前後で、表の高さは変わらない`).toBe(typed)
    }
  })

test(`#821・UI-5-6（PR #1571 の画面の確認 E1）：［行を消す］の2度押し（マウス・Enter）で消えるのは1行だけで、フォーカスは次の行の［行を消す］に移る。間をあければ、次の行も消せる`, async ({ page }) => {
  const v = await startedVisit(page, WIDE)
  const [a, b] = await twoTablets(page)
  await draftRx(page, v, [a, b, a, b, a])
  await openRx(page, v)
  const removes = pane(page).getByRole('button', { name: '行を消す' })
  await expect(removes).toHaveCount(5)
  const box = (await removes.first().boundingBox())!
  const [x, y] = [box.x + box.width / 2, box.y + box.height / 2]
  // 1回目の後の画面に描き替わってから、同じ所をもう一度押す（人の2度押しの間）
  await page.mouse.click(x, y)
  await expect(removes).toHaveCount(4)
  await page.waitForTimeout(100)
  await page.mouse.click(x, y, { clickCount: 2 })
  await layoutSettled(page)
  await expect(removes).toHaveCount(4)
  await expect(removes.first()).toBeFocused()
  // 2度押しの長さを過ぎた、続けての押しも受けない
  await page.waitForTimeout(600)
  await page.mouse.click(x, y)
  await expect(removes).toHaveCount(4)
  await page.waitForTimeout(1200)
  await page.mouse.click(x, y)
  await expect(removes).toHaveCount(3)
  await page.waitForTimeout(1200)
  await removes.first().focus()
  await page.keyboard.press('Enter')
  await expect(removes).toHaveCount(2)
  await page.keyboard.press('Enter')
  await page.keyboard.press('Space')
  await layoutSettled(page)
  await expect(removes).toHaveCount(2)
  await expect(removes.first()).toBeFocused()
})

for (const size of [STANDARD, WIDE])
  test(`#821 2節・UI-7-2：${at(size)} で、処方の行の Tab の順が見た目と同じ（薬 → 基準・量・単位 → 用法 → 日数 → 補足 → 時点ごと → 行を消す。投与総量の要る薬では、日数の次に投与総量の数・単位）`, async ({ page }) => {
    const v = await startedVisit(page, size)
    const m = await masters(page)
    await draftRx(page, v, [(await twoTablets(page))[0], { ...m.drug('ZX0101'), dose: dose('6', 'unit'), ...m.usage('ZU0201'), ...days }])
    await openRx(page, v)
    const head = ['薬', '量の基準', '量', '単位', '用法', '日数']
    const tail = ['補足', '時点ごとに量を変える', '行を消す']
    expect(await tabOrder(page, control(page, 1, 'combobox', '薬'), 9)).toEqual([...head, ...tail])
    expect(await tabOrder(page, control(page, 2, 'combobox', '薬'), 11)).toEqual([...head, '投与総量（製剤量）', '投与総量の単位', ...tail])
  })

/** V-07 の4つの時点で、送っている間の実行のボタン（busyButton）と、患者（氏名・患者ID・生年月日）と、実行のボタン・［やめる］の全部が見える。finalize は確定の口の URL。 */
async function expectWindowAtFourMoments(page: Page, dialog: Locator, v: Visit, finalize: string, busyButton: string, extra: (when: string) => Promise<void>): Promise<void> {
  const check = async (when: string, button: string) => {
    await layoutSettled(page)
    // 患者の文は1つの段にまとまっているので、文の中の値ごとに見る
    for (const [name, value] of [['氏名', v.name], ['患者ID', v.number], ['生年月日', '1958/03/14']]) expect.soft(await unseen(dialog, value), `${when}：${name}`).toBeNull()
    await expectSeen([
      [`${when}：${button}`, dialog.getByRole('button', { name: button, exact: true })],
      [`${when}：［やめる］`, dialog.getByRole('button', { name: 'やめる', exact: true })],
    ])
    await extra(when)
  }
  await check('開いた直後', '確定する')
  await dialog.evaluate((d) => {
    for (const el of [d, ...d.querySelectorAll('*')]) if (el.scrollHeight > el.clientHeight + 1 && getComputedStyle(el).overflowY !== 'visible') el.scrollTop = el.scrollHeight
  })
  await check('内容の区画を最後まで送った後', '確定する')
  let lose = () => {}
  const gate = new Promise<void>((resolve) => (lose = resolve))
  await page.route(finalize, async (route) => {
    await gate
    await route.abort('connectionreset')
  })
  await dialog.getByRole('button', { name: '確定する', exact: true }).click()
  await expect(dialog.getByText('確定しています…').first()).toBeVisible()
  await check('「確定しています…」の間', busyButton)
  lose()
  await expect(dialog.getByRole('button', { name: '確定されたか確かめる' })).toBeVisible()
  await check('結果が分からない間', '確定されたか確かめる')
}

for (const size of [SMALL, STANDARD]) {
  test(`#821 V-07・HZ-101・HZ-104・HZ-115：${at(size)} で、最も長い氏名・SOAP の4欄に長い文・処方の行の文が最も長い形（作れたか分からず、一覧も読めない）でも、記録の確定の窓の患者とボタンは4つの時点で見え、処方の行は区画を送れば全部読める`, async ({ page }) => {
    const v = await startedVisit(page, size, true)
    await physicianDraft(page, v, { subjective: LONG_TEXT, objective: LONG_TEXT, assessment: LONG_TEXT, plan: LONG_TEXT })
    await prescribe(page, { ...v, birthDate: '1958-03-14' }, 1)
    await openExam(page, v)
    await tab(page, /^処方/).click()
    await pane(page).getByRole('button', { name: '前回の処方を写す' }).click()
    const copy = pane(page).getByRole('button', { name: 'この処方を写す' }).first()
    await expect(copy).toBeVisible()
    await page.route(`**/api/encounters/${v.encounterId}/prescriptions`, (route) => route.abort('connectionreset'))
    await copy.click()
    await expect(pane(page).getByRole('button', { name: '作れたか確かめる' })).toBeVisible()
    await page.locator('footer').getByRole('button', { name: CONFIRM }).click()
    const dialog = page.getByRole('dialog', { name: '記録を確定する' })
    await expect(dialog).toBeVisible()
    const line = dialog.getByText('確かめられていません（処方の一覧を読み込めていません）。前の操作で処方を作れたかも確かめられていません。')
    await expect(line).toHaveCount(1)
    await line.scrollIntoViewIfNeeded()
    await layoutSettled(page)
    await expectSeen([['処方の行の注意', line]])
    await snap(page, `rx-record-confirm-${size.height}`)
    await expectWindowAtFourMoments(page, dialog, v, '**/api/records/*/finalize', '確定する', async (when) => {
      await expect(line, when).toHaveCount(1)
    })
  })

  test(`#821 V-07・HZ-101・HZ-140：${at(size)} で、最も長い氏名・写した下書き8行・写した元が今の一覧にない注意でも、処方の確定の窓の患者とボタンは4つの時点で見え、開いた直後に注意の全文が見え、内容の区画は96px以上ある（結果が分からない間は、知らせの分だけ低くなるので大きさを照らさない）。区画を下へ送った後に分かったときも、先頭まで送って注意を見せる`, async ({ page }) => {
    const v = await startedVisit(page, size, true)
    await prescribe(page, { ...v, birthDate: '1958-03-14' }, 8, { lines: await lines(page, '1', 8) })
    // 写した後の写す元の一覧から、写した元をなくす（訂正・取消されたときの形）
    let gone = false
    let arrive = () => {}
    const late = new Promise<void>((resolve) => (arrive = resolve))
    await page.route(`**/api/encounters/${v.encounterId}/prescription-sources`, async (route) => {
      const response = await route.fetch()
      const json = (await response.json()) as { items: Json[] }
      if (gone) {
        json.items = []
        await late
      }
      await route.fulfill({ response, json })
    })
    await openExam(page, v)
    await tab(page, /^処方/).click()
    await pane(page).getByRole('button', { name: '前回の処方を写す' }).click()
    const copy = pane(page).getByRole('button', { name: 'この処方を写す' })
    await expect(copy).toHaveCount(1)
    // 作る要求が届かず、［作れたか確かめる］で作れた後の読み直しで、元がなくなっている
    let lost = true
    await page.route(`**/api/encounters/${v.encounterId}/prescriptions`, async (route) => {
      if (route.request().method() !== 'POST' || !lost) return route.fallback()
      lost = false
      gone = true
      await route.abort('connectionreset')
    })
    await copy.click()
    await pane(page).getByRole('button', { name: '作れたか確かめる' }).click()
    const card = pane(page).getByRole('article').filter({ has: page.getByRole('heading', { name: /下書き.*写し（元：/ }) })
    const GONE = '写した元の処方は、写す元の一覧に今はありません（訂正・取消された可能性があります）。薬と量を確かめてください。'
    await card.getByRole('button', { name: CONFIRM }).click()
    const dialog = page.getByRole('dialog', { name: '処方を確定する' })
    await expect(dialog.getByRole('row').filter({ hasText: /（ZX[0-9A-Z]+）/ })).toHaveCount(8)
    // 区画を最後まで送って読んでいる間に、元がなくなったことが届く：先頭まで送られ、全文が見える。フォーカスは動かない
    const region = dialog.getByRole('region', { name: '確定する内容' })
    await region.focus()
    await region.evaluate((el) => (el.scrollTop = el.scrollHeight))
    await expect(dialog.getByText(GONE)).toHaveCount(0)
    arrive()
    await expect(dialog.getByText(GONE)).toHaveCount(1)
    await layoutSettled(page)
    await expectSeen([['後から届いた、元がない注意', dialog.getByText(GONE)]])
    await expect(region).toBeFocused()
    await snap(page, `rx-confirm-source-gone-${size.height}`)
    const heights: string[] = []
    await expectWindowAtFourMoments(page, dialog, v, '**/api/prescriptions/*/finalize', '確定しています…', async (when) => {
      if (when === '開いた直後') await expectSeen([[`${when}：元がない注意`, dialog.getByText(GONE)]])
      const height = await region.evaluate((el) => el.clientHeight)
      heights.push(`${when} ${height}px`)
      if (when !== '結果が分からない間') expect.soft(height, `${when}：内容の区画の高さ`).toBeGreaterThanOrEqual(96)
    })
    test.info().annotations.push({ type: '内容の区画の高さ', description: heights.join('、') })
    console.log(`#821 V-07 ${at(size)}：${heights.join('、')}`)
  })
}

test(`#821・UI-6-9（PR #1529 の画面の確認 R2）：${at(SMALL)} で、処方を作れたか分からないまま文書の面で［療養計画書を作る］を押すと、断りの知らせの全文が面の中に見える`, async ({ page }) => {
  const v = await startedVisit(page, SMALL, true)
  await openExam(page, v)
  await tab(page, /^処方/).click()
  await page.route(`**/api/encounters/${v.encounterId}/prescriptions`, (route) => (route.request().method() === 'POST' ? route.abort('connectionreset') : route.fallback()))
  await pane(page).getByRole('button', { name: '新しい処方を書く' }).click()
  await expect(pane(page).getByRole('button', { name: '作れたか確かめる' })).toBeVisible()
  await tab(page, /^文書/).click()
  await pane(page, /^文書/).getByRole('button', { name: '療養計画書を作る' }).click()
  const note = pane(page, /^文書/).getByText(/処方を作れたかどうか分かっていません/)
  await expect(note).toHaveCount(1)
  await layoutSettled(page)
  await expectSeen([['断りの知らせ', note]])
})
