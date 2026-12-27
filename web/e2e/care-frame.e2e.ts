// 継続管理（K1 対応候補の一覧・K2 作業の詳細）を器に載せ替えるとき（#825、リスクA）の通し試験。実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。
// 決まりの元は #825 の【画面の設計】コメント（以下「設計」）の2〜5節と7節。ここでは、画面の試験（web/src/care/careFrame.acceptance.test.tsx）で測れない位置だけを見る：
//  - K2 のどこを読んでいても、作業の患者・見出し・［一覧に戻る］・操作の帯が見え、帯が最後の行を隠さない（患者の取り違え。HZ-006）
//  - 失敗・完了の知らせと、押し直すボタンが、画面の下の方で押しても見える
//  - 担当・誤記・登録を終える窓で、患者と押せない理由とボタンが見える
// missed-lab.e2e.ts と同じく、ログインと画面は本物のアプリを使い、/api/care の応答だけをブラウザの中で差し替える（応答の中身は確かめない）。
// 新しい V の番号は名乗らない（設計 7節）。今ある V-15・V-16・V-49・V-50・V-54 は、そのまま通ること。
// ヘッドレスの Chromium はスクロールバーを描かないので、その幅が効く崩れはここでは分からない（画面の確認で見る）。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e care-frame
import type { Locator, Page, Route } from '@playwright/test'
import { loginByScreen, type DevUserId } from './support/devApp.ts'
import { layoutSettled } from './support/layout.ts'
import { expect, test } from './support/test.ts'
import { expectSeen, hiddenBecause } from './support/visible.ts'

type Json = Record<string, unknown>
type Reply = { status: number; body: Json } | 'lost'

const LAB = 'missed_lab_follow_up'
const VISIT = 'missed_visit_follow_up'
const sizes = [
  { width: 1366, height: 768 },
  { width: 1366, height: 660 },
] as const
const low = sizes[1]
const at = (s: { width: number; height: number }) => `${s.width}×${s.height}`

// ---- 架空のデータ。患者は氏名9字・カナ15字（最も長い形） ----

const key = (value: string): Json => ({ system: 'https://example.invalid/sid', value })
const patient = (number: string, name: string, kana: string): Json => ({
  patientKey: key(number), readable: true, unreadableReason: null, name, kana, birthDate: '1951-06-15', age: 75, gender: 'female', sourceState: 'readable',
})
const longName = patient('0056201', '架空川原　美知恵莉', 'カクウガワ　ジュンイチロウエモ')
const staff: Json = { staffId: 'st-b', displayName: '架空 美咲' }
const assigned: Json = { ...staff, valid: true, isCurrentUser: false }

/** 連絡の記録。古い順に12件（画面では新しい順に並ぶので、1件目がいちばん下に出る）。 */
const contacts = (firstNote = '最初の連絡（試験）'): Json[] =>
  Array.from({ length: 12 }, (_, i) => ({
    attemptId: `at-${i + 1}`, attemptedAt: `2026-12-${String(i + 1).padStart(2, '0')}T05:05:00Z`, method: 'phone', result: 'not_reached', note: i === 0 ? firstNote : `折り返しを依頼（試験${i + 1}）`,
    recordedAt: `2026-12-${String(i + 1).padStart(2, '0')}T05:06:00Z`, recordedBy: staff, retraction: null,
  }))
