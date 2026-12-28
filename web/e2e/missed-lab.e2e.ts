// 検査漏れの作業の画面（#562 M5-08、リスクA。docs/specs/missed-lab-follow-up.md 12.11 の V-15・V-16・V-17、experience-design.md 7節）の通し試験。
// 実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。1366×768 と 1366×660 で、決めた項目が「全部」見えるかを項目ごとに測る。
// 開発用のアプリには継続管理の連携元の構成がない（CareSupport:Sources。架空の連携元に入れる道具もまだない）ので、
// ログインと画面は本物のアプリを使い、/api/care の応答だけをブラウザの中で差し替える（reception-first-view.e2e.ts と同じ形。応答の項目は設計メモ 7.2）。
// したがって、この試験は見える範囲だけを確かめる。抽出と API の中身は tests/Zero.Api.Tests の Issue562*、文の場合分けは web/src/care/missedLab.acceptance.test.tsx。
// 「見える」は、文字の全部の行が、画面の中・切り取る祖先（スクロールする区画）の中に入り、上に何も重なっていないこと（1px までのずれは許す）。
// ヘッドレスの Chromium はスクロールバーを描かないので、縦のスクロールバーが幅を取る場合はここでは確かめない（画面の確認で見る）。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e missed-lab
import type { Locator, Page, Route } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { cellsOverflowing } from './support/cells.ts'
import { loginByScreen, type DevUserId } from './support/devApp.ts'
import { layoutSettled, resizeAndSettle } from './support/layout.ts'
import { namesHiddenGoingUp } from './support/rowNames.ts'
import { expectSeen, hiddenBecause } from './support/visible.ts'
import { button, main, nav, openPatient, physicianRecord, prepareVisit, sameDay, soap, staffPage, startExamination, uniqueKana } from './support/nutrition.ts'

type Json = Record<string, unknown>

const LAB = 'missed_lab_follow_up'
const VISIT = 'missed_visit_follow_up'
const sizes = [
  { width: 1366, height: 768 },
  { width: 1366, height: 660 },
] as const

// ---- 架空のデータ。患者は氏名9字・カナ15字（最も長い形） ----

const key = (value: string): Json => ({ system: 'https://example.invalid/sid', value })
function patient(number: string, name: string, kana: string, over: Json = {}): Json {
  return { patientKey: key(number), readable: true, unreadableReason: null, name, kana, birthDate: '1951-06-15', age: 75, gender: 'female', sourceState: 'readable', ...over }
}
const longName = patient('0056201', '架空川原　美知恵莉', 'カクウガワ　ジュンイチロウエモ')
const assignee: Json = { staffId: 'st-b', displayName: '架空 美咲', valid: true, isCurrentUser: false }

const reason = (day: string, elapsed: number): Json => ({ text: `検査の日（${day}）から${elapsed}日たって、結び付いた結果がない（14日以上の条件）` })
const order = (over: Json = {}): Json => ({
  orderedOn: '2026-11-25', due: 'dated', basisDate: '2026-11-25', elapsedDays: 28, state: 'no_result', coverage: 'in_task', linkedCollectedOn: null, ...over,
})
const uncovered = order({ orderedOn: '2026-12-02', basisDate: '2026-12-02', elapsedDays: 21, coverage: 'uncovered' })
const unknownOrder = order({ orderedOn: null, due: null, basisDate: '2025-11-10', elapsedDays: null, state: 'unknown' })
const notYetVisited = order({ orderedOn: '2026-12-01', due: 'next_visit', basisDate: null, elapsedDays: null })

