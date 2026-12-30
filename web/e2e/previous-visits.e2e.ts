// #1364（リスクA）の受入テスト（実装前。テスト担当が実装とは独立に書いた）：診察画面の参照の面に出す前回の記録・処方の、本物のブラウザでしか測れないところ。
// 物差しは docs/specs/record-history.md 6.11 の表の「通し試験」の行：V-60・V-61・V-62、PV-1（同じ日の先の受付だけ）、PV-5（最初の読みだけ）、PV-11（横のはみ出しと改行だけ）、
// PV-20（1366×660 で13の注意があっても予診の最初の値が見えること）と、PR #1396 の臨床安全の推奨 R1（遅れて入る13の注意で［O欄に引用］が動いた直後の押下）。
//
// 前の日の受付は画面・API から作れないので、前の受診の中身は previous-visits と版の読みの応答だけを差し替える。項目名は 7.2 節と今の版の口の形から写した。
// 差し替えた応答の形が本物とずれていないかは、本物のサーバーで通す最後の試験が、項目名の集まりで照らす（値の意味は tests/Zero.Api.Tests/Records/Issue1364* が受け持つ）。
// ここで確かめないこと：前の日の受付の処方を本日訂正した形の通し（PV-1。API の試験と画面の試験が受け持つ）、本日の問診のまとまりがある患者での V-04・V-60〜V-62（このファイルの重い患者は、問診を入れていない）。
// PV-30（2件）・PV-31（知らせが面の中に見えることと、知らせの［読み直す］の後のフォーカス）は、実装の PR #1459 の画面の確認の指摘から、実装者が最後に足した。
// 架空の患者・薬・職員だけを使う。動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e previous-visits
import type { Locator, Page, Route } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { loginByScreen } from './support/devApp.ts'
import { resizeAndSettle } from './support/layout.ts'
import { hiddenBecause, unseen } from './support/visible.ts'
import {
  addAllergy, addEncounter, api, apiOk, button, field, hhmm, main, nav, openExam, physicianDraft, physicianRecord, prepareLongPatient, prepareVisit, referencePanel, rowOf, sameDay, soap,
  startExamination, uniqueKana, type Json, type Visit,
} from './support/nutrition.ts'

const small = { width: 1366, height: 660 }
const standard = { width: 1366, height: 768 }

async function logout(page: Page): Promise<void> {
  await page.getByRole('banner').getByRole('button', { name: 'ログアウト' }).click()
  await expect(page.getByRole('form', { name: 'ログイン' })).toBeVisible()
}

// ---------- 準備（API） ----------

type Vital = 'systolic_bp' | 'diastolic_bp' | 'pulse_rate' | 'body_temperature' | 'body_height' | 'body_weight' | 'spo2'
/** 看護師として、本日の予診を記録する。 */
async function recordVitals(nurse: Page, v: Visit, values: Record<Vital, string>): Promise<void> {
  const items = (await apiOk(nurse, 'GET', '/api/measurement-items')).items as { itemId: string; standardKind: string | null; unit: string }[]
  await apiOk(nurse, 'POST', `/api/encounters/${v.encounterId}/preinterviews`, {
    requestId: crypto.randomUUID(),
    patientId: v.patientId,
    measuredAt: new Date().toISOString(),
    measurements: Object.entries(values).map(([kind, value]) => {
      const item = items.find((i) => i.standardKind === kind)
      expect(item, `標準の測定の項目 ${kind} がない`).toBeDefined()
      return { itemId: item!.itemId, unit: item!.unit, value: Number(value), confirmOutOfRange: false }
    }),
  })
}
/** 標準の項目の全部（行が少ないと、注意の分だけ動いた後のボタンが、押す場所を丸ごと飛び越し、R1 の試験が空振りになる）。 */
const vitals = { systolic_bp: '138', diastolic_bp: '82', pulse_rate: '72', body_temperature: '36.5', body_height: '158.1', body_weight: '64.2', spo2: '98' }

/** 重い患者（氏名が長い・同じ読みの患者あり・薬のアレルギーあり・本日の予診あり）の、診察中の受付。医師でログインして終える。 */
async function heavyPatient(page: Page): Promise<Visit> {
  page.setDefaultTimeout(20_000) // 画面にないボタンを、試験の持ち時間いっぱい待たない
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const v = await prepareLongPatient(page)
  await logout(page)
  await loginByScreen(page, 'dev-nurse')
  await recordVitals(page, v, vitals)
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  await addAllergy(page, v)
  await startExamination(page, v)
  return v
}

// ---------- 差し替える応答（7.2） ----------

const LAST = '2026-11-14'
const OLDER = '2026-10-17'
const at = (day: string, time: string) => new Date(`${day}T${time}:00+09:00`).toISOString()
const writer = { staffId: '00000000-0000-4000-8000-000000001364', displayName: '架空 長名前一郎' }
const department = { id: '00000000-0000-4000-8000-000000000003', code: '03', name: '糖尿病内科' }
const LONG_ASCII = 'ABCDEFGHIJ'.repeat(12)
const DRUG = '架空血糖降下薬X錠'
const planLines = [...Array.from({ length: 9 }, (_, i) => `架空の計画その${i + 1}`), '架空の計画の最後の行']

