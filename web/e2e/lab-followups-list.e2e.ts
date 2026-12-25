// 検査結果への対応の一覧 LF1（#950。リスクA。docs/specs/lab-result-followups.md 13節）の通し試験。実装より先に qa が書いた（実装前の受入テスト）。
// 本物のブラウザと手元で起動したアプリで、次を確かめる（設計メモ 13.12 の表のうち、#950 の画面の分だけ）。
//   V-10：1366×660 と 1366×768 で、看護師の一覧の見出しの行・範囲・知らせの1行・選んだ行の帯・一覧の行の数・見えている行の状態と確かめの印の右端。
//   V-13（取消の知らせの窓だけ。ほかの窓は #1026）：窓の内容が最も長いときの、患者の識別と、実行のボタン・［やめる］。
//   K-11：看護師が一覧から行を選んで患者を開き、対応済みにするまでの手数（実データ）。
//   REQ-602-5・HZ-572・FS-7：取消の知らせを確かめたと記録する流れ（実データ。別の患者を開いたまま）。
// V-10・V-13 は、確かめる状態（印の重なり・最も長い氏名など）を決めた形で出すため、ブラウザの中で一覧と件数の応答だけを差し替える（reception-first-view.e2e.ts と同じ形）。
// 架空の患者・架空の検査会社・架空の検査だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e lab-followups-list
import type { Locator, Page } from '@playwright/test'
import { caseMeter } from './support/caseMeter.ts'
import { waitBeforeDayChange } from './support/caseClock.ts'
import { loginByScreen } from './support/devApp.ts'
import { expect, test } from './support/test.ts'

type Json = Record<string, unknown>

const nav = (page: Page) => page.getByRole('navigation', { name: '業務の行き先' })
const main = (page: Page) => page.getByRole('main')
const band = (page: Page) => page.getByRole('region', { name: '選んだ行の操作' })
const ackDialog = (page: Page) => page.getByRole('dialog', { name: '結び付けの取消の知らせを確かめたと記録する' })

async function openList(page: Page): Promise<void> {
  await nav(page).getByRole('button', { name: /^対応待ち/ }).click()
  await expect(page.getByRole('heading', { name: '対応待ち', level: 1 })).toBeVisible()
  await expect(main(page).getByText(/\d\d:\d\d 時点の内容/)).toBeVisible()
}

// ======================================================================
// V-10・V-13：応答を差し替えて測る
// ======================================================================

const doctor = { staffId: 'd-950', displayName: '試験 医師' }
const nurseRef = { staffId: 'n-950', displayName: '試験 看護' }

/** 架空の指示の行（7.3 の items。患者番号 0095001〜 は実在しない架空の値）。 */
function row(i: number, over: Json = {}): Json {
  return {
    followUpId: `f950-${i}`,
    reportId: `r950-${i}`,
    linkNo: 1,
    reviewId: `v950-${i}`,
    kindId: 'k-950',
    code: 'phone',
    kindName: i % 3 === 0 ? '受診の案内' : '電話で連絡',
    handling: 'contact',
    assigneeRole: 'nurse',
    memo: i % 4 === 0 ? null : '次の受診を早めるかを相談する。予約の希望も聞く',
    instructedBy: doctor,
    instructedAt: `2026-12-${String(10 + (i % 8)).padStart(2, '0')}T01:20:00+00:00`,
    collectedOn: '2026-12-08',
    sourceName: '架空検査センター',
    itemNames: 'HbA1c・空腹時血糖・LDL-C・ALT',
    state: 'pending',
    attemptCount: 0,
    lastAttempt: null,
    completion: null,
    withdrawal: null,
    linkUnlinked: null,
    correctionMark: null,
    blockedCorrection: null,
    specimenDoubt: null,
    reportReviewState: 'reviewed',
    contactedPatient: null,
    unlinkAcked: null,
    patientId: `p950-${i}`,
    patientNumber: String(95000 + i),
    name: `試験　患者${i}`,
    nameKana: `シケン　カンジャ${'アイウエオカキクケコサシ'[i] ?? 'ン'}`,
    birthDate: `19${50 + i}-0${(i % 9) + 1}-1${i % 10}`,
    age: 76 - i,
    sex: i % 2 === 0 ? 'female' : 'male',
    hasSameKana: false,
    hasActiveIdentityLink: false,
    ...over,
  }
}