function labTask(over: Json = {}): Json {
  return {
    taskId: 't-lab', version: 5, kind: LAB, status: 'open', patient: longName, triggers: [reason('2026/11/25', 28)],
    lastVisitDate: '2026-11-25', lastAppointment: null, assignee: null, contactCount: 1, lastContactResult: 'not_reached',
    matchState: 'matching', matchStateText: 'この作業の理由にない、結果のない指示がほかに1件ある', matchStateAsOf: '2026-12-22', createdAt: '2026-12-10T00:00:00Z',
    labReasonsResolved: false, uncoveredOrderCount: 1, otherOpenTasks: [{ taskId: 't-visit', kind: VISIT, assignee }],
    phone: '000-0000-0002', serverToday: '2026-12-23',
    appointments: [{ appointmentRef: 'ap-1', date: '2026-12-28', start: '2026-12-28T10:00:00+09:00', status: 'booked', cancelReason: null }],
    assignments: [],
    contacts: [{ attemptId: 'at-1', attemptedAt: '2026-12-10T05:05:00Z', method: 'phone', result: 'not_reached', note: '折り返しを依頼', recordedAt: '2026-12-10T05:06:00Z', recordedBy: { staffId: 'st-b', displayName: '架空 美咲' }, retraction: null }],
    enrollment: { enrollmentId: 'en-1', version: 7, status: 'active', primaryStaff: { staffId: 'st-b', displayName: '架空 美咲' } },
    outcome: null, closedAt: null, closedBy: null, closeNote: null,
    labReadable: true, labUnreadableReason: null, labOrders: [order(), uncovered], resultsWithoutOrderCount: 1, ...over,
  }
}
function visitTask(over: Json = {}): Json {
  return {
    ...labTask(), taskId: 't-visit', kind: VISIT, assignee, triggers: [{ text: '最後の受診（2026/11/25）から28日（14日以上の条件）' }],
    matchStateText: null, labReasonsResolved: null, uncoveredOrderCount: null, otherOpenTasks: [{ taskId: 't-lab', kind: LAB, assignee: null }],
    labReadable: null, labUnreadableReason: null, labOrders: null, resultsWithoutOrderCount: null, ...over,
  }
}

/** 一覧の「最後の予定」（項目は CareReadEndpoints.cs の lastAppointment）。 */
const lastAppointment = (date: string, status: string): Json => ({ appointmentRef: `ap-${date}`, date, start: `${date}T10:00:00+09:00`, status, cancelReason: null, fulfilledWithoutVisit: false })
const nurse: Json = { staffId: 'st-n', displayName: '架空 看護師', valid: true, isCurrentUser: false }

/**
 * 氏名・カナの長い患者、2種類の作業を持つ患者、注意の印の行が、上の3行にある日（12.11 の V-15 の「確かめる状態」）。
 * 日付と曜日のある最後の予定と、隣の「担当」の文字（担当なし・氏名）も上の2行に、括弧書きの「予定なし（400日以内）」と氏名を3行目に置く（PR #1076 の画面の確認の M1）。
 */
function busyList(): Json[] {
  const dropped = labTask({
    taskId: 't-3', patient: patient('0056202', '架空　次郎', 'カクウ　ジロウ'), otherOpenTasks: [], assignee: nurse, matchState: 'no_longer_matching',
    matchStateText: 'この作業の指示は条件に当たらなくなったが、結果のないものがある（受診の取り消しか、日数の設定の変更）。この作業の理由にない、結果のない指示がほかに1件ある',
  })
  const rest = Array.from({ length: 6 }, (_, i) => visitTask({ taskId: `t-r${i}`, patient: patient(`005621${i}`, `試験　患者${i}`, `シケン　カンジャ${'アイウエオカ'[i]}`), otherOpenTasks: [] }))
  return [labTask({ lastAppointment: lastAppointment('2026-12-31', 'booked') }), visitTask({ lastAppointment: lastAppointment('2026-12-31', 'booked'), assignee: nurse }), dropped, ...rest]
}

/** 抽出の条件。項目・符号・文は CareReadEndpoints.cs の写し（符号が違うと、画面は「拾えない漏れの1行」を例のない短い文にする）。 */
const conditions: { kind: string; name: string; inUse: boolean; days: number | null; source: string; text: string }[] = [
  { kind: 'appointment_overdue', name: '予定の超過', inUse: false, days: null, source: 'stored', text: '使っていない' },
  { kind: 'since_last_visit', name: '最終受診からの期間', inUse: true, days: 14, source: 'stored', text: '最後の受診から14日以上たち、先の予定がない（400日以内に受診がなければすぐ拾う。今日来る患者は除く）' },
  { kind: 'lab_order_without_result', name: '検査の結果なし', inUse: true, days: 14, source: 'stored', text: '検査の日から14日以上たっても、指示に結び付いた結果がない' },
]
/** 上の2つの条件を使うときの、拾えない漏れの1行の全体（12.3 の表の1行目）。 */
const limitationText = 'ここに出ない漏れもあります（別の用件の受診や予約がある患者、次の受診がまだない検査の指示、一部だけ届いた結果など）'

type Server = { items?: Json[]; detail?: Json; repick?: number; close?: { status: number; body: Json } }