type Row = { patientId: string; encounterId: string }
const line = (n: number): Json => ({
  lineNo: n, drugReleaseId: 'r-1', drugCode: 'ZX0001', drugName: `${DRUG}${n}`, drugSource: 'ZERO架空マスタ', drugVersion: '2026.12.1', dose: { mode: 'uniform', amount: '1', unit: 'tablet', per: 'once', substance: 'product' }, unitLabel: '錠',
  usageReleaseId: 'u-1', usageCode: 'ZU0102', usageName: '1日2回 朝夕食後', duration: { kind: 'days', value: '28' }, note: n === 1 ? `架空の補足その一\n架空の補足その二 ${LONG_ASCII}` : '架空の補足', availability: 'ok', total: null, totalRequired: false, totalUnits: [],
})
const rx = (o: Row, day: string, lines: number): Json => ({
  ...o, prescriptionId: `x-${o.encounterId}`, versionId: `x-${o.encounterId}-v2`, versionNumber: 2, author: writer, finalizedAt: at(day, '10:05'), finalizedBy: writer, dispensing: 'outside', lines: Array.from({ length: lines }, (_, i) => line(i + 1)), correctionInProgress: null,
})
const record = (o: Row, day: string, over: Json = {}): Json => ({
  ...o, recordId: `r-${o.encounterId}`, versionId: `r-${o.encounterId}-v2`, versionNumber: 2, clinicalAt: at(day, '09:50'), author: writer, finalizedAt: at(day, '11:02'), finalizedBy: writer,
  subjective: '架空の前回の訴え', objective: '架空の前回の所見', assessment: '架空の前回の評価', plan: planLines.join('\n'), quotations: [], rewriteOf: null, correctionInProgress: null, addenda: [], voidedAddendumCount: 0, ...over,
})
function visit(v: Visit, encounterId: string, day: string, lines: number, over: Json = {}): Json {
  const o = { patientId: v.patientId, encounterId }
  return {
    ...o, serviceDate: day, acceptedAt: at(day, '09:40'), department, attendingPhysician: writer, visitKind: 'return',
    records: [record(o, day, over)], voidedRecordCount: 0, recordDrafts: [], prescriptions: [rx(o, day, lines)], cancelledPrescriptionCount: 0, prescriptionDrafts: [],
  }
}
type Shape = { later?: boolean; nextBefore?: string | null }
/** はじめの読み。visits は新しい順で、先頭が前回。 */
function firstRead(v: Visit, today: string, visits: Json[], shape: Shape = {}): Json {
  const last = { serviceDate: visits[0]!.serviceDate, encounterIds: [visits[0]!.encounterId] }
  return {
    encounterId: v.encounterId, patientId: v.patientId, serviceDate: today, serviceDateIsToday: true, readAt: new Date().toISOString(), hasLaterVisits: shape.later ?? false, omittedItemTypes: [],
    previous: { visit: last, records: { ...last, skippedEncounterCount: 0 }, prescriptions: { ...last, skippedEncounterCount: 0 } },
    visits, referencedVisits: [], nextBefore: shape.nextBefore ?? null,
  }
}
const heavyVisits = (v: Visit): Json[] => [visit(v, 'v-last', LAST, 8), visit(v, 'v-older', OLDER, 2)]

/** 処方の版（今の口 /api/prescriptions/{id}/versions の形）。2版あり、どちらも8行。 */
const versionsOf = (v: Visit): Json => ({
  patientId: v.patientId, encounterId: 'v-last', prescriptionId: 'x-v-last', cancellation: null,
  versions: [1, 2].map((n) => ({
    versionId: `x-v-last-v${n}`, versionNumber: n, finalizedAt: at(LAST, `10:0${n + 3}`), finalizedBy: writer, correctionReason: n === 1 ? null : `架空の訂正の理由 ${LONG_ASCII}`, dispensing: 'outside',
    lines: Array.from({ length: 8 }, (_, i) => line(i + 1)), acknowledgedNoteLines: [],
  })),
})

type Gate = { wait: Promise<void>; open: () => void }
function gate(): Gate {
  let open = (): void => undefined
  const wait = new Promise<void>((r) => { open = r })
  return { wait, open }
}
const openGate = (): Gate => { const g = gate(); g.open(); return g }
/** その受付の previous-visits を差し替える。続きの読み・はじめの読みは answer が見分ける。 */
async function fake(page: Page, v: Visit, answer: (url: URL) => Promise<Json | null>): Promise<void> {
  await page.route((url) => url.pathname === `/api/encounters/${v.encounterId}/previous-visits`, async (route: Route) => {
    const body = await answer(new URL(route.request().url()))
    // 読みの途中で画面を離れると要求が取り消されていることがある
    await (body === null ? route.fulfill({ status: 500, body: '' }) : route.fulfill({ json: body })).catch(() => undefined)
  })
}
const todayOf = async (page: Page, v: Visit) => String((await apiOk(page, 'GET', `/api/encounters/${v.encounterId}`)).serviceDate)

// ---------- 画面 ----------

const LATER_TODAY = '本日、この受付より後の受付があります（ここには出していません）。処方や記録が済んでいることがあります。左の列の［過去の記録］で見てください。'
const openPast = (page: Page) => page.getByRole('region', { name: '参照', exact: true }).getByRole('tab', { name: /^前回まで/ }).click()
const openToday = (page: Page) => page.getByRole('region', { name: '参照', exact: true }).getByRole('tab', { name: /と前回/ }).click()
const squeeze = (t: string) => t.replace(/\s/g, '')
const panelText = async (page: Page) => squeeze(await referencePanel(page).innerText())
const expectInPanel = (page: Page, text: string) => expect.poll(() => panelText(page), { message: `「${text}」が参照の面に出ない`, timeout: 10_000 }).toContain(squeeze(text))
/** 参照の面の中の文の全部が、送らずに見えている。 */
async function expectAllSeen(page: Page, items: Record<string, string>, when: string): Promise<void> {
  for (const [name, text] of Object.entries(items)) expect.soft(await unseen(referencePanel(page), text), `${when}：${name}（${text}）が送らずに見えない`).toBeNull()
}