const correctionMark = { correctionId: 'c950', importedAt: '2026-12-17T00:12:00+00:00', changedItemNames: ['HbA1c'] }
const unreached = { state: 'unreached', attemptCount: 2, lastAttempt: { occurredAt: '2026-12-17T07:20:00+00:00', method: 'phone', result: 'not_reached', recordedBy: nurseRef } }
const longPatient = { name: '架空川原　美知恵莉子', nameKana: 'カクウガワ　ジュンイチロウ', hasSameKana: true }

/** 13.12 の V-10 の「確かめる状態」：指示13件。先頭から、同じ検体かもしれない結果の取消の確かめ待ち（#1169）・取り違えの疑い・印2つ（訂正と医師の確認待ち）・長い氏名とカナで同じ読みの印。サーバーの並び（確かめ待ちがいちばん先、印のあるものが次）。 */
const busyItems: Json[] = [
  row(13, { specimenDoubt: { confirmedByPhysician: false } }),
  row(1, { ...unreached, blockedCorrection: { latestRejectedAt: '2026-12-17T02:00:00+00:00', reason: 'identity-changed', count: 1, rejectionId: 'j950', identitySuspect: true, acknowledged: false } }),
  row(2, { ...unreached, correctionMark, reportReviewState: 'pending-corrected' }),
  row(3, { ...unreached, ...longPatient }),
  ...Array.from({ length: 9 }, (_, i) => row(i + 4)),
]

/** 取消の知らせ：取消の時点の記録が10件（試み9・完了1）、理由が長く、患者の氏名・カナが最も長い。 */
const longNotice: Json = {
  ...row(20, longPatient),
  state: 'completed',
  contactedPatient: true,
  unlinkedAt: '2026-12-11T07:02:00+00:00',
  unlinkedBy: { staffId: 'c-950', displayName: '試験 事務' },
  unlinkReason: '別の患者の検体を取り違えて結び付けていた。'.repeat(20).slice(0, 400),
  recordsAtUnlink: Array.from({ length: 10 }, (_, i) => ({
    actionId: `a950-${i}`,
    entryKind: i === 9 ? 'completion' : 'attempt',
    occurredAt: `2026-12-09T0${i % 9}:10:00+00:00`,
    method: 'phone',
    result: i === 9 ? null : 'not_reached',
    encounterId: null,
    note: '留守番電話につながった。かけ直す時間を家族に聞いた。',
    recordedBy: nurseRef,
    recordedAt: `2026-12-09T0${i % 9}:11:00+00:00`,
    retraction: null,
  })),
}

async function serveLists(page: Page): Promise<void> {
  await page.route(/\/api\/lab-followups(\/count)?(\?.*)?$/, async (route) => {
    if (route.request().method() !== 'GET') return route.fallback()
    const body = new URL(route.request().url()).pathname.endsWith('/count')
      ? { role: busyItems.length, instructed: 0, all: busyItems.length, correctionMarks: 1, blockedCorrections: 1, unlinkNotices: 1 }
      : { totalCount: busyItems.length, correctionMarkCount: 1, blockedCorrectionCount: 1, specimenDoubtCount: 1, unlinkNoticeCount: 1, items: busyItems, unlinkNotices: [longNotice] }
    return route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body) })
  })
}

/**
 * 要素の文字の全体がビューポートの中にあり、行ごとの左・真ん中・右の点を指したときにその要素自身が当たる（切れていない・ほかのものに覆われていない）。
 * toBeInViewport は一部が入るだけで通るので使わない（lessons「画面」#855・#846）。
 */
async function expectWhole(l: Locator, label: string): Promise<void> {
  await expect(l, `${label} が1つに決まらない`).toHaveCount(1)
  const seen = await l.evaluate((el) => {
    const range = document.createRange()
    range.selectNodeContents(el)
    const r = range.getBoundingClientRect()
    const inside = r.width > 0 && r.left >= 0 && r.top >= 0 && r.right <= document.documentElement.clientWidth + 0.5 && r.bottom <= document.documentElement.clientHeight + 0.5
    const onTop = Array.from(range.getClientRects())
      .filter((q) => q.width > 2 && q.height > 2)
      .every((q) =>
        [q.left + 1, q.left + q.width / 2, q.right - 1].every((x) => {
          const hit = document.elementFromPoint(x, q.top + q.height / 2)
          return hit !== null && (el.contains(hit) || hit.contains(el))
        }),
      )
    return { inside, onTop, rect: `${Math.round(r.left)},${Math.round(r.top)}〜${Math.round(r.right)},${Math.round(r.bottom)}` }
  })
  expect(seen.inside && seen.onTop, `${label} がスクロールせずに全部見えない（${seen.rect}）`).toBe(true)
}

