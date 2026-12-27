// #561（M5-07「次回の目安」による抽出、リスクA）の画面の通し試験。実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。
// 確かめるもの：【画面の設計】第2版7節の V-15（足す分）・V-49・V-50 の並び、第3版の差し替え4の V-51 と、メモ・医師の名前・取り除きの理由が画面に出ないこと。
// 1366×768 と 1366×660 で、決めた項目が「全部」見えるかを項目ごとに測る。
// 開発用のアプリには継続管理の連携元の構成がないので、ログインと画面は本物のアプリを使い、/api/care の応答だけをブラウザの中で差し替える（missed-lab.e2e.ts と同じ形）。
// 応答の項目と符号は CareReadEndpoints.cs の写し。したがって、この試験は見える範囲だけを確かめる。
// 抽出と API の中身は tests/Zero.Api.Tests の Issue561*、文の場合分けは web/src/care/nextVisit*.acceptance.test.tsx。
// ヘッドレスの Chromium はスクロールバーを描かないので、縦のスクロールバーが幅を取る場合はここでは確かめない（画面の確認で見る）。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e next-visit-follow-up
import type { Locator, Page, Route } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { loginByScreen, type DevUserId } from './support/devApp.ts'
import { expectSeen } from './support/visible.ts'

type Json = Record<string, unknown>

const VISIT = 'missed_visit_follow_up'
const LAB = 'missed_lab_follow_up'
const sizes = [
  { width: 1366, height: 768 },
  { width: 1366, height: 660 },
] as const
const at = (size: { width: number; height: number }) => `${size.width}×${size.height}`

// ---- 架空のデータ。作業は 12/16 に作り、最後の抽出は 12/25、サーバーの今日も 12/25 ----

function patient(number: string, name: string, kana: string): Json {
  return {
    patientKey: { system: 'https://example.invalid/sid', value: number }, readable: true, unreadableReason: null,
    name, kana, birthDate: '1951-06-15', age: 75, gender: 'female', sourceState: 'readable',
  }
}
/** 氏名9字・カナ15字（最も長い形）。 */
const longName = patient('0056101', '架空川原　美知恵莉', 'カクウガワ　ジュンイチロウエモ')
const staff: Json = { staffId: 'st-b', displayName: '架空 美咲' }
const assignee: Json = { ...staff, valid: true, isCurrentUser: false }

/** 応答に紛れ込んでも、画面に出してはいけないもの（目安のメモ・記録した医師の名前・取り除きの理由）。 */
const secrets: Json = {
  note: '目印メモ壱：架空の目安のメモ', memo: '目印メモ壱：架空の目安のメモ', performer: '目印医師弐', recordedBy: { staffId: 'st-x', displayName: '目印医師弐' },
  statusReason: '目印理由参：架空の取り除きの理由', withdrawnReason: '目印理由参：架空の取り除きの理由',
}
const SECRET = /目印(メモ壱|医師弐|理由参)/

const guide = (over: Json = {}): Json => ({
  readable: true, unreadableReason: null, state: 'unbooked', overdue: true, baseDate: '2026-11-03', targetDate: '2026-12-01', category: 'not_booked', latestVisitAfterBase: '2026-12-18', ...secrets, ...over,
})
const trigger = (condition: string, text: string): Json => ({
  condition, basis: 'x', referenceRef: 'r', referenceDate: '2026-12-01', thresholdDays: 14, elapsedDays: 15, asOfDate: '2026-12-16', text, ...secrets,
})
const guideReason = '次回の目安の日（2026/12/01）から15日たって、目安の後の予約がない（14日以上の条件）'
const threeReasons = [
  trigger('appointment_overdue', '最後の予定の日（2026/11/20）から26日たって、受診がない（14日以上の条件）'),
  trigger('since_last_visit', '最後の受診（2026/11/03）から43日（14日以上の条件）'),
  trigger('next_visit_unbooked', guideReason),
]