const lastMemo = '引継ぎの履歴の最後の行（試験）'
/** 検査の結果なしの作業（V-16 と同じ長さのデータ）に、面が必ず送れるだけの記録を足したもの。 */
function labTask(over: Json = {}): Json {
  return {
    taskId: 't-lab', version: 5, kind: LAB, status: 'open', patient: longName, triggers: [{ text: '検査の日（2026/11/25）から28日たって、結び付いた結果がない（14日以上の条件）' }],
    lastVisitDate: '2026-11-25', lastAppointment: null, assignee: null, contactCount: 12, lastContactResult: 'not_reached',
    matchState: 'matching', matchStateText: 'この作業の理由にない、結果のない指示がほかに1件ある', matchStateAsOf: '2026-12-22', createdAt: '2026-12-01T00:00:00Z',
    labReasonsResolved: false, uncoveredOrderCount: 1, otherOpenTasks: [{ taskId: 't-visit', kind: VISIT, assignee: assigned }],
    phone: '000-0000-0002', serverToday: '2026-12-23', appointments: [],
    assignments: [1, 2, 3].map((n) => ({ kind: 'handoff', from: staff, to: staff, changedAt: `2026-12-0${n}T05:00:00Z`, changedBy: staff, memo: n === 3 ? lastMemo : null })),
    contacts: contacts(), enrollment: { enrollmentId: 'en-1', version: 7, status: 'active', primaryStaff: staff },
    outcome: null, closedAt: null, closedBy: null, closeNote: null, labReadable: true, labUnreadableReason: null,
    labOrders: [{ orderedOn: '2026-11-25', due: 'dated', basisDate: '2026-11-25', elapsedDays: 28, state: 'no_result', coverage: 'in_task', linkedCollectedOn: null }],
    resultsWithoutOrderCount: 1, ...over,
  }
}
function visitTask(over: Json = {}): Json {
  return {
    ...labTask(), taskId: 't-visit', kind: VISIT, assignee: assigned, triggers: [{ text: '最後の受診（2026/11/25）から28日（14日以上の条件）' }], matchStateText: null, labReasonsResolved: null,
    uncoveredOrderCount: null, otherOpenTasks: [{ taskId: 't-lab', kind: LAB, assignee: null }], labReadable: null, labUnreadableReason: null, labOrders: null, resultsWithoutOrderCount: null, ...over,
  }
}
/** 先頭が検査の結果なし（氏名の長い患者）の、20行の一覧。 */
const manyRows = (): Json[] => [
  labTask(),
  visitTask(),
  ...Array.from({ length: 18 }, (_, i) => visitTask({ taskId: `t-r${i}`, patient: patient(`00562${String(i + 10)}`, `試験　患者${i}`, 'シケン　カンジャ'), otherOpenTasks: [] })),
]
const closedTask = visitTask({ taskId: 't-closed', patient: patient('0056288', '架空　閉子', 'カクウ　トジコ'), status: 'done', outcome: 'other', closedAt: '2026-12-20T00:00:00Z', closedBy: staff, otherOpenTasks: [] })

type Server = {
  detail?: Json
  /** 書き込みの答え。回ごとに先頭から使い、なくなったら成功を返す。 */
  replies?: Reply[]
  candidates?: Json[]
  /** 抽出の応答を、これが解けるまで返さない。 */
  extraction?: Promise<void>
  /** 一覧の応答を、これが解けるまで返さない（試験の途中で付け替える）。 */
  hold?: Promise<void>
}