type Area = { right: number; top: number; bottom: number; clientWidth: number }

/** 一覧の区画（スクロールする、表のいちばん近い祖先）の見えている範囲。上端は列の見出しの下、下端は画面の下端でも切る。 */
async function listArea(page: Page): Promise<Area> {
  return page.getByRole('table').evaluate((t) => {
    let n: HTMLElement | null = t.parentElement
    while (n !== null && !/(auto|scroll)/.test(getComputedStyle(n).overflowY)) n = n.parentElement
    const el = n ?? document.documentElement
    const r = el.getBoundingClientRect()
    const head = (t as HTMLTableElement).tHead?.getBoundingClientRect()
    return {
      right: Math.min(r.x + el.clientLeft + el.clientWidth, document.documentElement.clientWidth),
      top: head?.bottom ?? r.y,
      bottom: Math.min(r.y + el.clientTop + el.clientHeight, document.documentElement.clientHeight),
      clientWidth: el.clientWidth,
    }
  })
}

/** 縦のスクロールバーが出る日：ヘッドレスの Chromium は描かないので、区画の右に同じ幅（17px）の枠を足して見える幅を狭める（reception-first-view.e2e.ts と同じ）。 */
async function takeScrollbarSpace(page: Page): Promise<void> {
  const before = (await listArea(page)).clientWidth
  await page.getByRole('table').evaluate((t) => {
    let n: HTMLElement | null = t.parentElement
    while (n !== null && !/(auto|scroll)/.test(getComputedStyle(n).overflowY)) n = n.parentElement
    if (n !== null) n.style.borderRight = '17px solid rgb(200 200 200)'
  })
  await expect.poll(async () => (await listArea(page)).clientWidth, 'スクロールバーの分だけ区画の見える幅が狭まらない').toBe(before - 17)
  await page.evaluate(() => new Promise((done) => requestAnimationFrame(() => requestAnimationFrame(() => setTimeout(done, 100)))))
}

/** 行ごとに見えるはずの状態と印（文字）。 */
const marksOf = (i: number): string[] =>
  i === 0
    ? ['対応待ち', '検体の確かめ待ち（医師）', '連絡の前に医師に確かめる']
    : i === 1
      ? ['連絡がつかず残す', '取り込めていない訂正あり', '検体の取り違えの疑い']
      : i === 2
        ? ['連絡がつかず残す', '結果が訂正された', '医師が訂正後の値をまだ確認していません']
        : i === 3
          ? ['連絡がつかず残す', '印なし']
          : ['対応待ち', '印なし']