async function serveCare(page: Page, server: Server): Promise<void> {
  const items = server.items ?? busyList()
  const reply = (route: Route, body: unknown, status = 200) =>
    route.fulfill({ status, contentType: status >= 400 ? 'application/problem+json' : 'application/json', body: JSON.stringify(body) })
  await page.route('**/api/care/**', async (route) => {
    const url = new URL(route.request().url())
    const path = url.pathname
    const method = route.request().method()
    if (path.endsWith('/conditions')) {
      return reply(route, {
        sourceKind: 'zero', repickAfterCloseDays: server.repick ?? null,
        conditions,
        limitations: Array.from({ length: 10 }, (_, i) => `拾えない漏れの説明の文${i + 1}：別の用件の受診や、次の受診がまだない検査の指示などは、この一覧に出ません`),
        enrollmentsToCheckCount: 2,
      })
    }
    if (path.endsWith('/extraction-runs') && method === 'POST') return reply(route, { runId: 'r-1', outcome: 'completed' })
    if (path.endsWith('/staff-candidates')) return reply(route, { items: [] })
    if (path.endsWith('/close') && server.close !== undefined) return reply(route, server.close.body, server.close.status)
    if (path.endsWith('/tasks')) {
      const toCheck = { enrollmentId: 'en-9', version: 1, patientKey: key('0056299'), state: 'not_found', stateText: '連携元で患者が見つからない', sinceDate: '2026-12-21', startedAt: '2026-06-01T00:00:00Z', primaryStaff: null, openTasks: [] }
      return reply(route, {
        items, counts: { all: items.length, unassigned: 2, mine: 0 }, stillMatchingAfterClose: [], enrollmentsToCheck: [toCheck],
        lastRun: { runAt: '2026-12-22T09:12:00+09:00' }, ranToday: true,
      })
    }
    const id = /\/tasks\/([^/]+)$/.exec(path)?.[1]
    if (id !== undefined && method === 'GET') return reply(route, id === 't-lab' ? (server.detail ?? labTask()) : (items.find((t) => t.taskId === id) ?? visitTask()))
    return reply(route, { type: 'urn:zero:problem:not-found', title: 'x', status: 404 }, 404)
  })
}

async function openList(page: Page, user: DevUserId, server: Server): Promise<Locator> {
  await serveCare(page, server)
  await page.goto('/')
  await loginByScreen(page, user)
  await page.getByRole('navigation', { name: '業務の行き先' }).getByRole('button', { name: '継続管理（対応候補）' }).click()
  const table = page.getByRole('table', { name: /開いている作業/ })
  await expect(table.locator('tbody tr').first()).toBeVisible()
  return table
}

/** K1 の先頭の行（検査の結果なしの作業）を開く。 */
async function openLabTask(page: Page, user: DevUserId, server: Server): Promise<void> {
  const table = await openList(page, user, server)
  await table.locator('tbody tr').first().press('Enter')
  await expect(page.getByRole('region', { name: 'この作業の患者' })).toBeVisible()
  await expect(page.getByRole('heading', { name: /検査の結果がない指示の対応/ })).toBeVisible()
}

// ---- V-15：K1 ----

for (const { size, rows } of [
  { size: sizes[0], rows: 3 },
  { size: sizes[1], rows: 2 },
]) {
  test(`V-15：K1 を開いた直後、${size.width}×${size.height} で、条件の3つ・拾えない漏れの1行・2つの欄の件数・絞り込みの件数・表の${rows}行以上が見える（看護師）`, async ({ page }) => {
    await page.setViewportSize(size)
    const table = await openList(page, 'dev-nurse', {})
    const filters = page.getByRole('group', { name: '絞り込み' })
    await expectSeen([
      ...conditions.map((c, i): [string, Locator] => [`条件${i + 1}`, page.getByText(`${c.name}：${c.text}`, { exact: true })]),
      ['拾えない漏れの1行', page.getByText(limitationText, { exact: true })],
      ['台帳の要確認の件数', page.getByText(/^台帳の要確認\s*1件$/)],
      ['閉じた後もの件数', page.getByText(/^閉じた後も残っている患者\s*0件$/)],
      ['絞り込みの件数（すべて）', filters.getByText('9件', { exact: true })],
      ['絞り込みの件数（担当なし）', filters.getByText('2件', { exact: true })],
      ['絞り込みの件数（自分の担当）', filters.getByText('0件', { exact: true })],
    ])

    // 上から続けて入りきった行の数。行の3行目（もう一方の作業）・注意の印の文まで入っていること
    const body = table.locator('tbody tr')
    const seen = await body.evaluateAll((trs) => {
      const owner = trs[0]?.closest('table') ?? null
      const head = owner?.tHead?.getBoundingClientRect().bottom ?? 0
      let bottom = window.innerHeight
      for (let n = owner?.parentElement ?? null; n !== null; n = n.parentElement) {
        if (getComputedStyle(n).overflowY !== 'visible') bottom = Math.min(bottom, n.getBoundingClientRect().bottom)
      }
      let count = 0
      for (const tr of trs) {
        const r = tr.getBoundingClientRect()
        if (r.top < head - 1 || r.bottom > bottom + 1) break
        count++
      }
      return count
    })
    expect.soft(seen, '入りきった行の数').toBeGreaterThanOrEqual(rows)
    // 測ったデータが「確かめる状態」のとおりか（短いデータで通っていないこと）
    await expect(body.nth(0)).toContainText('架空川原')
    await expect(body.nth(0)).toContainText('ほかに開いている作業：受診中断')
    await expect(body.nth(1)).toContainText('受診中断')
    await expect(body.nth(2)).toContainText('結果のない指示が残っている')
    for (const [row, appointment, owner] of [
      [0, '2026/12/31（木）', '担当なし'],
      [1, '2026/12/31（木）', '架空 看護師'],
      [2, '予定なし（400日以内）', '架空 看護師'],
    ] as const) {
      await expect(body.nth(row).getByRole('cell').nth(3)).toContainText(appointment)
      await expect(body.nth(row).getByRole('cell').nth(4)).toHaveText(owner)
    }
    expect.soft(await cellsOverflowing(body), '列の外へはみ出した文字').toEqual([])
  })
}