// ---------- 試験 ----------

test('V-60・#1364 受入条件1（本日の問診のない重い患者）：1366×660 と 1366×768 で、［前回まで］を開いた直後に、前回の日付・診療科・受付の時刻、処方の状態・確定した職員と日時・1行目が、送らずに見える（下書きなし・あり）', async ({ page }) => {
  test.setTimeout(300_000)
  const v = await heavyPatient(page)
  const today = await todayOf(page, v)
  await fake(page, v, async () => firstRead(v, today, heavyVisits(v)))
  for (const draft of ['下書きなし', '下書きあり']) {
    if (draft === '下書きあり') await physicianDraft(page, v, soap('架空の本日'))
    for (const size of [small, standard]) {
      await resizeAndSettle(page, size)
      await openExam(page, v)
      await openPast(page)
      await expectInPanel(page, DRUG)
      await expectAllSeen(page, {
        前回の日付: '前回（2026/11/14（土））', 診療科: '糖尿病内科', 受付の時刻: '09:40 受付', 処方の状態: '訂正あり（第2版）', 確定した職員と日時: '確定：架空 長名前一郎 2026/11/14 10:05', 処方の1行目: `${DRUG}1`,
      }, `${size.width}×${size.height}・${draft}`)
    }
  }
})

/** text の最後の文字の行が、面の下の端に来るところまで送る（実際に送るのは、いちばん近い、送れる祖先）。 */
async function scrollToEndOf(page: Page, text: string): Promise<void> {
  await referencePanel(page).evaluate((el, wanted) => {
    const walker = document.createTreeWalker(el, NodeFilter.SHOW_TEXT)
    let hit: Text | null = null
    for (let n = walker.nextNode(); n !== null; n = walker.nextNode()) if ((n.textContent ?? '').includes(wanted) && hit === null) hit = n as Text
    if (hit === null) throw new Error(`文がない：${wanted}`)
    const range = document.createRange()
    const start = hit.data.indexOf(wanted)
    range.setStart(hit, start)
    range.setEnd(hit, start + wanted.length)
    let box: HTMLElement | null = hit.parentElement
    while (box !== null && !(/auto|scroll/.test(getComputedStyle(box).overflowY) && box.scrollHeight > box.clientHeight + 1)) box = box.parentElement
    if (box === null) throw new Error('送れる区画がない（重い患者なのに、面に全部が収まっている）')
    box.scrollTop += range.getBoundingClientRect().bottom - (box.getBoundingClientRect().top + box.clientTop + box.clientHeight) + 4
  }, text)
}

test('V-61・#1364 受入条件1（前回の P の最後の行まで送った位置。本日の問診なし）：1366×660 で、「前回から（本日でない）」の見出し（本日と前回）と、開いた受診の日付（前回まで）が面の中に見え、P の最後の行が覆われない', async ({ page }) => {
  test.setTimeout(240_000)
  const v = await heavyPatient(page)
  const today = await todayOf(page, v)
  await fake(page, v, async () => firstRead(v, today, heavyVisits(v)))
  await resizeAndSettle(page, small)
  await openExam(page, v)
  await expectInPanel(page, planLines[9]!)
  for (const [tab, open, heading] of [['本日と前回', openToday, '前回から（本日でない）'], ['前回まで', openPast, '前回（2026/11/14（土））']] as const) {
    await open(page)
    await expectInPanel(page, heading)
    for (const row of [planLines[0]!, planLines[4]!, planLines[9]!]) {
      await scrollToEndOf(page, row)
      await expectAllSeen(page, { 見出し: heading, 送った行: row }, `${tab}・${row}まで送った`)
    }
  }
})