for (const c of [
  { width: 1366, height: 768, rows: 4 },
  { width: 1366, height: 660, rows: 3 },
] as const) {
  test(`V-10（見た目の読みやすさは画面の確認）：${c.width}×${c.height}・看護師・指示13件（検体の確かめ待ち（#1169）・取り違えの疑い・印2つ・氏名10字とカナ13字と同じ読みの印）・知らせ1件・縦のスクロールバーが出る日に、見出しの行と3種類の件数、範囲、知らせの1行、選んだ行の帯の識別と［患者を開いて対応する］が全部見え、行が${c.rows}行以上入り、見えている行の状態と印の右端が切れない`, async ({ page }) => {
    await page.setViewportSize({ width: c.width, height: c.height })
    await serveLists(page)
    await page.goto('/')
    await loginByScreen(page, 'dev-nurse')
    await openList(page)
    const bodyRows = page.getByRole('table').locator('tbody tr')
    await expect(bodyRows).toHaveCount(busyItems.length)
    await takeScrollbarSpace(page)
    // 選ぶのは、帯の識別が最も長くなる行（氏名10字・カナ13字・同じ読みの印）
    await bodyRows.nth(3).click()

    const m = main(page)
    await expectWhole(m.getByRole('heading', { name: '対応待ち', level: 1 }), '見出し')
    await expectWhole(m.getByRole('button', { name: '一覧を読み直す' }), '［一覧を読み直す］')
    await expectWhole(m.getByText(/\d\d:\d\d 時点の内容/).last(), '時点')
    const range = m.getByRole('group', { name: '範囲' })
    for (const name of ['看護師の対応待ち（13件）', '知らせ（1件）', '閉じたもの']) await expectWhole(range.getByRole('button', { name, exact: true }), `範囲「${name}」`)
    // 見出しの行の件数（訂正・取り込めていない訂正）。「結果が訂正された」は行の印にもあるので、件数の付いた最も内側の要素で探す
    await expectWhole(m.getByText(/結果が訂正された\s*1件/).last(), '結果が訂正された の件数')
    await expectWhole(m.getByText(/取り込めていない訂正\s*1件/).last(), '取り込めていない訂正 の件数')
    await expectWhole(m.getByText(/検体の確かめ待ち\s*1件/).last(), '検体の確かめ待ち の件数')
    await expectWhole(m.getByText(/確かめていない知らせが\s*1件あります/).last(), '知らせの1行')
    await expectWhole(m.getByRole('button', { name: '知らせを開く' }), '［知らせを開く］')

    // 選んだ行の帯：選んだ行の患者の値を、項目ごとに
    const b = band(page)
    await expectWhole(b.getByText('0095003').last(), '帯の患者ID')
    await expectWhole(b.getByText(longPatient.name).last(), '帯の氏名')
    await expectWhole(b.getByText(/1953\/04\/13/).last(), '帯の生年月日')
    await expectWhole(b.getByText(/満73歳/).last(), '帯の年齢')
    await expectWhole(b.getByRole('button', { name: '患者を開いて対応する' }), '［患者を開いて対応する］')

    // 一覧の行：全体が入りきった行だけを数え、その行の状態の文字と印の1つずつの右端が、見える右端の内側にあって覆われていない
    const area = await listArea(page)
    const boxes = await bodyRows.evaluateAll((trs) => trs.map((tr) => ({ top: tr.getBoundingClientRect().top, bottom: tr.getBoundingClientRect().bottom })))
    const whole = boxes.map((r, i) => ({ ...r, i })).filter((r) => r.top >= area.top - 1 && r.bottom <= area.bottom + 1)
    expect(whole.length, `${c.width}×${c.height} で一覧に入りきった行の数`).toBeGreaterThanOrEqual(c.rows)
    expect(whole.map((r) => r.i).slice(0, 3), '印の多い行が見えている行に入っている').toEqual([0, 1, 2])
    for (const { i } of whole) {
      for (const text of marksOf(i)) {
        const mark = bodyRows.nth(i).getByText(text, { exact: true })
        await expectWhole(mark, `行 ${i + 1} の「${text}」`)
        const right = await mark.evaluate((el) => {
          const r = document.createRange()
          r.selectNodeContents(el)
          return r.getBoundingClientRect().right
        })
        expect(right, `行 ${i + 1} の「${text}」の右端が、一覧の見える右端の外`).toBeLessThanOrEqual(area.right + 0.5)
      }
    }

    // 確かめ待ちの行を選んだ帯：患者、印と次にすること、ボタン（#1169 の画面の設計 2節）
    await bodyRows.nth(0).click()
    await expectWhole(b.getByText('0095013').last(), '確かめ待ちの行の帯の患者ID')
    await expectWhole(b.getByText('検体の確かめ待ち（医師）').last(), '帯の印')
    await expectWhole(b.getByText('連絡の前に医師に確かめる').last(), '帯の次にすること')
    await expectWhole(b.getByRole('button', { name: '患者を開いて対応する' }), '確かめ待ちの行の［患者を開いて対応する］')
  })

  test(`V-13（取消の知らせの窓だけ。ほかの3つの窓は #1026）：${c.width}×${c.height}・取消の時点の記録10件・理由400字・メモ500字でも、開いた直後・メモを入れた後・送信中・結果が分からない間に、患者の氏名・患者ID・生年月日と年齢・実行のボタン・［やめる］が全部見える`, async ({ page }) => {
    await page.setViewportSize({ width: c.width, height: c.height })
    await serveLists(page)
    let release: (() => void) | undefined
    const held = new Promise<void>((r) => {
      release = r
    })
    await page.route('**/api/lab-followups/*/unlink-acks', async (route) => {
      await held
      await route.abort('connectionreset')
    })
    await page.goto('/')
    await loginByScreen(page, 'dev-nurse')
    await openList(page)
    await main(page).getByRole('button', { name: '知らせを開く' }).click()
    await main(page).getByRole('button', { name: '確かめたと記録する' }).click()
    const d = ackDialog(page)
    await expect(d).toBeVisible()

    const seen = async (when: string, action: string) => {
      await expectWhole(d.getByText('0095020').last(), `${when}：窓の患者ID`)
      await expectWhole(d.getByText(longPatient.name).last(), `${when}：窓の氏名`)
      await expectWhole(d.getByText(/1970\/03\/10/).last(), `${when}：窓の生年月日`)
      await expectWhole(d.getByText(/満56歳/).last(), `${when}：窓の年齢`)
      await expectWhole(d.getByRole('button', { name: action }), `${when}：［${action}］`)
      await expectWhole(d.getByRole('button', { name: 'やめる' }), `${when}：［やめる］`)
    }
    await seen('開いた直後', '記録する')
    await d.getByRole('textbox', { name: /メモ/ }).fill('訂正の連絡が要るかを医師に確かめた。'.repeat(30).slice(0, 500))
    await seen('メモ500字', '記録する')
    await d.getByRole('button', { name: '記録する' }).click()
    await seen('送信中', '記録しています…')
    release?.()
    // 結果が分からない間：記録したと言わず、知らせが窓の中に見える
    await expect(d.getByRole('alert')).toBeVisible()
    await seen('結果が分からない間', '記録する')
    await expect(page.getByText(/記録しました/)).toHaveCount(0)
  })
}