test('V-15：K1 の表で、日付と曜日のある最後の予定・担当・括弧書きの文字が、画面の幅 1366〜1920 のどれでも隣の列に重ならない（看護師）', async ({ page }) => {
  await page.setViewportSize({ width: 1366, height: 768 })
  const items = busyList()
  // どの行も受診・予定がない（括弧書きの長い文が2つの列に出る）、来院せず・取り消しの予定、無効の担当も混ぜる
  Object.assign(items[3] as Json, { lastVisitDate: null, lastAppointment: null, assignee: nurse })
  Object.assign(items[4] as Json, { lastAppointment: lastAppointment('2026-11-30', 'noshow'), assignee: { ...nurse, valid: false } })
  Object.assign(items[5] as Json, { lastAppointment: { ...lastAppointment('2026-11-30', 'fulfilled'), fulfilledWithoutVisit: true }, assignee: null })
  Object.assign(items[6] as Json, { lastAppointment: lastAppointment('2026-11-30', 'entered-in-error'), assignee: nurse })
  const table = await openList(page, 'dev-nurse', { items })
  for (const width of [1366, 1440, 1536, 1600, 1680, 1920]) {
    await resizeAndSettle(page, { width, height: 768 })
    expect.soft(await cellsOverflowing(table.locator('tbody tr')), `幅 ${width}`).toEqual([])
  }
})

for (const size of sizes) {
  test(`V-15：K1 の［説明を見る］を押すと、${size.width}×${size.height} で、説明の見出しと最初の文の全部が見え、フォーカスは見出しに移る（看護師）`, async ({ page }) => {
    await page.setViewportSize(size)
    await openList(page, 'dev-nurse', {})
    await page.getByRole('button', { name: /^説明を見る/ }).click()
    const heading = page.getByRole('heading', { name: /^拾えない患者・指示と/ })
    await expect(heading).toBeFocused()
    await expectSeen([
      ['説明の見出し', heading],
      ['説明の1つ目', page.getByText(/^拾えない漏れの説明の文1：/)],
      ['説明の最後', page.getByText(/^拾えない漏れの説明の文10：/)],
    ])
  })
}

// ---- V-16：K2 ----

for (const size of sizes) {
  for (const [role, user] of [
    ['看護師', 'dev-nurse'],
    ['医事職員', 'dev-clerk'],
  ] as const) {
    test(`V-16：K2 を開いた直後、${size.width}×${size.height} で、作業の患者・もう一方の作業・見出し・操作・連絡する前に確かめることの3項目が見え、最後まで送っても作業の患者が見える（${role}）`, async ({ page }) => {
      await page.setViewportSize(size)
      await openLabTask(page, user, {})
      const header = page.getByRole('region', { name: 'この作業の患者' })
      const identity: [string, Locator][] = [
        ['患者ID', header.getByText(/^0056201$/)],
        ['氏名', header.getByText(/^架空川原\s美知恵莉$/)],
        ['生年月日と年齢', header.getByText(/1951\/06\/15.*\d+歳/).last()],
        ['もう一方の作業', header.getByText(/ほかに開いている作業：受診中断/).last()],
        ['もう一方の作業を開く', header.getByRole('button', { name: '受診中断の作業を開く' })],
      ]
      const before = page.getByRole('region', { name: '患者に連絡する前に確かめること' })
      await expectSeen([
        ...identity,
        ['見出し', page.getByRole('heading', { name: /検査の結果がない指示の対応/ })],
        ...['作業を閉じる', '作業を取り消す', '連絡を記録する'].map((name): [string, Locator] => [`操作［${name}］`, page.getByRole('button', { name: new RegExp(`^${name}`) })]),
        ['項目1（照合できなかった結果）', before.getByText(/「照合できなかった結果」の一覧/).last()],
        ['項目2（指示を選ばずに結び付けた結果）', before.getByText(/この患者に結び付いているが、指示に結び付いていない結果です/).last()],
        ['項目3（指示の中身）', before.getByText(role === '看護師' ? /検査の名前と、この患者への指示で合っているか/ : /検査の名前はこの画面に出ません/).last()],
      ])

      const orders = page.getByRole('heading', { name: /閉じた理由|担当と引継ぎの履歴/ }).last()
      await orders.scrollIntoViewIfNeeded()
      await page.mouse.move(size.width / 2, size.height / 2)
      await page.mouse.wheel(0, 5000)
      await page.waitForTimeout(200)
      await expectSeen(identity)
    })
  }
}