async function serveCare(page: Page, server: Server): Promise<string[]> {
  const lists: string[] = []
  const reply = (route: Route, body: unknown, status = 200) =>
    route.fulfill({ status, contentType: status >= 400 ? 'application/problem+json' : 'application/json', body: JSON.stringify(body) })
  await page.route('**/api/care/**', async (route) => {
    const url = new URL(route.request().url())
    const path = url.pathname
    if (path.endsWith('/conditions'))
      return reply(route, {
        sourceKind: 'zero', repickAfterCloseDays: null, limitations: Array.from({ length: 10 }, (_, i) => `拾えない漏れの説明の文${i + 1}：別の用件の受診などは、この一覧に出ません`), enrollmentsToCheckCount: 1,
        conditions: [
          { kind: 'since_last_visit', name: '最終受診からの期間', inUse: true, days: 14, source: 'stored', text: '最後の受診から14日以上たち、先の予定がない（400日以内に受診がなければすぐ拾う。今日来る患者は除く）' },
          { kind: 'lab_order_without_result', name: '検査の結果なし', inUse: true, days: 14, source: 'stored', text: '検査の日から14日以上たっても、指示に結び付いた結果がない' },
        ],
      })
    if (path.endsWith('/extraction-runs')) {
      await server.extraction
      return reply(route, { runId: 'r-1', outcome: 'completed' })
    }
    if (path.endsWith('/staff-candidates')) return reply(route, { items: server.candidates ?? [] })
    if (path.endsWith('/tasks')) {
      lists.push(url.search)
      await server.hold
      const items = url.searchParams.get('state') === 'closed' ? [closedTask] : manyRows()
      return reply(route, {
        items, counts: { all: 20, unassigned: 1, mine: 0 }, stillMatchingAfterClose: [], lastRun: { runAt: '2026-12-22T09:12:00+09:00' }, ranToday: true,
        enrollmentsToCheck: [{ enrollmentId: 'en-9', version: 1, patientKey: key('0056299'), state: 'not_found', stateText: '連携元で患者が見つからない', sinceDate: '2026-12-21', startedAt: '2026-06-01T00:00:00Z', primaryStaff: null, openTasks: [] }],
      })
    }
    if (route.request().method() === 'POST') {
      const answer = server.replies?.shift()
      if (answer === 'lost') return route.abort('connectionfailed')
      return answer === undefined ? reply(route, {}) : reply(route, answer.body, answer.status)
    }
    return reply(route, path.endsWith('/t-visit') ? visitTask() : (server.detail ?? labTask()))
  })
  return lists
}

const nav = (page: Page) => page.getByRole('navigation', { name: '業務の行き先' })
const openTable = (page: Page) => page.getByRole('table', { name: /開いている作業/ })
const header = (page: Page) => page.getByRole('region', { name: 'この作業の患者' })

async function openList(page: Page, user: DevUserId, server: Server = {}): Promise<string[]> {
  const lists = await serveCare(page, server)
  await page.goto('/')
  await loginByScreen(page, user)
  await nav(page).getByRole('button', { name: '継続管理（対応候補）' }).click()
  return lists
}
/** K1 の先頭の行（検査の結果なしの作業）を開く。 */
async function openLabTask(page: Page, user: DevUserId, server: Server = {}): Promise<void> {
  await openList(page, user, server)
  await openTable(page).locator('tbody tr').first().press('Enter')
  await expect(header(page)).toBeVisible()
  await layoutSettled(page)
}
/** 画面のまん中で下まで送る（どの区画がスクロールするかは決めつけない）。最後の行が見え、最初の節が隠れたことで、送れたことを確かめる。 */
async function wheelToEnd(page: Page): Promise<void> {
  const size = page.viewportSize() as { width: number; height: number }
  await page.mouse.move(size.width / 2, size.height / 2)
  await page.mouse.wheel(0, 20_000)
  await layoutSettled(page)
  expect(await hiddenBecause(page.getByRole('heading', { name: '拾った理由と抽出の後の印' })), '場面：最初の節が見えたままで、面を送れていない').not.toBeNull()
}

const identity = (page: Page): [string, Locator][] => [
  ['患者ID', header(page).getByText(/^0056201$/)],
  ['氏名', header(page).getByText(/^架空川原\s美知恵莉$/)],
  ['カナ', header(page).getByText(/^カクウガワ\sジュンイチロウエモ$/)],
  ['生年月日と年齢', header(page).getByText(/1951\/06\/15.*75歳/).last()],
]
const taskHead = (page: Page): [string, Locator][] => [
  ['見出し', page.getByRole('heading', { level: 1, name: /検査の結果がない指示の対応/ })],
  ['［一覧に戻る］', page.getByRole('button', { name: '一覧に戻る' })],
]
const operation = (page: Page, name: string): [string, Locator] => [`操作［${name}］`, page.getByRole('button', { name, exact: true })]

// ---- K1 ----