test('V-62・#1364 受入条件2（1366×660・1366×768。本日の問診なし）：読みが届く・タブの切り替え・開く・続き・処方の古い版・読み直しの失敗のどれでも、保存の途中の SOAP の4欄の文と位置・高さ、確定の帯の位置が変わらない', async ({ page }) => {
  test.setTimeout(300_000)
  const v = await heavyPatient(page)
  await physicianDraft(page, v, soap('架空の本日'))
  const today = await todayOf(page, v)
  let first = openGate()
  let failNext = false
  await fake(page, v, async (url) => {
    if (url.searchParams.has('before')) return { ...firstRead(v, today, [visit(v, 'v-oldest', '2026-09-19', 1)]), previous: null }
    await first.wait
    if (failNext) return null
    return firstRead(v, today, heavyVisits(v), { nextBefore: 'v-older' })
  })
  await page.route('**/api/prescriptions/x-v-last/versions*', (route) => route.fulfill({ json: versionsOf(v) }))
  // P の保存を止めて、「書いている途中（まだ保存されていない）」を保つ
  let save = openGate()
  let saving = 0
  await page.route('**/api/records/*/draft', async (route) => {
    saving++
    await save.wait
    await route.continue().catch(() => undefined)
  })

  for (const size of [small, standard]) {
    const when = `${size.width}×${size.height}`
    failNext = false
    first = gate()
    save = gate()
    saving = 0
    await resizeAndSettle(page, size)
    await openExam(page, v)
    const plan = `架空の本日の計画（${when} で書いている途中）`
    await field(page, 'P').fill(plan)
    await expect.poll(async () => {
      const b = button(main(page), '下書きを保存する')
      if (saving === 0 && (await b.isEnabled())) await b.click()
      return saving
    }, { message: 'P の保存が始まらない' }).toBeGreaterThan(0)
    const writing = async () => {
      const fields: Json[] = []
      for (const letter of ['S', 'O', 'A', 'P'] as const) fields.push({ letter, text: await field(page, letter).inputValue(), box: await field(page, letter).boundingBox() })
      return { fields, finalize: await button(main(page), '内容を確かめて確定する').last().boundingBox() }
    }
    const before = await writing()
    expect(before.fields[3]!.text).toBe(plan)
    expect(before.finalize, '確定の帯の［内容を確かめて確定する］がない').not.toBeNull()
    const same = async (step: string) => expect.soft(await writing(), `${when}：${step} の後に、書いている記録か確定の帯が変わった`).toEqual(before)

    first.open()
    await expectInPanel(page, DRUG)
    await same('読みが届いた')
    await openPast(page)
    await expectInPanel(page, '新しい順に出しています')
    await same('前回までのタブ')
    const panel = referencePanel(page)
    await button(panel, /^開く.*2026\/10\/17/).click()
    await expect(button(panel, /^閉じる.*2026\/10\/17/)).toBeVisible()
    await same('前々回を開く')
    await button(panel, /^これより前の受診を出す/).click()
    await expectInPanel(page, '2026/09/19')
    await same('続き')
    await openToday(page)
    await button(panel, /古い版を見る/).first().click()
    await button(panel, /第1版の中身を開く/).click()
    await expectInPanel(page, '第1版（古い版）の中身です。')
    await same('処方の古い版')
    failNext = true
    await button(panel, /^読み直す/).last().click()
    await expectInPanel(page, '読み直せませんでした。')
    await same('読み直しの失敗')
    expect(await panelText(page), '読み直しに失敗したら、前の内容が残る').toContain(DRUG)

    // 止めていた保存が、書いた文のまま届く
    save.open()
    await expect.poll(async () => ((await apiOk(page, 'GET', `/api/encounters/${v.encounterId}/records`)).myDrafts as { plan: string }[]).map((d) => d.plan), { message: '書いた計画が保存されない' }).toEqual([plan])
  }
})

test('PV-11・#1364 受入条件3（処方の古い版だけ。記録の古い版の幅と、見た目は画面の確認）：1366×768 で、計画・補足・追記の改行が残り、長い半角の字が折れ、処方の版の一覧と古い版の中身が面から横にはみ出さない', async ({ page }) => {
  test.setTimeout(240_000)
  const v = await heavyPatient(page)
  const today = await todayOf(page, v)
  const addendum = {
    patientId: v.patientId, recordId: 'a-1', status: 'finalized', versionId: 'a-1-v1', versionNumber: 1, author: writer, writtenByMe: false, finalizedAt: at(LAST, '17:30'), finalizedBy: writer, addendumOfVersionNumber: 1, clinicalAt: at(LAST, '17:20'),
    subjective: '', objective: '', assessment: '', plan: `架空の追記その一\n架空の追記その二 ${LONG_ASCII}`, quotations: [], correctionInProgress: null,
  }
  const visits = [visit(v, 'v-last', LAST, 8, { plan: `架空の計画その一\n架空の計画その二 ${LONG_ASCII}`, addenda: [addendum] })]
  await fake(page, v, async () => firstRead(v, today, visits))
  await page.route('**/api/prescriptions/x-v-last/versions*', (route) => route.fulfill({ json: versionsOf(v) }))
  await resizeAndSettle(page, standard)
  await openExam(page, v)
  for (const [tab, open] of [['本日と前回', openToday], ['前回まで', openPast]] as const) {
    await open(page)
    await expectInPanel(page, '架空の追記その二')
    const panel = referencePanel(page)
    await button(panel, /古い版を見る/).first().click()
    await button(panel, /第1版の中身を開く/).click()
    await expectInPanel(page, '第1版（古い版）の中身です。')
    const found = await panel.evaluate((el, pairs) => {
      const outer = el.getBoundingClientRect()
      const right = Math.min(outer.left + el.clientLeft + el.clientWidth, outer.right)
      const over: string[] = []
      const tops: Record<string, number> = {}
      const walker = document.createTreeWalker(el, NodeFilter.SHOW_TEXT)
      for (let n = walker.nextNode() as Text | null; n !== null; n = walker.nextNode() as Text | null) {
        const range = document.createRange()
        range.selectNodeContents(n)
        for (const r of range.getClientRects()) if (r.width > 1 && r.height > 1 && (r.right > right + 1 || r.left < outer.left - 1)) over.push(`${n.data.slice(0, 20)}（右 ${Math.round(r.right)}、面の右 ${Math.round(right)}）`)
        for (const text of pairs.flat()) {
          const i = n.data.indexOf(text)
          if (i < 0 || text in tops) continue
          range.setStart(n, i)
          range.setEnd(n, i + text.length)
          tops[text] = Math.round(range.getBoundingClientRect().top)
        }
      }
      // 面の中の区画が、横に送る形になっていない
      const wide = [el, ...el.querySelectorAll('*')].filter((e) => /auto|scroll/.test(getComputedStyle(e).overflowX) && e.scrollWidth > e.clientWidth + 1).map((e) => e.tagName)
      return { over: [...new Set(over)], wide, tops }
    }, [['架空の計画その一', '架空の計画その二'], ['架空の補足その一', '架空の補足その二'], ['架空の追記その一', '架空の追記その二']])
    expect.soft(found.over, `${tab}：面から横にはみ出した文`).toEqual([])
    expect.soft(found.wide, `${tab}：横に送る区画`).toEqual([])
    for (const kind of ['計画', '補足', '追記']) {
      const [one, two] = [found.tops[`架空の${kind}その一`], found.tops[`架空の${kind}その二`]]
      expect(one, `${tab}：${kind}の1行目がない`).toBeDefined()
      expect.soft(two, `${tab}：${kind}の改行が消えた`).toBeGreaterThan(one! + 5)
    }
  }
})