// ======================================================================
// 実データの流れ：K-11 と、取消の知らせ
// ======================================================================

async function api(page: Page, method: string, path: string, body?: unknown): Promise<{ status: number; json: Json }> {
  const token = (await page.context().cookies()).find((x) => x.name === 'XSRF-TOKEN')?.value ?? ''
  const response = await page.request.fetch(path, {
    method,
    headers: { 'X-XSRF-TOKEN': token, 'Content-Type': 'application/json' },
    data: body === undefined ? undefined : JSON.stringify(body),
  })
  const text = await response.text()
  return { status: response.status(), json: (text === '' ? {} : JSON.parse(text)) as Json }
}

async function apiOk(page: Page, method: string, path: string, body?: unknown): Promise<Json> {
  const r = await api(page, method, path, body)
  expect(r.status, `${method} ${path}`).toBeLessThan(400)
  return r.json
}

async function logout(page: Page): Promise<void> {
  await page.getByRole('banner').getByRole('button', { name: 'ログアウト' }).click()
  await expect(page.getByRole('form', { name: 'ログイン' })).toBeVisible()
}

const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワ'
const pick = (from: string, n: number) => Array.from({ length: n }, () => from[Math.floor(Math.random() * from.length)]).join('')

type Person = { patientId: string; number: string; versionId: string; name: string; kana: string; birthDate: string }
type Reviewer = { staffId: string; departmentId: string }

/** 準備（API。医事職員）：架空の患者と、本日の受付（開く理由を求められないように）を作る。 */
async function prepareVisit(page: Page, who: Reviewer, kana: string, birthDate: string): Promise<Person> {
  const name = '試験 対応'
  const input = { name, nameKana: kana, birthDate, sex: 'male', postalCode: null, address: null, phone: null }
  const first = await api(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), ...input })
  let patient = first.json
  if (first.status === 409) {
    const candidates = ((first.json.candidates ?? []) as { patientId: string }[]).map((x) => x.patientId)
    patient = await apiOk(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), ...input, duplicateDecision: { kind: 'register_as_distinct', candidatePatientIds: candidates } })
  } else {
    expect(first.status).toBeLessThan(400)
  }
  const patientId = String(patient.patientId)
  await apiOk(page, 'POST', '/api/encounters', { requestId: crypto.randomUUID(), patientId, departmentId: who.departmentId, attendingPhysician: who.staffId, visitKind: 'first', identityLinkAcknowledged: false })
  const read = await apiOk(page, 'GET', `/api/patients/${patientId}`)
  return { patientId, number: String(patient.patientNumber).padStart(7, '0'), versionId: String((read.demographicsVersion as Json).versionId), name, kana, birthDate }
}