for (const size of sizes) {
  test(`#825：K1 で表の途中まで送っても、${at(size)} で、見出し・最後の抽出・［抽出し直す］と、表の列の見出しの全部が見える（看護師）`, async ({ page }) => {
    await page.setViewportSize(size)
    await openList(page, 'dev-nurse')
    const rows = openTable(page).locator('tbody tr')
    await expect(rows).toHaveCount(20)
    await rows.nth(10).evaluate((el) => el.scrollIntoView({ block: 'center' }))
    await layoutSettled(page)
    expect(await hiddenBecause(rows.first().getByRole('cell').first()), '場面：先頭の行が見えたままで、表を送れていない').not.toBeNull()
    const heads = openTable(page).getByRole('columnheader')
    const count = await heads.count()
    expect(count).toBeGreaterThan(4)
    await expectSeen([
      ['画面の見出し', page.getByRole('heading', { level: 1, name: '継続管理 対応候補' })],
      ['最後の抽出', page.getByText(/^最後の抽出：2026\/12\/22/)],
      ['［抽出し直す］', page.getByRole('button', { name: '抽出し直す' })],
      ...Array.from({ length: count }, (_, i): [string, Locator] => [`列の見出し${i + 1}`, heads.nth(i)]),
      ['読んでいる行', rows.nth(10).getByRole('cell').first()],
    ])
  })
}

test('#825：K1 で、最初の抽出を待たずに［閉じた作業］を押すと、抽出の後に閉じた作業だけが出る（「ありません」や開いた作業を出さない。看護師）', async ({ page }) => {
  await page.setViewportSize(sizes[0])
  let release: () => void = () => undefined
  const lists = await openList(page, 'dev-nurse', { extraction: new Promise<void>((resolve) => (release = resolve)) })
  await expect(page.getByText(/抽出しています/)).toBeVisible()
  const closed = page.getByRole('button', { name: '閉じた作業' })
  await closed.click()
  await expect(closed).toHaveAttribute('aria-pressed', 'true')
  await expect(page.getByText(/作業はありません/)).toHaveCount(0)
  release()
  await expect(page.getByRole('row', { name: /0056288/ })).toBeVisible()
  await layoutSettled(page)
  await expect(page.getByRole('row', { name: /0056201/ })).toHaveCount(0)
  await expect(page.getByText(/作業はありません/)).toHaveCount(0)
  await expect(closed).toHaveAttribute('aria-pressed', 'true')
  expect(lists, '抽出の後に1回だけ、選んだ絞り込みで読む').toEqual([expect.stringContaining('state=closed')])
})

test('#825：K1 で閉じた日を打ち、そのまま［自分の作業］か［抽出し直す］を押しても、欄を離れたときの誤りの文や読み直しでボタンが動かず、押したことになる（誤った日・新しい正しい日。看護師。1366×768）', async ({ page }) => {
  await page.setViewportSize(sizes[0])
  const server: Server = {}
  let runs = 0
  page.on('request', (request) => {
    if (request.url().endsWith('/api/care/extraction-runs')) runs++
  })
  const lists = await openList(page, 'dev-nurse', server)
  await expect(openTable(page)).toBeVisible()
  const filters = page.getByRole('group', { name: '絞り込み' })
  const field = page.getByLabel(/閉じた日/)
  const closedRow = page.getByRole('row', { name: /0056288/ })
  for (const [typed, when] of [
    ['12月1日', '誤りの文が出てから'],
    ['2026/12/01', '新しい日の一覧が出てから'],
    ['2026/12/01', '新しい日の一覧を読む間に'],
  ] as const) {
    for (const name of ['自分の作業', '抽出し直す'] as const) {
      const label = `「${typed}」を打ち、［${name}］の上でマウスを下げ、${when}上げる`
      await test.step(label, async () => {
        // 最後に正しく入った日を 2026/12/02 にそろえる
        await filters.getByRole('button', { name: '閉じた作業' }).click()
        await field.fill('2026/12/02')
        await field.press('Enter')
        await expect.poll(() => lists.at(-1)).toContain('from=2026-12-02')
        await expect(closedRow).toBeVisible()
        await field.fill(typed)
        await layoutSettled(page)

        const target = page.getByRole('button', { name, exact: true })
        const place = async () => {
          const b = await target.boundingBox()
          return b === null ? null : { x: Math.round(b.x), y: Math.round(b.y), width: Math.round(b.width) }
        }
        const before = await place()
        const [listsBefore, runsBefore] = [lists.length, runs]
        let release: () => void = () => undefined
        if (when === '新しい日の一覧を読む間に') server.hold = new Promise<void>((resolve) => (release = resolve))
        await target.hover()
        await page.mouse.down() // ここで欄を離れる
        if (typed === '12月1日') await expect(page.getByText(/閉じた日は.*の形で入れてください/)).toBeVisible()
        else await expect.poll(() => lists.slice(listsBefore), '欄を離れたら新しい日で読む').toEqual([expect.stringContaining('from=2026-12-01')])
        if (server.hold === undefined) await expect(closedRow).toBeVisible()
        else {
          await expect(closedRow).toHaveCount(0)
          expect.soft(await filters.innerText(), '読み込みの間に前の件数を出さない').not.toMatch(/\d+件/)
        }
        await layoutSettled(page)
        expect.soft(await place(), `${label}：ボタンの位置`).toEqual(before)
        await page.mouse.up()
        server.hold = undefined
        release()

        if (name === '自分の作業') {
          await expect(target, label).toHaveAttribute('aria-pressed', 'true')
          await expect.poll(() => lists.at(-1)).toContain('assignee=me')
          await expect(openTable(page)).toBeVisible()
        } else {
          await expect.poll(() => runs, label).toBe(runsBefore + 1)
          await expect.poll(() => lists.length).toBeGreaterThan(listsBefore + (typed === '12月1日' ? 0 : 1))
          expect(lists.at(-1), '最後に正しく入った日で読む').toContain(typed === '12月1日' ? 'from=2026-12-02' : 'from=2026-12-01')
          await expect(closedRow).toBeVisible()
        }
      })
    }
  }
})