const quoteRow = (page: Page, item: string): Locator =>
  referencePanel(page).locator('*').filter({ hasText: item }).filter({ has: page.getByRole('button', { name: /O欄に引用|引用しています|引用済み/ }) }).last()
const quoteButton = (page: Page, item: string): Locator => quoteRow(page, item).getByRole('button', { name: /O欄に引用/ })
async function quotedSources(page: Page, v: Visit): Promise<string[]> {
  const drafts = (await apiOk(page, 'GET', `/api/encounters/${v.encounterId}/records`)).myDrafts as { quotations: { sourceId: string }[] }[]
  expect(drafts).toHaveLength(1)
  return drafts[0]!.quotations.map((q) => q.sourceId)
}

test('PV-20（通し試験の分）・PR #1396 の臨床安全 R1・#1364 受入条件2（本日の問診なし）：1366×660 で、読みが遅れて13の注意が予診の上に入った直後に、動く前の［O欄に引用］の場所を押しても、別の項目は引用されない。注意が出た後も、注意の全文と予診の最初の値が送らずに見える', async ({ page }) => {
  test.setTimeout(300_000)
  const v = await heavyPatient(page)
  await physicianDraft(page, v, soap('架空の本日'))
  const today = await todayOf(page, v)
  const pre = ((await apiOk(page, 'GET', `/api/encounters/${v.encounterId}/preinterviews?patientId=${v.patientId}`)).preinterviews as { measurements: { measurementId: string; standardKind: string | null; itemName: string }[] }[])[0]!
  /** 画面の1行ごとの、項目の名前と値の ID（血圧の上と下は1行）。 */
  const rows = new Map<string, string[]>()
  for (const m of pre.measurements) {
    const name = m.standardKind?.endsWith('_bp') ? '血圧' : m.itemName
    rows.set(name, [...(rows.get(name) ?? []), m.measurementId])
  }
  expect(rows.size, '予診の行の数').toBe(6)
  let read = openGate()
  await fake(page, v, async () => { await read.wait; return firstRead(v, today, heavyVisits(v), { later: true }) })
  await resizeAndSettle(page, small)

  // 下の項目から順に試す（注意の分だけ下へ動くと、元の場所には上の項目のボタンが来る。その上の項目をまだ引用していない状態で押すため）
  await openExam(page, v)
  await expectInPanel(page, LATER_TODAY)
  await expect(quoteButton(page, '血圧')).toBeEnabled()
  const places: { item: string; own: string[]; y: number }[] = []
  for (const [item, own] of rows) places.push({ item, own, y: (await quoteButton(page, item).boundingBox())!.y })
  expect(new Set(places.map((p) => p.y)).size, '項目ごとに別の行のボタンを見つけられない').toBe(6)
  for (const { item, own } of places.sort((a, b) => b.y - a.y)) {
    read = gate()
    await openExam(page, v)
    const target = quoteButton(page, item)
    await expect(target).toBeEnabled()
    await target.scrollIntoViewIfNeeded()
    let box = await target.boundingBox()
    await expect.poll(async () => { const last = box; box = await target.boundingBox(); return JSON.stringify(last) === JSON.stringify(box) }, { message: `${item} の位置が落ち着かない` }).toBe(true)
    expect(await panelText(page), '読みが届く前に13の注意が出ている').not.toContain('この受付より後の受付があります')
    const before = await quotedSources(page, v)
    await page.mouse.move(box!.x + box!.width / 2, box!.y + box!.height / 2)
    const shown = page.waitForFunction(() => document.body.textContent?.includes('この受付より後の受付があります') === true, undefined, { polling: 'raf' })
    read.open()
    await shown
    await page.mouse.down()
    await page.mouse.up()
    await page.waitForTimeout(1500) // 引用の保存が届くまで。押下が捨てられたとき（何も増えない）は待つ印がない
    const added = (await quotedSources(page, v)).filter((id) => !before.includes(id))
    expect(added.filter((id) => !own.includes(id)), `${item} を押したのに、別の項目が引用された`).toEqual([])

    await referencePanel(page).evaluate((el) => {
      for (let p: Element | null = el; p !== null; p = p.parentElement) p.scrollTop = 0
    })
    await expectAllSeen(page, { '13 の注意': LATER_TODAY, 予診の最初の値: '138/82' }, `${item} を押した後の、面の先頭`)
    // 押下が捨てられていても、もう一度押せば狙った項目が引用できる
    if (added.length === 0) await quoteButton(page, item).click()
    await expect.poll(() => quotedSources(page, v), { message: `${item} を引用できない` }).toEqual(expect.arrayContaining([...own]))
  }
})