/** 準備（API。医事職員）：架空の検査会社の結果を1件取り込み、患者に手で結び付ける。報告の ID を返す。 */
async function importAndLink(page: Page, source: string, accession: string, p: Person, reviewer: Reviewer): Promise<string> {
  const day = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Tokyo' }).format(new Date(Date.now() - 24 * 3600_000))
  const file = [
    `H,ZLR,1,${source},B-${accession},${day}T09:00:00+09:00`,
    ['R', accession, '', '', p.name, p.kana, p.birthDate, 'M', day, day, 'HBA1C', 'HbA1c', 'N', '7.40', '%', '4.6', '6.2', '', 'H'].join(','),
    'T,1',
    '',
  ].join('\n')
  const token = (await page.context().cookies()).find((x) => x.name === 'XSRF-TOKEN')?.value ?? ''
  const imported = await page.request.fetch('/api/lab-result-imports', {
    method: 'POST',
    headers: { 'X-XSRF-TOKEN': token },
    multipart: { requestId: crypto.randomUUID(), file: { name: `${accession}.csv`, mimeType: 'text/csv', buffer: Buffer.from(file, 'utf8') } },
  })
  expect(imported.status(), '架空の検査結果の取り込み').toBeLessThan(400)
  const items = (await apiOk(page, 'GET', '/api/lab-reports/unmatched?limit=500')).items as { reportId: string; accessionNo: string }[]
  const reportId = items.find((x) => x.accessionNo === accession)?.reportId
  expect(reportId, `取り込んだ報告 ${accession} が結び付け待ちにない`).toBeDefined()
  await apiOk(page, 'POST', `/api/lab-reports/${reportId}/links`, { requestId: crypto.randomUUID(), patientId: p.patientId, expectedDemographicsVersionId: p.versionId, expectedLinkNo: 1, labOrderId: null, reviewerStaffId: reviewer.staffId, reason: null })
  return String(reportId)
}

/** 準備（API。医師）：結果を確認済みにし、「電話で連絡」（看護師の種類）を指示する。 */
async function reviewAndInstruct(page: Page, reportId: string, p: Person, memo: string): Promise<void> {
  const detail = await apiOk(page, 'GET', `/api/lab-reports/${reportId}`)
  const resultIds = (detail.results as { resultId: string }[]).map((x) => x.resultId)
  const review = await apiOk(page, 'POST', `/api/lab-reports/${reportId}/reviews`, { requestId: crypto.randomUUID(), patientId: p.patientId, linkNo: 1, resultIds })
  const kinds = (await apiOk(page, 'GET', '/api/lab-followup-kinds')).items as { kindId: string; code: string; assigneeRole: string }[]
  const kind = kinds.find((k) => k.assigneeRole === 'nurse' && k.code === 'phone')
  expect(kind, '開発の種に、看護師の種類「電話で連絡」がない').toBeDefined()
  await apiOk(page, 'POST', `/api/lab-reports/${reportId}/follow-ups`, { requestId: crypto.randomUUID(), patientId: p.patientId, linkNo: 1, reviewId: review.reviewId, resultIds, kindId: kind!.kindId, memo, encounterId: null, completeAtVisit: false, occurredAt: null, note: null })
}

type ListBody = { items: { followUpId: string; patientId: string }[]; unlinkNotices: { followUpId: string; patientId: string }[] }
const listOf = async (page: Page) => (await apiOk(page, 'GET', '/api/lab-followups?scope=role&include=open&limit=500')) as unknown as ListBody

/** 左の列の件数（「対応待ち（N件）」の N）。 */
async function navCount(page: Page, label: '対応待ち' | '知らせ'): Promise<number> {
  const button = nav(page).getByRole('button', { name: new RegExp(`^${label}（\\d+件）$`) })
  await expect(button).toHaveCount(1)
  return Number(/（(\d+)件）/.exec((await button.textContent()) ?? '')?.[1])
}