// ---- K2 ----

for (const size of sizes) {
  for (const [role, user] of [
    ['看護師', 'dev-nurse'],
    ['医事職員', 'dev-clerk'],
  ] as const) {
    for (const [who, assignee, names] of [
      ['担当なし', null, ['自分に割り当てる', '担当を決める', '連絡を記録する', '作業を閉じる', '作業を取り消す']],
      ['担当あり', assigned, ['引き継ぐ', '連絡を記録する', '作業を閉じる', '作業を取り消す']],
    ] as const) {
      test(`#825・HZ-006：K2 で開いた直後も最後まで送っても、${at(size)} で、作業の患者・見出し・［一覧に戻る］・操作の全部が1段で見え、最後の行を隠さない（${role}、${who}）`, async ({ page }) => {
        await page.setViewportSize(size)
        await openLabTask(page, user, { detail: labTask({ assignee }) })
        const always = [...identity(page), ...taskHead(page), ...names.map((n) => operation(page, n))]
        const oneRow = async () => {
          const tops = await Promise.all(names.map(async (n) => Math.round((await operation(page, n)[1].boundingBox())?.y ?? -1)))
          expect.soft(Math.max(...tops) - Math.min(...tops), `操作のボタンの上端がそろっていない（${tops.join('・')}）`).toBeLessThanOrEqual(1)
        }
        await expectSeen(always)
        await oneRow()
        await wheelToEnd(page)
        await expectSeen([...always, ['本体の最後の行', page.getByText(new RegExp(lastMemo))]])
        await oneRow()
      })
    }
  }
}

test('#825・UI-6-9：K2 の下の方で誤記の印を付けても、もう一方の作業に替えても、知らせと作業の患者が見える（看護師。1366×660）', async ({ page }) => {
  await page.setViewportSize(low)
  await openLabTask(page, 'dev-nurse')
  await wheelToEnd(page)
  await page.getByRole('button', { name: /^誤記の印を付ける（2026\/12\/01/ }).click()
  const dialog = page.getByRole('dialog')
  await dialog.getByRole('textbox').fill('別の患者に記録した（試験）')
  await dialog.getByRole('button', { name: '誤記の印を付ける', exact: true }).click()
  await expect(dialog).toHaveCount(0)
  await layoutSettled(page)
  await expectSeen([['完了の知らせ', page.getByText('誤記の印を付けました。')], ...identity(page), ...taskHead(page)])

  await header(page).getByRole('button', { name: '受診中断の作業を開く' }).click()
  await expect(page.getByRole('heading', { level: 1, name: /検査の結果がない指示の対応/ })).toHaveCount(0)
  await layoutSettled(page)
  await expectSeen([['替わった知らせ', page.getByText(/^受診中断の作業に替わりました/)], ...identity(page), operation(page, '作業を閉じる')])
})