/** 3節の印の文。長いほうの2つ。 */
const mark = {
  visited: '作業の後に受診があるが、先の予約がない（次回の目安の日は過ぎたまま）',
  removed: '次回の目安が変わったか、取り除かれた。先の予約がなく、受診が戻ったことも確かめられていない',
  loosened: 'いまの条件には当たらないが、拾った理由が残っている。先の予約がなく、受診が戻ったことも確かめられていない',
}

function task(over: Json = {}): Json {
  return {
    taskId: 't-1', version: 5, kind: VISIT, status: 'open', patient: longName, triggers: [trigger('next_visit_unbooked', guideReason)],
    lastVisitDate: '2026-12-18', lastAppointment: null, assignee, contactCount: 1, lastContactResult: 'not_reached',
    matchState: 'matching', matchStateText: mark.visited, matchStateAsOf: '2026-12-25', visitConfirmable: true, createdAt: '2026-12-16T00:00:00Z',
    labReasonsResolved: null, uncoveredOrderCount: null, otherOpenTasks: [],
    phone: '000-0000-0002', serverToday: '2026-12-25', appointments: [], assignments: [],
    contacts: [{ attemptId: 'at-1', attemptedAt: '2026-12-17T05:05:00Z', method: 'phone', result: 'not_reached', note: '折り返しを依頼', recordedAt: '2026-12-17T05:06:00Z', recordedBy: staff, retraction: null }],
    enrollment: { enrollmentId: 'en-1', version: 7, status: 'active', primaryStaff: staff },
    outcome: null, closedAt: null, closedBy: null, closeNote: null,
    labReadable: null, labUnreadableReason: null, labOrders: null, resultsWithoutOrderCount: null, nextVisitGuide: guide(), ...over,
  }
}

/** 先頭の行は理由が3つ・もう一方の作業あり。2・3行目に、3節の長い印。 */
function busyList(): Json[] {
  const rest = Array.from({ length: 6 }, (_, i) => task({ taskId: `t-r${i}`, patient: patient(`005611${i}`, `試験　患者${i}`, `シケン　カンジャ${'アイウエオカ'[i]}`), matchStateText: null }))
  return [
    task({ triggers: threeReasons, otherOpenTasks: [{ taskId: 't-lab', kind: LAB, assignee }] }),
    task({ taskId: 't-2', patient: patient('0056102', '架空　次郎', 'カクウ　ジロウ'), matchState: 'no_longer_matching', matchStateText: mark.removed, visitConfirmable: false }),
    task({ taskId: 't-3', patient: patient('0056103', '架空　三郎', 'カクウ　サブロウ'), matchStateText: mark.loosened, visitConfirmable: false }),
    ...rest,
  ]
}

/** 4つの条件を全部使う。名前・文・並びは CareReadEndpoints.cs の写し。 */
const conditions = [
  { kind: 'appointment_overdue', name: '予定の超過', inUse: true, source: 'stored', text: '最後の予定の日から14日以上たっても受診がなく、先の予定がない' },
  { kind: 'since_last_visit', name: '最終受診からの期間', inUse: true, source: 'stored', text: '最後の受診から14日以上たち、先の予定がない（400日以内に受診がなければすぐ拾う。今日来る患者は除く）' },
  { kind: 'lab_order_without_result', name: '検査の結果なし', inUse: true, source: 'stored', text: '検査の日から14日以上たっても、指示に結び付いた結果がない' },
  { kind: 'next_visit_unbooked', name: '次回の目安', inUse: true, source: 'stored', text: '医師が記録した次回の目安の日から14日以上たっても、目安の後の予約がない' },
]
/** 最終受診からの期間を使うときは、目安の条件を足しても今の文のまま（第1版の5節）。 */
const limitationText = 'ここに出ない漏れもあります（別の用件の受診や予約がある患者、次の受診がまだない検査の指示、一部だけ届いた結果など）'

type Server = { items: Json[]; repick?: number; close?: { status: number; body: Json } }