test("PV-5（最初の読みだけ。読み直し・続き・版の読みは画面の試験）・HZ-006・#1364 受入条件4：P1 の最初の読みが遅れている間に同じ読みの P1' を開くと、後から届いた P1 の処方・記録は出ず、P1' のものだけが出る", async ({ page }) => {
  test.setTimeout(240_000)
  page.setDefaultTimeout(20_000)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const kana = uniqueKana()
  const p1 = await prepareVisit(page, '架空 春子', '1958-03-14', kana)
  const p1dash = await prepareVisit(page, '架空 晴子', '1961-07-02', kana)
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  const today = await todayOf(page, p1)
  const held = gate()
  const arrived = gate()
  let asked = 0
  await fake(page, p1, async () => { asked++; await held.wait; setTimeout(arrived.open, 300); return firstRead(p1, today, [visit(p1, 'v-p1', LAST, 1, { plan: '架空の計画（春子）' })]) })
  await fake(page, p1dash, async () => firstRead(p1dash, today, [visit(p1dash, 'v-p1dash', OLDER, 1, { plan: '架空の計画（晴子）' })]))
  await openExam(page, p1)
  await expect.poll(() => asked, { message: 'P1 の読みが送られない' }).toBeGreaterThan(0)
  await openExam(page, p1dash)
  await expectInPanel(page, '架空の計画（晴子）')
  held.open()
  await arrived.wait
  for (const open of [openToday, openPast]) {
    await open(page)
    await expectInPanel(page, '架空の計画（晴子）')
    const text = await panelText(page)
    expect(text).not.toContain('春子')
    expect(text).not.toContain('2026/11/14')
  }
})

/** 同じ患者の受付が2つあるとき、その受付の診察画面を開き、previous-visits の本物の応答を返す。 */
async function openVisitOf(page: Page, v: Visit): Promise<Json> {
  for (const i of [0, 1]) {
    await button(nav(page), '受付一覧').click()
    await expect(rowOf(page, v)).toHaveCount(2)
    const answered = page.waitForResponse((r) => /\/api\/encounters\/[^/]+\/previous-visits$/.test(new URL(r.url()).pathname))
    await rowOf(page, v).nth(i).click()
    await rowOf(page, v).nth(i).press('Enter')
    const response = await answered
    if (response.url().includes(v.encounterId)) {
      expect(response.status()).toBe(200)
      return (await response.json()) as Json
    }
  }
  throw new Error('その受付の行が一覧にない')
}

test('PV-1（同じ日の先の受付の記録だけ。前の日の受付は API の試験と画面の試験）・PV-20・#1364 受入条件1：本物のサーバーで、後の受付からは「本日 先の受付」の記録が読め、先の受付からは13の注意だけが出て、後の受付の中身は応答にも画面にも出ない', async ({ page }) => {
  await sameDay(page, 240_000)
  page.setDefaultTimeout(20_000)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const early = await prepareVisit(page, '架空 春子', '1958-03-14', uniqueKana())
  const late: Visit = { ...early, encounterId: await addEncounter(page, early.patientId, true) }
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  for (const [v, name] of [[early, '架空の先の受付'], [late, '架空の後の受付']] as const) {
    await startExamination(page, v)
    await physicianRecord(page, v, soap(name))
  }
  const acceptedAt = String((await apiOk(page, 'GET', `/api/encounters/${early.encounterId}`)).acceptedAt)

  const real = await openVisitOf(page, late)
  await expectInPanel(page, `記録　本日 先の受付（${hhmm(acceptedAt)} 糖尿病内科）`)
  await expectInPanel(page, '架空の先の受付の計画')
  expect(await panelText(page)).not.toContain('この受付より後の受付があります')
  // 差し替えた応答の項目名が、本物の応答にすべてある
  const wanted = firstRead(late, String(real.serviceDate), [visit(late, 'x', LAST, 1)])
  expect(Object.keys(real)).toEqual(expect.arrayContaining(Object.keys(wanted)))
  const realVisit = (real.visits as Json[])[0]!
  const wantedVisit = (wanted.visits as Json[])[0]!
  expect(Object.keys(realVisit)).toEqual(expect.arrayContaining(Object.keys(wantedVisit)))
  expect(Object.keys((realVisit.records as Json[])[0]!)).toEqual(expect.arrayContaining(Object.keys((wantedVisit.records as Json[])[0]!)))

  const fromEarly = await openVisitOf(page, early)
  expect(fromEarly.hasLaterVisits).toBe(true)
  expect(JSON.stringify(fromEarly)).not.toContain('架空の後の受付')
  expect(JSON.stringify(fromEarly)).not.toContain(late.encounterId)
  for (const open of [openToday, openPast]) {
    await open(page)
    await expectInPanel(page, LATER_TODAY)
    expect(await panelText(page)).not.toContain('架空の後の受付')
  }
  // 権限：医事職員が同じ口を直接呼んでも読めない（画面で隠すだけにしない）
  await logout(page)
  await loginByScreen(page, 'dev-clerk')
  const refused = await api(page, 'GET', `/api/encounters/${late.encounterId}/previous-visits`)
  expect(refused.status).toBe(403)
  expect(JSON.stringify(refused.json)).not.toContain('架空の先の受付')
})

// ---------- 知らせが面の中に見えること（実装の PR #1459 の画面の確認 U1・U2。実装者が足した） ----------