test('#825：K4 で記録に失敗しても（応答なし・422）、知らせ・メモの欄・［記録する］と作業の患者が見え、入れた内容が残る（看護師。1366×660。長いメモ）', async ({ page }) => {
  await page.setViewportSize(low)
  const memo = Array.from({ length: 20 }, (_, i) => `${i + 1}行目：折り返しの電話を依頼した（試験）`).join('\n')
  await openLabTask(page, 'dev-nurse', { replies: ['lost', { status: 422, body: { type: 'urn:zero:problem:something-new', title: '試験の拒み', status: 422 } }] })
  await wheelToEnd(page)
  await page.getByRole('button', { name: '連絡を記録する', exact: true }).click()
  const form = page.getByRole('group', { name: /架空川原.*への連絡を記録する/ })
  await form.getByLabel(/試みた日/).fill('2026/12/01')
  await form.getByLabel(/時刻/).fill('09:55')
  await form.getByRole('radio', { name: 'つながらない' }).check()
  await form.getByRole('textbox', { name: /メモ/ }).fill(memo)
  await expect(form.getByRole('button', { name: '記録する' }), '場面：入れた内容で記録できる').toBeEnabled()
  for (const [when, text] of [
    ['応答なし', /記録できませんでした/],
    ['422', /記録しませんでした/],
  ] as const) {
    await test.step(when, async () => {
      await form.getByRole('button', { name: '記録する' }).click()
      await expect(page.getByText(text)).toBeAttached()
      await layoutSettled(page)
      await expectSeen([
        [`${when}：知らせ`, page.getByText(text)],
        [`${when}：［記録する］`, form.getByRole('button', { name: '記録する' })],
        ...identity(page),
      ])
      // 長いメモは欄の中で送れるので、欄の枠が見えていることで見る
      await expect.soft(form.getByRole('textbox', { name: /メモ/ }), `${when}：メモの欄`).toBeInViewport({ ratio: 0.99 })
      await expect(form.getByRole('textbox', { name: /メモ/ })).toHaveValue(memo)
      await expect(form.getByLabel(/試みた日/)).toHaveValue('2026/12/01')
      await expect(form.getByLabel(/時刻/)).toHaveValue('09:55')
      await expect(form.getByRole('radio', { name: 'つながらない' })).toBeChecked()
    })
  }
})

// ---- 窓（K3・K5・K8）。1366×660 ----

/** 窓の患者。K6・K7 と同じ枠（設計 4節）。 */
const windowIdentity = (dialog: Locator): [string, Locator][] => [
  ['患者ID', dialog.getByText('0056201', { exact: true })],
  ['氏名', dialog.getByText(/^架空川原\s美知恵莉$/)],
  ['生年月日と年齢', dialog.getByText('1951/06/15（満75歳）', { exact: true })],
]
const actions = (dialog: Locator, run: string): [string, Locator][] => [
  ['［やめる］', dialog.getByRole('button', { name: 'やめる' })],
  [`［${run}］`, dialog.getByRole('button', { name: run, exact: true })],
]
const refused: Reply = { status: 422, body: { type: 'urn:zero:problem:something-new', title: '試験の拒み', status: 422 } }