async function serveCare(page: Page, server: Server): Promise<void> {
  const reply = (route: Route, body: unknown, status = 200) =>
    route.fulfill({ status, contentType: status >= 400 ? 'application/problem+json' : 'application/json', body: JSON.stringify(body) })
  await page.route('**/api/care/**', async (route) => {
    const path = new URL(route.request().url()).pathname
    const method = route.request().method()
    if (path.endsWith('/conditions'))
      return reply(route, {
        sourceKind: 'zero', repickAfterCloseDays: server.repick ?? null, conditions,
        limitations: ['架空の説明の文'], enrollmentsToCheckCount: 0,
      })
    if (path.endsWith('/extraction-runs') && method === 'POST') return reply(route, { runId: 'r-1', outcome: 'completed' })
    if (path.endsWith('/staff-candidates')) return reply(route, { items: [] })
    if (path.endsWith('/close') && server.close !== undefined) return reply(route, server.close.body, server.close.status)
    if (path.endsWith('/tasks')) {
      const still = {
        enrollmentId: 'en-8', patientKey: { system: 'https://example.invalid/sid', value: '0056188' }, patient: patient('0056188', '架空　四郎', 'カクウ　シロウ'), kind: VISIT,
        closedTaskId: 't-8', closedStatus: 'done', closedOutcome: 'other', closedAt: '2026-12-20T03:00:00Z',
        text: '閉じた後も条件に当たり続けているか、拾った理由が残っている（拾い直しの日数を使っていないか、まだ満たない）', ...secrets,
      }
      return reply(route, {
        items: server.items, counts: { all: server.items.length, unassigned: 0, mine: 0 }, stillMatchingAfterClose: [still], enrollmentsToCheck: [],
        lastRun: { runAt: '2026-12-25T09:12:00+09:00' }, ranToday: true,
      })
    }
    const id = /\/tasks\/([^/]+)$/.exec(path)?.[1]
    const found = server.items.find((t) => t.taskId === id)
    if (found !== undefined && method === 'GET') return reply(route, found)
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
async function openTask(page: Page, user: DevUserId, server: Server): Promise<Locator> {
  const table = await openList(page, user, server)
  await table.locator('tbody tr').first().press('Enter')
  const header = page.getByRole('region', { name: 'この作業の患者' })
  await expect(header).toBeVisible()
  return header
}
/** 文の全部を含む、最も内側の要素（文が途中で要素に分かれていても、全部の行を測れる）。 */
const whole = (scope: Page | Locator, text: string | RegExp): Locator => scope.locator('*').filter({ hasText: text }).last()
const guideHeading = /次回の目安（この画面を開いたときの内容）/
const guideSection = (page: Page): Locator => page.locator('section').filter({ has: page.getByRole('heading', { name: guideHeading }) }).last()

// ---- V-15（足す分）：K1 ----

for (const { size, rows } of [
  { size: sizes[0], rows: 3 },
  { size: sizes[1], rows: 2 },
]) {
  test(`V-15（次回の目安の条件を足した分）：K1 を開いた直後、${at(size)} で、条件の4つ・拾えない漏れの1行・2つの欄の件数・表の${rows}行以上が見える（看護師）`, async ({ page }) => {
    await page.setViewportSize(size)
    const table = await openList(page, 'dev-nurse', { items: busyList() })
    await expectSeen([
      ...conditions.map((c): [string, Locator] => [`条件「${c.name}」`, page.getByText(`${c.name}：${c.text}`, { exact: true })]),
      ['拾えない漏れの1行', page.getByText(limitationText, { exact: true })],
      ['台帳の要確認の件数', page.getByText(/^台帳の要確認\s*0件$/)],
      ['閉じた後も残っている患者の件数', page.getByText(/^閉じた後も残っている患者\s*1件$/)],
    ])
    const body = table.locator('tbody tr')
    // 測ったデータが「確かめる状態」のとおりか（短いデータで通っていないこと）
    await expect(body.nth(0)).toContainText('架空川原')
    await expect(body.nth(0)).toContainText('最後の予定の日（2026/11/20）')
    await expect(body.nth(0)).toContainText('最後の受診（2026/11/03）')
    await expect(body.nth(0)).toContainText('次回の目安の日（2026/12/01）')
    await expect(body.nth(0)).toContainText('ほかに開いている作業：検査の結果なし')
    await expect(body.nth(1)).toContainText(mark.removed)
    await expect(body.nth(2)).toContainText(mark.loosened)
    // 上から続けて、全部が入りきった行の数
    const seen = await body.evaluateAll((trs) => {
      const owner = trs[0]?.closest('table') ?? null
      const head = owner?.tHead?.getBoundingClientRect().bottom ?? 0
      let bottom = window.innerHeight
      for (let n = owner?.parentElement ?? null; n !== null; n = n.parentElement) {
        if (getComputedStyle(n).overflowY !== 'visible') bottom = Math.min(bottom, n.getBoundingClientRect().bottom)
      }
      const cut = trs.findIndex((tr) => tr.getBoundingClientRect().top < head - 1 || tr.getBoundingClientRect().bottom > bottom + 1)
      return cut === -1 ? trs.length : cut
    })
    expect(seen, '入りきった行の数').toBeGreaterThanOrEqual(rows)
  })
}

// ---- V-49・V-50 の並び：K2 ----

for (const size of sizes) {
  for (const [role, user] of [
    ['看護師', 'dev-nurse'],
    ['管理栄養士', 'dev-dietitian'],
  ] as const) {
    test(`V-49：K2 を開いた直後、${at(size)} で、作業の患者・拾った理由（1つ）・印・次回の目安の4行と「目安の後に受診があります」が見える（${role}）`, async ({ page }) => {
      await page.setViewportSize(size)
      const header = await openTask(page, user, { items: [task()] })
      const section = guideSection(page)
      await expect(section, '「次回の目安」の節').toHaveCount(1)
      const fact = (name: string, value: string): [string, Locator][] => {
        const term = section.locator('dt').filter({ hasText: new RegExp(`^\\s*${name}\\s*$`) })
        return [
          [`「${name}」の見出し`, term],
          [`「${name}」の値`, term.locator('xpath=following-sibling::dd[1]').filter({ hasText: value })],
        ]
      }
      await expectSeen([
        ['患者ID', header.getByText(/^0056101$/)],
        ['氏名', header.getByText(/^架空川原\s美知恵莉$/)],
        ['生年月日と年齢', header.getByText(/1951\/06\/15.*\d+歳/).last()],
        ['拾った理由', whole(page, guideReason)],
        ['印と抽出の日', whole(page, new RegExp(`印（2026/12/25 の抽出）：\\s*${mark.visited}`))],
        ['節の見出し', page.getByRole('heading', { name: guideHeading })],
        ...fact('次回の目安の日', '24日過ぎています'),
        ...fact('目安を記録した受診', '2026/11/03（火）'),
        ...fact('目安の後の予約', '予約を取らなかった'),
        ...fact('目安の後の受診', '2026/12/18（金）'),
        ['受診の注意', whole(section, '目安の後に受診があります')],
        ['連絡の前に確かめること', whole(section, '来たばかりのことがあります。連絡の前に、この受診のことを確かめてください。')],
      ])
    })
  }

  test(`V-50（並びだけ。職種と条件の組は nextVisitDetail.acceptance.test.tsx）：${at(size)} で、診察の予約を引き継ぐ案内が電話番号より上に出る（管理栄養士）`, async ({ page }) => {
    await page.setViewportSize(size)
    await openTask(page, 'dev-dietitian', { items: [task()] })
    const handoff = whole(page, 'あなたの権限で取れるのは、栄養指導の予約だけです。')
    const phone = page.getByText('000-0000-0002').first()
    await expect(handoff).toHaveCount(1)
    await expect(phone).toHaveCount(1)
    const bottom = await handoff.evaluate((el) => el.getBoundingClientRect().bottom)
    const top = await phone.evaluate((el) => el.getBoundingClientRect().top)
    expect(bottom, '案内の下端が、電話番号の上端より上').toBeLessThanOrEqual(top + 1)
    // 電話番号が見える所まで送ったとき、案内も一緒に見える
    await phone.scrollIntoViewIfNeeded()
    await expectSeen([['引き継ぎの案内', handoff], ['電話番号', phone]])
  })
}

// ---- V-51：K6 ----

const VISITED = '目安の後の受診（2026/12/18）はありますが、次回の目安の後の予約がありません。次の予約を取れないか、医師が新しい目安を記録するかを、先に確かめてください。'
const STALE =
  'この作業を作った日（2026/12/16）以後の受診は見つからず、次回の目安の後の予約もありません。最後の抽出（2026/12/25）の後に、予約や受診が取り消されたことがあります。' +
  '「受診を確かめた」を選ぶ前に、一覧の［抽出し直す］で確かめ直してください。'
const STAYS = '次の抽出の後もこのままなら、新しい作業になるか、一覧の「閉じた後も残っている患者」に出ます。欄に出るだけのときは、担当が付きません。'
const ENDING = '台帳の登録も終えるので、次回の目安の後の予約がないままでも、もう拾いません。一覧の「閉じた後も残っている患者」にも出ません。'
/** 422 の知らせの全文（第3版の差し替え3）。 */
const NOT_ALLOWED = 'この閉じ方は、いまの作業の状態では選べません。作業は閉じていません。読み直した内容を確かめて、閉じ方を選び直してください。'

const dialogOf = (page: Page) => page.getByRole('dialog')
/** 4.2 の知らせ。1段落目（書き出しで見分ける）と2段落目の両方を含む、最も内側の要素。 */
const afterNotice = (page: Page, now: string) => dialogOf(page).locator('*').filter({ hasText: now.slice(0, now.indexOf('（')) }).filter({ hasText: '閉じた後：' }).last()

/** 窓のどの時点でも：患者（患者ID・氏名・生年月日と年齢を、準備した患者の値で）・種類・知らせの全文・［やめる］と実行のボタンが見え、閉じ方の並びが3行ぶん（96px）以上見える。 */
async function expectDialog(page: Page, [now, after]: readonly [string, string], extra: [string, Locator][] = []): Promise<void> {
  const dialog = dialogOf(page)
  const notice = afterNotice(page, now)
  await expect(notice, '4.2 の知らせ').toHaveCount(1)
  const squeezed = async () => ((await notice.textContent()) ?? '').replace(/\s+/g, '')
  await expect.poll(squeezed, '知らせの全文').toContain(`${now}閉じた後：${after}`)
  await expectSeen([
    ['患者ID', dialog.getByText('0056101', { exact: true })],
    ['氏名', dialog.getByText(/^架空川原\s美知恵莉$/)],
    ['生年月日と年齢', dialog.getByText('1951/06/15（満75歳）', { exact: true })],
    ['種類', dialog.getByText('受診中断', { exact: true })],
    ['4.2 の知らせの全文', notice],
    ['［やめる］', dialog.getByRole('button', { name: 'やめる' })],
    ['［作業を閉じる］', dialog.getByRole('button', { name: '作業を閉じる', exact: true })],
    ...extra,
  ])
  expect.soft(await choicesHeight(dialog), '閉じ方の並びの見える高さ').toBeGreaterThanOrEqual(96)
}

/** 閉じ方の並びの、見えている高さ。 */
async function choicesHeight(dialog: Locator): Promise<number> {
  return dialog.getByRole('group', { name: /^閉じ方/ }).evaluate((group) => {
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
}

/** 最も長い文（1段落目の3＋エ）になる作業。 */
const staleTask: Json = { nextVisitGuide: guide({ category: 'cancelled', latestVisitAfterBase: null }), matchState: 'no_longer_matching' }

/** 作業を開いて、閉じる窓を出す。拾い直しの日数を使う設定で、閉じる操作は 422 で断られる。 */
async function openCloseDialog(page: Page, over: Json): Promise<Locator> {
  await openTask(page, 'dev-nurse', { items: [task(over)], repick: 30, close: { status: 422, body: { type: 'urn:zero:problem:outcome-not-allowed', title: 'x', status: 422 } } })
  await page.getByRole('button', { name: /^作業を閉じる/ }).click()
  return dialogOf(page)
}
/** 「受診を確かめた」で送り、422 の知らせの全文と、選び直す並びの先頭が見えることを確かめる。 */
async function expectRefused(page: Page, texts: readonly [string, string]): Promise<Locator> {
  const dialog = dialogOf(page)
  await dialog.getByRole('radio', { name: /受診を確かめた/ }).check()
  await dialog.getByRole('button', { name: '作業を閉じる', exact: true }).click()
  const notice = dialog.getByText(/この閉じ方は、いまの作業の状態では選べません/)
  await expect(notice).toContainText(NOT_ALLOWED)
  await expectDialog(page, texts, [
    ['422 の知らせ', notice],
    ['閉じ方の並びの先頭', dialog.getByText('閉じ方（既定はありません）', { exact: true })],
  ])
  return notice
}

for (const size of sizes) {
  for (const scene of [
    { label: '最も長い文（1段落目の3＋エ）', now: STALE, over: staleTask },
    { label: '受診だけがあった作業（1段落目の1＋エ）', now: VISITED, over: {} },
  ])
    test(`V-51：K6 で、${at(size)} の、${scene.label}で、開いた直後・「受診を確かめた」・「その他」・「他院へ移った」と「終える」・422 の後・その後に「その他」を選び直した後に、患者・種類・4.2 の知らせの全文・ボタンが見え、閉じ方の並びが96px以上見える（看護師）`, async ({ page }) => {
      await page.setViewportSize(size)
      const texts = [scene.now, STAYS] as const
      const dialog = await openCloseDialog(page, scene.over)
      const expectOther = () =>
        expectDialog(page, texts, [
          ['押せない理由', dialog.getByText(/この閉じ方はメモが要ります/)],
          ['メモの欄', dialog.getByRole('textbox')],
        ])
      await test.step('開いた直後', () => expectDialog(page, texts))
      await test.step('「受診を確かめた」', async () => {
        await dialog.getByRole('radio', { name: /受診を確かめた/ }).check()
        await expectDialog(page, texts)
      })
      await test.step('「その他」（メモが必須）', async () => {
        await dialog.getByRole('radio', { name: /その他/ }).check()
        await expectOther()
      })
      await test.step('「他院へ移った」と「終える」', async () => {
        await dialog.getByRole('radio', { name: /他院へ移った/ }).check()
        await dialog.getByRole('radio', { name: '終える', exact: true }).check()
        await expectDialog(page, [scene.now, ENDING])
      })
      const refusal = await test.step('422 の後', () => expectRefused(page, texts))
      await test.step('422 の後に「その他」を選び直した後（422 の知らせは消える）', async () => {
        await dialog.getByRole('radio', { name: /その他/ }).check()
        await expect(refusal).toHaveCount(0)
        await expectOther()
      })
    })

  test(`V-51（もう一方の作業がある患者の 422 の後だけ）：K6 で、${at(size)} の、最も長い文（1段落目の3＋エ）でも、患者・種類・4.2 と 422 の知らせの全文・ボタンが見え、閉じ方の並びが先頭から96px以上見える（看護師）`, async ({ page }) => {
    await page.setViewportSize(size)
    const dialog = await openCloseDialog(page, { ...staleTask, otherOpenTasks: [{ taskId: 't-lab', kind: LAB, assignee }] })
    await expect(dialog, 'もう一方の作業がある場面になっている').toContainText(/「検査の結果なし」の作業（.*）は、開いたままです。/)
    await expectRefused(page, [STALE, STAYS])
  })
}

// ---- K6：拾わない場面の文と、今日の予約がある患者の理由の文（#1058） ----

const NOT_PICKED_ENDED = '台帳の登録を終えているので、受診が途切れたままでも拾いません。一覧の「閉じた後も残っている患者」にも出ません。'
const TODAY_APPOINTMENT =
  '選べません：今日の予約がありますが、最後の抽出（2026/12/25）では、その受診をまだ確かめられていません。受診が記録された後に、一覧の［抽出し直す］を押すと選べることがあります。'
const otherOpen = [{ taskId: 't-lab', kind: LAB, assignee }]
const bookedGuide = guide({ state: 'booked', overdue: false, category: null, latestVisitAfterBase: null })

for (const size of [sizes[1]]) {
  for (const scene of [
    { label: '登録を終えた患者', over: { visitConfirmable: false, enrollment: { enrollmentId: 'en-1', version: 8, status: 'ended', primaryStaff: staff }, nextVisitGuide: bookedGuide }, text: `閉じた後：${NOT_PICKED_ENDED}` },
    {
      label: '今日の予約がある患者',
      over: { visitConfirmable: false, nextVisitGuide: bookedGuide, appointments: [{ appointmentRef: 'ap-t', date: '2026-12-25', start: '2026-12-25T16:00:00+09:00', status: 'booked', cancelReason: null }] },
      text: TODAY_APPOINTMENT,
    },
  ])
    test(`#1058：K6 で、${at(size)} の、${scene.label}（もう一方の作業あり・「その他」でメモなし）で、患者・種類・決めた文・ボタンが見え、閉じ方の並びが96px以上見える（看護師）`, async ({ page }) => {
      await page.setViewportSize(size)
      const dialog = await openCloseDialog(page, { ...scene.over, otherOpenTasks: otherOpen })
      await dialog.getByRole('radio', { name: /その他/ }).check()
      // 理由の文は閉じ方の並びの中にある（スクロールして読む）。知らせは並びの外。
      const inChoices = scene.text.startsWith('選べません')
      const text = whole(dialog, scene.text.replace(/^閉じた後：/, ''))
      await expect(text).toHaveCount(1)
      await expect.poll(async () => ((await text.textContent()) ?? '').replace(/\s+/g, '')).toContain(scene.text)
      if (inChoices) await text.scrollIntoViewIfNeeded()
      await expectSeen([
        ['患者ID', dialog.getByText('0056101', { exact: true })],
        ['氏名', dialog.getByText(/^架空川原\s美知恵莉$/)],
        ['種類', dialog.getByText('受診中断', { exact: true })],
        ['決めた文', text],
        ['［やめる］', dialog.getByRole('button', { name: 'やめる' })],
        ['［作業を閉じる］', dialog.getByRole('button', { name: '作業を閉じる', exact: true })],
        ['押せない理由', dialog.getByText(/この閉じ方はメモが要ります/)],
      ])
      expect.soft(await choicesHeight(dialog), '閉じ方の並びの見える高さ').toBeGreaterThanOrEqual(96)
    })
}

// ---- 出してはいけないもの ----

test('目安のメモ・記録した医師の名前・取り除きの理由は、応答に紛れ込んでも K1・K2・閉じる窓・取り消す窓に出ない（看護師）', async ({ page }) => {
  await page.setViewportSize(sizes[0])
  await openList(page, 'dev-nurse', { items: [task(), task({ taskId: 't-2', patient: patient('0056102', '架空　次郎', 'カクウ　ジロウ'), nextVisitGuide: guide({ state: 'withdrawn', overdue: false, targetDate: null, category: null }) })] })
  const clean = async (where: string) => {
    expect(await page.locator('html').innerHTML(), `${where}（属性も含む）`).not.toMatch(SECRET)
  }
  await clean('K1')
  // 空振りにしない：それぞれ、目印の入った応答を読んで描き終えたことを確かめてから見る
  for (const [index, words] of [[0, '目安の後に受診があります'], [1, '医師が次回の目安を出さないことにしています']] as const) {
    await page.getByRole('table', { name: /開いている作業/ }).locator('tbody tr').nth(index).press('Enter')
    await expect(guideSection(page)).toContainText(words)
    await clean(`K2 の${index + 1}件目`)
    for (const name of ['作業を閉じる', '作業を取り消す']) {
      await page.getByRole('button', { name: new RegExp(`^${name}`) }).click()
      await expect(dialogOf(page)).toBeVisible()
      await clean(`${index + 1}件目の「${name}」の窓`)
      await dialogOf(page).getByRole('button', { name: 'やめる' }).click()
      await expect(dialogOf(page)).toHaveCount(0)
    }
    await page.getByRole('button', { name: '一覧に戻る' }).click()
  }
})