/** 記録の版（今の口 /api/records/{id}/versions の形）。取消されていれば voiding が入る。 */
const recordVersionsOf = (v: Visit, voided: boolean): Json => ({
  patientId: v.patientId, encounterId: 'v-last', recordId: 'r-v-last', recordType: 'physician_soap', author: writer, addenda: [], nutrition: null,
  voiding: voided ? { voidedAt: new Date().toISOString(), voidedBy: writer, reason: '架空の取消の理由' } : null,
  versions: [2, 1].map((n) => ({
    versionId: `r-v-last-v${n}`, versionNumber: n, status: n === 2 ? 'current' : 'superseded', supersededByVersionId: n === 1 ? 'r-v-last-v2' : null, finalizedAt: at(LAST, `11:0${n}`), finalizedBy: writer,
    correctionReason: n === 1 ? null : '架空の訂正の理由', clinicalAt: at(LAST, '09:50'),
  })),
})
const cancelledRx = (v: Visit): Json => ({ ...versionsOf(v), cancellation: { cancelledVersionNumber: 2, cancelledAt: new Date().toISOString(), cancelledBy: writer, cause: 'mixup', reason: '架空の取消の理由' } })

test('PV-30（1366×660・1366×768。本日の問診なし）・#1364 受入条件3：前回の処方・記録で［古い版を見る］を押し、読んだ後の取消・読みの失敗が分かったとき、知らせの全文・［読み直す］・押したボタンが、2つのタブのどちらでも面の中に見える。古い版の一覧が開けば、最初の版の行が見える', async ({ page }) => {
  test.setTimeout(300_000)
  const v = await heavyPatient(page)
  const today = await todayOf(page, v)
  await fake(page, v, async () => firstRead(v, today, heavyVisits(v)))
  let reply: 'cancelled' | 'broken' | 'listed' = 'cancelled'
  const answer = (route: Route, body: Json) => (reply === 'broken' ? route.fulfill({ status: 500, body: '' }) : route.fulfill({ json: body }))
  await page.route('**/api/prescriptions/x-v-last/versions*', (route) => answer(route, reply === 'cancelled' ? cancelledRx(v) : versionsOf(v)))
  await page.route('**/api/records/r-v-last/versions*', (route) => answer(route, recordVersionsOf(v, reply === 'cancelled')))
  const panel = referencePanel(page)
  for (const size of [small, standard]) {
    await resizeAndSettle(page, size)
    await openExam(page, v)
    for (const [tab, open] of [['本日と前回', openToday], ['前回まで', openPast]] as const) {
      await open(page)
      await expectInPanel(page, planLines[9]!)
      for (const [kind, index, failed] of [['処方', 0, '古い版を読み込めませんでした。［読み直す］を押してください（古い版がないという意味ではありません）。'], ['記録', 1, '版の一覧を読み込めませんでした。']] as const) {
        for (reply of ['cancelled', 'broken', 'listed'] as const) {
          const when = `${size.width}×${size.height}・${tab}・${kind}・${reply}`
          const old = button(panel, /^古い版を見る$/).nth(index)
          // 押したボタンを、面の下の端に置く（知らせが面の外に出やすい位置）
          await old.evaluate((el) => el.scrollIntoView({ block: 'end' }))
          await old.click()
          const close = button(panel, /^古い版を閉じる$/)
          if (reply === 'listed') {
            const row = panel.getByRole('list', { name: '版の一覧（新しい順）' }).getByRole('listitem').first()
            await expect(row).toBeVisible()
            expect.soft(await hiddenBecause(row), `${when}：最初の版の行が見えない`).toBeNull()
          } else {
            const text = reply === 'cancelled' ? `この${kind}は、読んだ後に取消か訂正がされています。［読み直す］を押してください。` : failed
            await expectInPanel(page, text)
            const named = panel.locator('div').filter({ hasText: text }).filter({ has: page.getByRole('button', { name: '読み直す', exact: true }) }).last().getByRole('button', { name: '読み直す', exact: true })
            expect.soft(await unseen(panel, text), `${when}：知らせの全文が見えない`).toBeNull()
            expect.soft(await hiddenBecause(named), `${when}：知らせの［読み直す］が見えない`).toBeNull()
            expect.soft(await hiddenBecause(close), `${when}：押したボタンが見えない`).toBeNull()
            // フォーカスの印（ボタンの外側の線）の下が、面の端で切れない
            const room = await named.evaluate((el) => {
              const s = getComputedStyle(document.documentElement)
              const ring = parseFloat(s.getPropertyValue('--zero-focus-width')) + parseFloat(s.getPropertyValue('--zero-focus-offset'))
              return el.closest('[role="tabpanel"]')!.getBoundingClientRect().bottom - el.getBoundingClientRect().bottom - ring
            })
            expect.soft(room, `${when}：［読み直す］のフォーカスの印が切れる`).toBeGreaterThanOrEqual(0)
          }
          await close.click()
        }
      }
    }
  }
})