test('#825・HZ-006：K3 で候補が20人いても、開いた直後と失敗の後に、作業の患者・押せない理由か失敗の知らせ・ボタンが見える（看護師。1366×660）', async ({ page }) => {
  await page.setViewportSize(low)
  const candidates = Array.from({ length: 20 }, (_, i) => ({ staffId: `st-${i + 10}`, displayName: `試験 職員${i + 1}`, roles: ['nurse'], isCurrentUser: false }))
  await openLabTask(page, 'dev-nurse', { candidates, replies: [refused] })
  await page.getByRole('button', { name: '担当を決める', exact: true }).click()
  const dialog = page.getByRole('dialog')
  await expect(dialog.getByRole('radio')).toHaveCount(20)
  await layoutSettled(page)
  await expectSeen([...windowIdentity(dialog), ['押せない理由', dialog.getByText('割り当てられない理由：次の担当を選んでください。')], ...actions(dialog, '割り当てる')])
  await dialog.getByRole('radio').last().check()
  await dialog.getByRole('button', { name: '割り当てる', exact: true }).click()
  await expect(dialog.getByText(/記録しませんでした/)).toBeAttached()
  await layoutSettled(page)
  await expectSeen([...windowIdentity(dialog), ['失敗の知らせ', dialog.getByText(/記録しませんでした/)], ...actions(dialog, '割り当てる')])
})

test('#825・HZ-006：K5 でメモが2000字の試みでも、開いた直後と失敗の後に、作業の患者・押せない理由か失敗の知らせ・ボタンが見え、メモの改行が残る（看護師。1366×660）', async ({ page }) => {
  await page.setViewportSize(low)
  const note = `1行目の試験のメモ\n2行目の試験のメモ\n${'試験の長いメモ。'.repeat(247)}`
  await openLabTask(page, 'dev-nurse', { detail: labTask({ contacts: contacts(note) }), replies: [refused] })
  await wheelToEnd(page)
  await page.getByRole('button', { name: /^誤記の印を付ける（2026\/12\/01/ }).click()
  const dialog = page.getByRole('dialog')
  const run = '誤記の印を付ける'
  await layoutSettled(page)
  await expectSeen([...windowIdentity(dialog), ['押せない理由', dialog.getByText('誤記の印を付けられない理由：理由を入れてください。')], ...actions(dialog, run)])
  expect(await dialog.getByText(/^1行目の試験のメモ/).evaluate((el) => getComputedStyle(el).whiteSpace), 'メモの改行').toMatch(/^(pre-wrap|pre-line|pre|break-spaces)$/)
  await dialog.getByRole('textbox').fill('別の患者に記録した（試験）')
  await dialog.getByRole('button', { name: run, exact: true }).click()
  await expect(dialog.getByText(/記録しませんでした/)).toBeAttached()
  await layoutSettled(page)
  await expectSeen([...windowIdentity(dialog), ['失敗の知らせ', dialog.getByText(/記録しませんでした/)], ...actions(dialog, run)])
})

test('#825・UI-5-1：K1 から開く登録を終える窓で、患者IDが独立した行に出て、連携元での状態・注意・押せない理由・ボタンが見える（看護師。1366×660）', async ({ page }) => {
  await page.setViewportSize(low)
  await openList(page, 'dev-nurse')
  const section = page.getByRole('region', { name: /台帳の要確認/ })
  await section.getByRole('button', { name: '登録を終える' }).click()
  const dialog = page.getByRole('dialog', { name: '台帳の登録を終える' })
  await layoutSettled(page)
  const number = dialog.getByText('0056299', { exact: true })
  const state = dialog.getByText(/連携元で患者が見つからない/).last()
  const caution = dialog.getByText(/氏名を出せない患者です/).last()
  await expectSeen([
    ['患者ID', number],
    ['連携元での状態', state],
    ['注意', caution],
    ['押せない理由', dialog.getByText('終えられない理由：終える理由を選んでください。')],
    ...actions(dialog, '登録を終える'),
  ])
  const box = async (l: Locator) => (await l.boundingBox()) as { y: number; height: number }
  const [n, s, c] = [await box(number), await box(state), await box(caution)]
  expect(s.y, '状態は患者IDの下の行').toBeGreaterThanOrEqual(n.y + n.height - 1)
  expect(c.y, '注意は患者の枠の下').toBeGreaterThanOrEqual(s.y + s.height - 1)
})