// PR #1282 の動作確認 R1 の直しに、開発担当が足した試験。印刷の結果の知らせを上に留めるのは過去の記録の画面だけにし、同じ所に留まる「この作業の患者」を隠さない。
test('V-16・HZ-006（遅れて届いた印刷の結果の知らせが出たまま）：知らせを閉じずに K2 を開き、最後まで送っても、作業の患者が見える（医師。1366×768 と 1366×660）', async ({ browser, page }) => {
  await sameDay(page, 120_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const doctor = await staffPage(browser, 'dev-doctor')
  const m = doctor.page
  const v = await prepareVisit(clerk.page, '架空 印刷次郎', '1964-07-08', uniqueKana())
  await clerk.close()
  await startExamination(m, v)
  await physicianRecord(m, v, soap('医師'))
  await serveCare(m, {})

  // 印刷の応答を待つ間に窓を閉じ、結果の知らせを出す
  await openPatient(m, v)
  await button(nav(m), /^過去の記録/).click()
  await main(m).getByRole('article').first().getByRole('button', { name: /版/ }).first().click()
  await m.getByRole('region', { name: /^版の一覧/ }).getByRole('row').filter({ hasText: '第1版' }).getByRole('button', { name: 'この版を開く' }).click()
  await button(m, 'この版を印刷する').click()
  const dialog = m.getByRole('dialog')
  await dialog.getByRole('radio', { name: /^紹介・情報提供/ }).check()
  let release: () => void = () => undefined
  const gate = new Promise<void>((resolve) => (release = resolve))
  await m.route(/\/prints$/, async (route) => {
    await gate
    await route.abort('connectionfailed')
  })
  await button(dialog, '印刷する').click()
  await button(dialog, '閉じる').click()
  await expect(dialog).toHaveCount(0)
  release()
  const notice = m.getByText(/記録の版の印刷の結果を、?画面に出しませんでした。/)
  await expect(notice).toBeVisible()

  for (const size of sizes) {
    await resizeAndSettle(m, size)
    await button(nav(m), '継続管理（対応候補）').click()
    await m.getByRole('table', { name: /開いている作業/ }).locator('tbody tr').first().press('Enter')
    const header = m.getByRole('region', { name: 'この作業の患者' })
    await expect(header).toBeVisible()
    await expect(notice, '場面：知らせが出たまま').toHaveCount(1)
    const last = m.getByRole('heading', { name: /閉じた理由|担当と引継ぎの履歴/ }).last()
    await last.scrollIntoViewIfNeeded()
    await m.mouse.move(size.width / 2, size.height / 2)
    await m.mouse.wheel(0, 5000)
    // 送るのは、節を入れた区画（#825 から、本体の全体でなく作業の詳細の中の区画がスクロールする）
    const pane = () =>
      last.evaluate((heading) => {
        let el = heading.parentElement as HTMLElement
        while (el.parentElement !== null && getComputedStyle(el).overflowY !== 'auto') el = el.parentElement
        return { left: el.scrollHeight - el.clientHeight - el.scrollTop, top: el.scrollTop }
      })
    await expect.poll(async () => (await pane()).left, { message: '面を最後まで送った' }).toBeLessThan(2)
    expect((await pane()).top, '場面：面が送られていない').toBeGreaterThan(0)
    await expectSeen([
      [`${size.width}×${size.height} 患者ID`, header.getByText(/^0056201$/)],
      [`${size.width}×${size.height} 氏名`, header.getByText(/^架空川原\s美知恵莉$/)],
      [`${size.width}×${size.height} 生年月日と年齢`, header.getByText(/1951\/06\/15.*\d+歳/).last()],
    ])
  }
  await doctor.close()
})

// PR #1349 の画面の確認の U1・U2 の直しに、開発担当が足した2種類の試験（K1 の列の見出しと、K4 の日・時刻の誤り）。
for (const size of sizes) {
  test(`#825・HZ-010（K1 で ↑ で戻る）：最後の行まで送ってから ↑ で先頭まで戻る間、${size.width}×${size.height} で、選んだ行の氏名が列の見出しに隠れない（同じ読みの2人が隣どうし。看護師）`, async ({ page }) => {
    await page.setViewportSize(size)
    const items = busyList()
    Object.assign(items[4] as Json, { patient: patient('0056221', '架空　夏生', 'カクウ　ナツオ') })
    Object.assign(items[5] as Json, { patient: patient('0056222', '架空　夏男', 'カクウ　ナツオ', { birthDate: '1951-06-16' }) })
    const table = await openList(page, 'dev-nurse', { items })
    expect(await namesHiddenGoingUp(page, table)).toEqual([])
  })
}

test('#825（K4 の日・時刻の誤り）：誤ったまま、マウスで結果や次の欄を押しても、欄を離れたときの誤りの文で押す所が動かず、1回で押したことになり、方法は「電話」のまま（看護師。1366×660）', async ({ page }) => {
  await page.setViewportSize(sizes[1])
  await openLabTask(page, 'dev-nurse', {})
  const open = page.getByRole('button', { name: '連絡を記録する', exact: true })
  const form = page.getByRole('group', { name: /への連絡を記録する/ })
  const date = form.getByLabel(/試みた日/)
  const time = form.getByLabel(/時刻/)
  const phone = form.getByRole('radio', { name: '電話' })
  const result = form.getByRole('radio', { name: 'つながらない' })
  const dateError = form.getByText('試みた日は 2026/12/22 の形で入れてください。')
  const timeError = form.getByText('時刻は 24時間制の 09:55 の形で入れてください。')
  const cases = [
    { label: '時刻の誤り → 結果', field: time, typed: '25時', error: timeError, target: form.getByText('つながらない', { exact: true }), pressed: () => expect(result).toBeChecked() },
    { label: '日の誤り → 結果', field: date, typed: '12月1日', error: dateError, target: form.getByText('つながらない', { exact: true }), pressed: () => expect(result).toBeChecked() },
    { label: '日の誤り → 時刻の欄', field: date, typed: '12月1日', error: dateError, target: time, pressed: () => expect(time).toBeFocused() },
  ]
  for (const { label, field, typed, error, target, pressed } of cases) {
    await test.step(label, async () => {
      await open.click()
      await expect(date).toBeFocused()
      await expect(phone, '場面：方法の初めの値は「電話」').toBeChecked()
      await field.fill(typed)
      await layoutSettled(page)
      const place = async () => {
        const b = await target.boundingBox()
        return b === null ? null : { x: Math.round(b.x), y: Math.round(b.y) }
      }
      const before = await place()
      await target.hover()
      await page.mouse.down() // ここで欄を離れる
      await expect(error).toBeVisible()
      await layoutSettled(page)
      expect.soft(await place(), `${label}：押す所の位置`).toEqual(before)
      await page.mouse.up()
      await pressed()
      await expect(phone, `${label}：方法`).toBeChecked()
      await expectSeen([[`${label}：誤りの文`, error], [`${label}：［記録する］`, form.getByRole('button', { name: '記録する' })]])
      await form.getByRole('button', { name: 'やめる' }).click()
      await expect(form).toHaveCount(0)
    })
  }
})

// ---- V-17：K6・K7 ----

const dialogOf = (page: Page) => page.getByRole('dialog')

/** 窓のどの時点でも見えていること：患者（患者ID・氏名・生年月日と年齢を、準備した患者の値で）、種類、［やめる］、実行のボタン。K6 では「閉じた後：」の文の全体も。 */
async function expectDialog(page: Page, run: string, extra: [string, Locator][] = []): Promise<void> {
  const dialog = dialogOf(page)
  await expectSeen([
    ['患者ID', dialog.getByText('0056201', { exact: true })],
    ['氏名', dialog.getByText(/^架空川原\s美知恵莉$/)],
    ['生年月日と年齢', dialog.getByText('1951/06/15（満75歳）', { exact: true })],
    ['種類', dialog.getByText('検査の結果なし', { exact: true })],
    ['［やめる］', dialog.getByRole('button', { name: 'やめる' })],
    [`［${run}］`, dialog.getByRole('button', { name: run, exact: true })],
    ...extra,
  ])
}
/** 「閉じた後：」の行。文の全体は、行の要素の文字の全部の行で見る。 */
const afterClose = (page: Page) => dialogOf(page).getByRole('status').filter({ hasText: '閉じた後：' })
/** 閉じ方の並びの、見えている高さ（12.6 の「窓が低いとき」。3行ぶんの 96px 以上）。 */
async function expectChoicesTallEnough(page: Page): Promise<void> {
  const height = await dialogOf(page)
    .getByRole('group', { name: /^閉じ方/ })
    .evaluate((group) => {
      const r = group.getBoundingClientRect()
      let top = Math.max(0, r.top)
      let bottom = Math.min(window.innerHeight, r.bottom)
      for (let n = group.parentElement; n !== null; n = n.parentElement) {
        if (getComputedStyle(n).overflowY === 'visible') continue
        const c = n.getBoundingClientRect()
        top = Math.max(top, c.top)
        bottom = Math.min(bottom, c.bottom)
      }
      return Math.max(0, bottom - top)
    })
  expect.soft(height, '閉じ方の並びの見える高さ').toBeGreaterThanOrEqual(96)
}

for (const size of sizes) {
  const at = `${size.width}×${size.height}`

  test(`V-17：K6 で、${at} の、開いた直後・「その他」・「他院へ移った」と「終える」・422 の後に、患者・種類・閉じた後の文・押せない理由・ボタンが見える（看護師）`, async ({ page }) => {
    await page.setViewportSize(size)
    await openLabTask(page, 'dev-nurse', { close: { status: 422, body: { type: 'urn:zero:problem:outcome-not-allowed', title: 'x', status: 422 } } })
    await page.getByRole('button', { name: /^作業を閉じる/ }).click()
    const dialog = dialogOf(page)
    await test.step('開いた直後', async () => {
      await expectDialog(page, '作業を閉じる', [['閉じた後の文', afterClose(page)]])
      await expect(afterClose(page)).toContainText('この作業の理由にない1件は、次の抽出でも条件に当たれば、新しい作業になります。')
    })
    await test.step('「その他」（メモが必須）を選んだ後', async () => {
      await dialog.getByRole('radio', { name: /その他/ }).check()
      await expectDialog(page, '作業を閉じる', [
        ['閉じた後の文', afterClose(page)],
        ['押せない理由', dialog.getByText(/この閉じ方はメモが要ります/)],
        ['メモの欄', dialog.getByRole('textbox')],
      ])
    })
    await test.step('「他院へ移った」と「終える」を選んだ後', async () => {
      await dialog.getByRole('radio', { name: /他院へ移った/ }).check()
      await dialog.getByRole('radio', { name: '終える', exact: true }).check()
      await expect(afterClose(page)).toContainText('台帳の登録も終えるので、結果のない指示が残っていても拾いません。')
      await expectDialog(page, '作業を閉じる', [['閉じた後の文', afterClose(page)]])
    })
    await test.step('422 の知らせが出た後', async () => {
      await dialog.getByRole('button', { name: '作業を閉じる', exact: true }).click()
      const notice = dialog.getByText(/この閉じ方は、いまの作業の状態では選べません/)
      await expect(notice).toBeAttached()
      await expectDialog(page, '作業を閉じる', [
        ['422 の知らせ', notice],
        ['閉じた後の文', afterClose(page)],
      ])
    })
  })

  test(`V-17：K6 で、${at} の、文が最も長い2つの場面（3つの指示が混じる「予約あり」、拾い直しの日数を使う「その他」）でも全部が見え、閉じ方の並びが96px以上見える（看護師）`, async ({ page }) => {
    await page.setViewportSize(size)
    await openLabTask(page, 'dev-nurse', { repick: 30, detail: labTask({ labOrders: [unknownOrder, notYetVisited, order(), uncovered] }) })
    await page.getByRole('button', { name: /^作業を閉じる/ }).click()
    const dialog = dialogOf(page)
    await test.step('「予約あり」', async () => {
      await dialog.getByRole('radio', { name: /^予約あり/ }).check()
      for (const text of ['確かめられない指示1件は、この後は拾いません。', 'まだ受診がない指示（次回の受診時）1件は、次の受診があるまで拾いません。', 'もう一度拾います'])
        await expect(afterClose(page)).toContainText(text) // 文が最も長い場面になっている
      await expectDialog(page, '作業を閉じる', [['閉じた後の文', afterClose(page)]])
      await expectChoicesTallEnough(page)
    })
    await test.step('「その他」', async () => {
      await dialog.getByRole('radio', { name: /その他/ }).check()
      await expect(afterClose(page)).toContainText('400日を過ぎた指示は、その後も拾いません。')
      await expectDialog(page, '作業を閉じる', [
        ['閉じた後の文', afterClose(page)],
        ['押せない理由', dialog.getByText(/この閉じ方はメモが要ります/)],
        ['メモの欄', dialog.getByRole('textbox')],
      ])
      await expectChoicesTallEnough(page)
    })
  })

  test(`V-17：K7 で、${at} の、開いた直後と「その他」を選んだ後に、患者・種類・ボタンとメモの欄が見える（看護師）`, async ({ page }) => {
    await page.setViewportSize(size)
    await openLabTask(page, 'dev-nurse', { detail: labTask({ labOrders: [unknownOrder, notYetVisited, order(), uncovered] }) })
    await page.getByRole('button', { name: /^作業を取り消す/ }).click()
    await expectDialog(page, '作業を取り消す')
    await dialogOf(page).getByRole('radio', { name: /その他/ }).check()
    await expectDialog(page, '作業を取り消す', [['メモの欄', dialogOf(page).getByRole('textbox')]])
  })
}

// ---- 作業から「照合できなかった結果」を開く（#713。lab-results-import.md 13.5・13.12 の LI-V2、missed-lab-follow-up.md 12.4）。実装者の試験 ----

/** 取り込みの一覧の応答（項目は LabResultsEndpoints.cs の写し）。氏名・検査会社の名前・項目の並びが長い形。 */
const unmatched: Json[] = Array.from({ length: 20 }, (_, i) => ({
  reportId: `r-${i}`, sourceName: '架空臨床検査センター 第二検査所', accessionNo: `K-20261221-${String(5300 + i)}`,
  subject: { name: '架空川原　美知恵莉', nameKana: 'カクウガワ　ジュンイチロウエモ', birthDate: '1951-06-15', sex: 'F', patientNumber: '9900101', orderRef: null },
  collectedOn: '2026-12-21', reportedOn: '2026-12-22', itemNames: Array.from({ length: 12 }, (_x, n) => `架空検査${n + 1}`).join('・'),
  hasUrgentFlag: i < 2, hasAbnormalFlag: true, reason: 'patient-order-mismatch', unlinkedAt: null, importedAt: '2026-12-22T06:20:00Z',
  blockedCorrection: i === 1 ? { latestRejectedAt: '2026-12-22T00:12:00Z', reason: 'identity-changed', count: 1 } : null,
}))

for (const [size, rows] of [[sizes[0], 3], [sizes[1], 2]] as const) {
  test(`LI-V2・LI-V7：作業から開いた「照合できなかった結果」で、${size.width}×${size.height} で、探している患者・件数・${rows}行以上・選んだ行の帯が見え、［作業に戻る］で同じ作業に戻る（看護師）`, async ({ page }) => {
    await page.setViewportSize(size)
    await page.route('**/api/lab-reports/unmatched**', (route) =>
      route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ totalCount: 20, urgentCount: 2, ...(route.request().url().includes('/count') ? {} : { items: unmatched }) }) }))
    await openLabTask(page, 'dev-nurse', {})
    await page.getByRole('main').getByRole('button', { name: '照合できなかった結果を開く' }).click()
    const main = page.getByRole('main')
    await expect(main.getByRole('heading', { name: /^照合できなかった結果/, level: 1 })).toBeVisible()
    const looking = main.getByRole('region', { name: '探している患者' })
    const list = main.getByRole('row').filter({ hasNot: page.getByRole('columnheader') })
    await list.nth(1).click()
    const band = page.getByRole('region', { name: '選んだ行の操作' })
    await expectSeen([
      ['探している患者の氏名', looking.getByText('架空川原　美知恵莉')],
      ['探している患者のカナ', looking.getByText(/カクウガワ　ジュンイチロウエモ/)],
      ['探している患者の生年月日', looking.getByText(/1951\/06\/15/)],
      ['探している患者の患者ID', looking.getByText(/0056201/)],
      ['［作業に戻る］', main.getByRole('button', { name: '作業に戻る' })],
      ['件数', main.getByText(/20件（うち検査会社の緊急の印あり\s*2件）/)],
      ['［患者を選んで結び付ける］', band.getByRole('button', { name: '患者を選んで結び付ける' })],
      ['［報告を開く］', band.getByRole('button', { name: '報告を開く' })],
    ])
    let whole = 0
    for (const row of await list.all()) {
      if ((await hiddenBecause(row)) !== null) break
      whole++
    }
    expect(whole, '入りきった行の数').toBeGreaterThanOrEqual(rows)
    await main.getByRole('button', { name: '作業に戻る' }).click()
    await expect(page.getByRole('region', { name: 'この作業の患者' })).toContainText('架空川原　美知恵莉')
  })
}