test('PV-30（操作の後のフォーカス。1366×660。本日の問診なし）・#1364 受入条件3：「読んだ後に取消か訂正」の知らせの［読み直す］を押すと、読み直しの成功でも失敗でも、フォーカスは同じタブの先頭の［読み直す］にあり、面の中に見える（「本日と前回」「前回まで」×処方・記録×マウス・Enter、本日 先の受付）', async ({ page }) => {
  test.setTimeout(300_000)
  const v = await heavyPatient(page)
  const today = await todayOf(page, v)
  const NEW_PLAN = '架空の読み直した計画'
  /** 読み直した後の受診：処方も記録も第3版に替わっている（開いていた知らせは、行ごと消える）。 */
  const replaced = (visitOf: Json): Json => ({
    ...visitOf,
    records: (visitOf.records as Json[]).map((r) => ({ ...r, versionId: 'r-v-last-v3', versionNumber: 3, plan: NEW_PLAN })),
    prescriptions: (visitOf.prescriptions as Json[]).map((x) => ({ ...x, versionId: 'x-v-last-v3', versionNumber: 3 })),
  })
  let early = false
  let reply: 'first' | 'replaced' | 'broken' = 'first'
  await fake(page, v, async () => {
    if (reply === 'broken') return null
    const last = visit(v, 'v-last', early ? today : LAST, early ? 1 : 8)
    const body = firstRead(v, today, [reply === 'replaced' ? replaced(last) : last])
    const none = { serviceDate: null, encounterIds: [] }
    return early ? { ...body, previous: { visit: none, records: { ...none, skippedEncounterCount: 0 }, prescriptions: { ...none, skippedEncounterCount: 0 } } } : body
  })
  await page.route('**/api/prescriptions/x-v-last/versions*', (route) => route.fulfill({ json: cancelledRx(v) }))
  await page.route('**/api/records/r-v-last/versions*', (route) => route.fulfill({ json: recordVersionsOf(v, true) }))
  const panel = referencePanel(page)
  const head = panel.locator('p').filter({ hasText: '時点の内容' }).getByRole('button', { name: '読み直す', exact: true })
  await resizeAndSettle(page, small)
  const cases = [
    { tab: '本日と前回', open: openToday, early: false, how: 'マウス' },
    { tab: '本日と前回', open: openToday, early: false, how: 'Enter' },
    { tab: '前回まで', open: openPast, early: false, how: 'マウス' },
    { tab: '前回まで', open: openPast, early: false, how: 'Enter' },
    { tab: '本日と前回（本日 先の受付）', open: openToday, early: true, how: 'マウス' },
  ] as const
  for (const c of cases) {
    for (const [kind, index] of [['処方', 0], ['記録', 1]] as const) {
      const when = `${c.tab}・${kind}・${c.how}`
      early = c.early
      reply = 'first'
      await openExam(page, v)
      await c.open(page)
      await expectInPanel(page, planLines[9]!)
      // 先の受付の中身が届くと予診の下の行が動くので、その後の1秒はマウスの押しを受けない（PV-29）。過ぎてから押す
      if (c.early) await page.waitForTimeout(1_500)
      await button(panel, /^古い版を見る$/).nth(index).click()
      const text = `この${kind}は、読んだ後に取消か訂正がされています。`
      await expectInPanel(page, text)
      const named = panel.locator('div').filter({ hasText: text }).filter({ has: page.getByRole('button', { name: '読み直す', exact: true }) }).last().getByRole('button', { name: '読み直す', exact: true })
      const press = async (): Promise<void> => {
        if (c.how === 'マウス') return named.click()
        await named.focus()
        await page.keyboard.press('Enter')
      }
      // 失敗：知らせは残り、上に「古い表示」の注意が入る
      reply = 'broken'
      await press()
      await expectInPanel(page, '古い表示')
      await expect(head, `${when}・失敗：先頭の［読み直す］にフォーカスがない`).toBeFocused()
      expect.soft(await hiddenBecause(head), `${when}・失敗：フォーカスのある［読み直す］が見えない`).toBeNull()
      // 成功：版が替わり、押したボタンは知らせごと消える
      reply = 'replaced'
      await press()
      await expectInPanel(page, NEW_PLAN)
      expect(await panelText(page)).not.toContain(text)
      await expect(head, `${when}・成功：先頭の［読み直す］にフォーカスがない`).toBeFocused()
      expect.soft(await hiddenBecause(head), `${when}・成功：フォーカスのある［読み直す］が見えない`).toBeNull()
    }
  }
})

test('PV-31（1366×660・1366×768。本日の問診なし）・#1364 受入条件2：面の下の端で［これより前の受診を出す］を押して失敗したとき、知らせの全文と、名指しするボタンが同時に見える。もう一度失敗しても同じ', async ({ page }) => {
  test.setTimeout(240_000)
  const v = await heavyPatient(page)
  const today = await todayOf(page, v)
  let asked = 0
  await fake(page, v, async (url) => {
    if (!url.searchParams.has('before')) return firstRead(v, today, heavyVisits(v), { nextBefore: 'v-older' })
    asked++
    return null
  })
  const panel = referencePanel(page)
  const more = button(panel, /^これより前の受診を出す$/)
  const text = 'これより前の受診を読み込めませんでした。まだ続きがあります。もう一度［これより前の受診を出す］を押してください。'
  for (const size of [small, standard]) {
    await resizeAndSettle(page, size)
    await openExam(page, v)
    await openPast(page)
    await expect(more).toBeVisible()
    await more.evaluate((el) => el.scrollIntoView({ block: 'end' }))
    for (const time of [1, 2]) {
      const before = asked
      await more.click()
      await expect.poll(() => asked).toBe(before + 1)
      await expectInPanel(page, text)
      const when = `${size.width}×${size.height}・${time}回目`
      expect.soft(await unseen(panel, text), `${when}：知らせの全文が見えない`).toBeNull()
      expect.soft(await hiddenBecause(more), `${when}：［これより前の受診を出す］が見えない`).toBeNull()
      await expect(more).toBeFocused()
    }
  }
})