test("K-11・HZ-570・HZ-572・HZ-574・FS-7（取消の知らせだけ）：看護師が一覧から同じ読みの P1・P1' を見分けて P1 を開き、5手・画面1つで対応済みにする。続けて P1 を開いたまま、P1' の取消の知らせを確かめたと記録すると、P1' の知らせだけに記録され、件数が減り、フォーカスが残る", async ({ page }) => {
  // 流している途中で日付をまたぐと受付が「本日」でなくなり、患者を開く理由を求められる。case01.e2e.ts と同じ形でよける
  const dateHeader = (await page.request.get('/')).headers()['date']
  expect(dateHeader, 'サーバーの応答に Date の見出しがない').toBeDefined()
  const wait = waitBeforeDayChange(new Date(String(dateHeader)))
  test.setTimeout(300_000 + wait)
  if (wait > 0) await page.waitForTimeout(wait)
  await page.setViewportSize({ width: 1366, height: 768 })

  // ---- 準備（API） ----
  await page.goto('/')
  await loginByScreen(page, 'dev-admin')
  const source = `F${pick('ABCDEFGHJKLMNPQRSTUVWXYZ23456789', 6)}`
  await apiOk(page, 'POST', '/api/admin/lab-result-sources', { code: source, name: `架空検査センター ${source}`, format: 'zero-fictional-v1', active: true })
  await logout(page)

  await loginByScreen(page, 'dev-clerk')
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const reviewer = { staffId: options.physicians.find((x) => x.displayName === '架空 医師')!.staffId, departmentId: options.departments.find((x) => x.name === '内科')!.id }
  const kana = `カクウ ${pick(letters, 5)}`
  const p1 = await prepareVisit(page, reviewer, kana, '1958-03-14')
  const p1dash = await prepareVisit(page, reviewer, kana, '1961-07-02')
  const reportOpen = await importAndLink(page, source, `${source}-1`, p1, reviewer)
  const reportWrong = await importAndLink(page, source, `${source}-2`, p1dash, reviewer)
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  await reviewAndInstruct(page, reportOpen, p1, `${source} 予約の前倒しの相談`)
  await reviewAndInstruct(page, reportWrong, p1dash, `${source} 食事の聞き取り`)
  await logout(page)

  // P1' には電話で伝え終えた。その後に、別の患者の結果だったと分かって結び付けを取り消した
  await loginByScreen(page, 'dev-nurse')
  const toldId = (await listOf(page)).items.find((x) => x.patientId === p1dash.patientId)!.followUpId
  await apiOk(page, 'POST', `/api/lab-followups/${toldId}/actions`, { requestId: crypto.randomUUID(), patientId: p1dash.patientId, entryKind: 'completion', occurredAt: new Date().toISOString(), method: 'phone', result: null, note: null, encounterId: null, retractsActionId: null })
  await logout(page)
  await loginByScreen(page, 'dev-clerk')
  await apiOk(page, 'POST', `/api/lab-reports/${reportWrong}/links/1/unlink`, { requestId: crypto.randomUUID(), patientId: p1dash.patientId, reason: '別の患者の検体だった' })
  await logout(page)

  // ---- 看護師：患者を開かずに気づく（HZ-574） ----
  await loginByScreen(page, 'dev-nurse')
  const openBefore = await navCount(page, '対応待ち')
  const noticesBefore = await navCount(page, '知らせ')
  expect(openBefore).toBeGreaterThanOrEqual(1)
  expect(noticesBefore).toBeGreaterThanOrEqual(1)
  const p1Id = (await listOf(page)).items.find((x) => x.patientId === p1.patientId)!.followUpId
  await openList(page)
  const p1Row = page.getByRole('row').filter({ hasText: p1.number })
  await expect(p1Row).toHaveCount(1)
  await expect(p1Row).toContainText('1958/03/14')
  await expect(p1Row).toContainText('同じ読みの患者あり')
  await expect(page.getByRole('row').filter({ hasText: p1dash.number })).toHaveCount(0) // P1' は知らせの側にだけ出る

  // ---- K-11：対応待ちの一覧を開いた状態 → 対応済みになった ----
  const meter = caseMeter(page)
  await meter.scene('K-11 連絡して対応済みにする', '看護師')
  await meter.click(p1Row)
  await expect(band(page)).toContainText(p1.number)
  await meter.click(band(page).getByRole('button', { name: '患者を開いて対応する' }))
  await meter.ready(page.getByRole('heading', { name: new RegExp(`^結果への対応\\s*対象：患者ID ${p1.number}`) }))
  await expect(page.getByRole('region', { name: '開いている患者' })).toContainText(p1.number)
  await expect(page.getByText(`${source} 予約の前倒しの相談`).first()).toBeVisible()
  await meter.click(main(page).getByRole('button', { name: '対応済みにする' }))
  const complete = page.getByRole('dialog', { name: '対応済みにする' })
  await expect(complete).toContainText(p1.number)
  const method = complete.getByRole('combobox', { name: /伝えた方法/ })
  await meter.click(method) // 方法を選ぶ（選び肢を開く操作と選ぶ操作を合わせて1手。13.10）
  await method.selectOption('phone')
  await meter.click(complete.getByRole('button', { name: '対応済みにする' }))
  await meter.ready(page.getByText(/対応済みにしました/).first())
  const [count] = await meter.finish()
  console.log(`K-11：操作 ${count!.operations}・画面の移り変わり ${count!.screenChanges}・待ち ${count!.waitsMs.join('・')}ms`)
  expect(count!.operations, 'K-11 の操作の数（目標5）').toBeLessThanOrEqual(5)
  expect(count!.screenChanges, 'K-11 の画面の移り変わり（目標1）').toBeLessThanOrEqual(1)
  expect((await apiOk(page, 'GET', `/api/patients/${p1.patientId}/lab-followups/${p1Id}`)).state).toBe('completed')

  // ---- P1 を開いたまま、P1' の取消の知らせを確かめたと記録する ----
  await nav(page).getByRole('button', { name: /^知らせ/ }).click()
  await expect(page.getByRole('region', { name: `知らせ（${noticesBefore}件）` })).toContainText(p1dash.number)
  await expect(page.getByRole('region', { name: '開いている患者' })).toContainText(p1.number)
  // P1' の知らせ1件の囲み：患者IDと、［確かめたと記録する］を1つだけ含む、最も内側の要素
  const notice = page.getByRole('region', { name: /^知らせ（/ }).locator(':scope *').filter({ hasText: p1dash.number }).filter({ has: page.getByRole('button', { name: '確かめたと記録する' }) }).last()
  await expect(notice.getByRole('button', { name: '確かめたと記録する' })).toHaveCount(1)
  await expect(notice).toContainText('この患者に、別の患者の結果を伝えた可能性があります')
  await notice.getByRole('button', { name: '確かめたと記録する' }).click()
  const d = ackDialog(page)
  await expect(d).toContainText(p1dash.number)
  await expect(d).toContainText('1961/07/02')
  await expect(d).not.toContainText(p1.number)
  await expect(d.getByRole('button', { name: 'やめる' })).toBeFocused()
  const sent = page.waitForRequest((r) => r.method() === 'POST' && r.url().includes('/unlink-acks'))
  await d.getByRole('button', { name: '記録する' }).click()
  const request = await sent
  expect(new URL(request.url()).pathname).toBe(`/api/lab-followups/${toldId}/unlink-acks`)
  expect((request.postDataJSON() as Json).patientId).toBe(p1dash.patientId)
  await expect(d).toHaveCount(0)
  await expect(main(page).getByRole('status').filter({ hasText: '記録しました' })).toContainText(p1dash.number)
  expect(await page.evaluate(() => document.activeElement === null || document.activeElement === document.body), 'FS-7：記録の後のフォーカスがページの外（body）に落ちた').toBe(false)

  // 記録は P1' の知らせだけに付き、件数が減り、読み込み直しても戻らない
  await expect.poll(() => navCount(page, '知らせ')).toBe(noticesBefore - 1)
  expect((await listOf(page)).unlinkNotices.some((x) => x.followUpId === toldId)).toBe(false)
  await page.reload()
  await expect.poll(() => navCount(page, '対応待ち')).toBe(openBefore - 1)
  await openList(page)
  await expect(page.getByRole('row').filter({ hasText: p1.number })).toHaveCount(0)
})
