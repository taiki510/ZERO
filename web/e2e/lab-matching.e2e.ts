// 検査結果の取り込みと照合の画面（#713。リスクA。docs/specs/lab-results-import.md 13.12）の通し試験。
// 実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。架空の患者・架空の検査会社・架空の検査だけを使う。
//   本物のサーバー：LI-V1（V-34）、LI-V8 の (a)、LI-V9、LI-V10 の (a)・(c)（結び付けと取消）、LI-V13、LI-V14（取り消した直後）。
//   応答を差し替える：LI-V2（V-35）、LI-V3（V-36）、LI-V4（V-37）。確かめる状態（20件、長い氏名、違う欄6つ、指示5件）を決めた形で出すため
//   （missed-lab.e2e.ts と同じ形。応答の項目は LabResultsEndpoints.cs の写し）。
// 「見える」は、文字の全部の行が、画面とスクロールする区画の中に入り、上に何も重なっていないこと（1px までのずれは許す）。
// ヘッドレスの Chromium はスクロールバーを描かないので、縦のスクロールバーが幅を取る場合はここでは確かめない（画面の確認で見る）。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e lab-matching
import type { Locator, Page, Route } from '@playwright/test'
import { waitBeforeDayChange } from './support/caseClock.ts'
import { loginByScreen, type DevUserId } from './support/devApp.ts'
import { expect, test } from './support/test.ts'

type Json = Record<string, unknown>

const sizes = [
  { width: 1366, height: 768 },
  { width: 1366, height: 660 },
] as const
const nav = (page: Page) => page.getByRole('navigation', { name: '業務の行き先' })
const main = (page: Page) => page.getByRole('main')
const bodyRows = (page: Page) => main(page).getByRole('row').filter({ hasNot: page.getByRole('columnheader') })
const linkDialog = (page: Page) => page.getByRole('dialog', { name: '検査結果を患者に結び付ける' })
const unlinkDialog = (page: Page) => page.getByRole('dialog', { name: '結び付けを取り消す' })

// ---- 見えているか（missed-lab.e2e.ts と同じ判定） ----

async function hiddenBecause(target: Locator): Promise<string | null> {
  return target.evaluate((el) => {
    const range = document.createRange()
    range.selectNodeContents(el)
    const boxes = Array.from(range.getClientRects()).filter((r) => r.width > 0 && r.height > 0)
    if (boxes.length === 0 || el instanceof HTMLButtonElement) boxes.push(el.getBoundingClientRect())
    const clip = { left: 0, top: 0, right: window.innerWidth, bottom: window.innerHeight }
    for (let n: Element | null = el; n !== null && n !== document.documentElement; n = n.parentElement) {
      const style = getComputedStyle(n)
      if (n === el || (style.overflowX === 'visible' && style.overflowY === 'visible')) continue
      const r = n.getBoundingClientRect()
      if (style.overflowX !== 'visible') {
        clip.left = Math.max(clip.left, r.left)
        clip.right = Math.min(clip.right, r.right)
      }
      if (style.overflowY !== 'visible') {
        clip.top = Math.max(clip.top, r.top)
        clip.bottom = Math.min(clip.bottom, r.bottom)
      }
    }
    for (const b of boxes) {
      if (b.left < clip.left - 1 || b.right > clip.right + 1 || b.top < clip.top - 1 || b.bottom > clip.bottom + 1) {
        return `はみ出している（上${Math.round(b.top)} 下${Math.round(b.bottom)}、見える範囲 上${Math.round(clip.top)} 下${Math.round(clip.bottom)}）`
      }
      const hit = document.elementFromPoint((b.left + b.right) / 2, (b.top + b.bottom) / 2)
      if (hit !== null && !el.contains(hit) && !hit.contains(el)) return `ほかの要素（${hit.tagName}）が重なっている`
    }
    return null
  })
}
async function expectSeen(items: [string, Locator][]): Promise<void> {
  for (const [name, target] of items) {
    await expect(target, `${name} がない`).not.toHaveCount(0)
    expect.soft(await hiddenBecause(target.first()), `${name} の全部が見えない`).toBeNull()
  }
}
/** 上から続けて入りきった行の数（見出しと、下に留めた帯に隠れた行は数えない）。 */
async function fullRows(rows: Locator): Promise<number> {
  let n = 0
  for (const row of await rows.all()) {
    if ((await hiddenBecause(row)) !== null) break
    n++
  }
  return n
}

// ---- 準備（公開の API） ----

async function api(page: Page, method: string, path: string, body?: unknown): Promise<{ status: number; json: Json }> {
  const token = (await page.context().cookies()).find((x) => x.name === 'XSRF-TOKEN')?.value ?? ''
  const response = await page.request.fetch(path, { method, headers: { 'X-XSRF-TOKEN': token }, ...(body === undefined ? {} : { data: body }) })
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
const daysAgo = (n: number) => new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Tokyo' }).format(new Date(Date.now() - n * 24 * 3600_000))
const slash = (day: string) => day.replaceAll('-', '/')

type Person = { patientId: string; number: string; name: string; kana: string; birthDate: string }
async function register(page: Page, kana: string, birthDate: string): Promise<Person> {
  const name = '試験 照合'
  const input = { name, nameKana: kana, birthDate, sex: 'male', postalCode: null, address: null, phone: null }
  let r = await api(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), ...input })
  if (r.status === 409) {
    const candidatePatientIds = ((r.json.candidates ?? []) as { patientId: string }[]).map((x) => x.patientId)
    r = await api(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), ...input, duplicateDecision: { kind: 'register_as_distinct', candidatePatientIds } })
  }
  expect(r.status, '架空の患者の登録').toBeLessThan(400)
  const patientId = String(r.json.patientId)
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as { departments: { id: string }[]; physicians: { staffId: string }[] }
  // 本日の受付を作る（開く理由を求められないように）
  await apiOk(page, 'POST', '/api/encounters', { requestId: crypto.randomUUID(), patientId, departmentId: options.departments[0]!.id, attendingPhysician: options.physicians[0]!.staffId, visitKind: 'first', identityLinkAcknowledged: false })
  return { patientId, number: String(r.json.patientNumber).padStart(7, '0'), name, kana, birthDate }
}

type FileReport = { accession: string; who: { name: string; kana: string; birthDate: string }; urgent?: boolean; collected?: string; reported?: string }
let batch = 0
function fileOf(source: string, reports: FileReport[]): { name: string; mimeType: string; buffer: Buffer } {
  const text = [
    `H,ZLR,1,${source},B${++batch},${daysAgo(1)}T09:00:00+09:00`,
    ...reports.map((r) => ['R', r.accession, '', '', r.who.name, r.who.kana, r.who.birthDate, 'M', r.collected ?? daysAgo(3), r.reported ?? daysAgo(2), 'HBA1C', 'HbA1c', 'N', '7.40', '%', '4.6', '6.2', '', r.urgent === true ? 'HH' : 'H'].join(',')),
    `T,${reports.length}`,
    '',
  ].join('\n')
  return { name: `${source}-${batch}.csv`, mimeType: 'text/csv', buffer: Buffer.from(text, 'utf8') }
}
async function importByApi(page: Page, source: string, reports: FileReport[]): Promise<void> {
  const token = (await page.context().cookies()).find((x) => x.name === 'XSRF-TOKEN')?.value ?? ''
  const r = await page.request.fetch('/api/lab-result-imports', { method: 'POST', headers: { 'X-XSRF-TOKEN': token }, multipart: { requestId: crypto.randomUUID(), file: fileOf(source, reports) } })
  expect(r.status(), '架空の検査結果の取り込み').toBeLessThan(400)
}
/** 日付をまたぐ時間帯をよけ、管理者で架空の検査会社を登録し、医事職員でログインする。 */
async function start(page: Page, size: { width: number; height: number } = sizes[0]): Promise<string> {
  const date = (await page.request.get('/')).headers()['date']
  expect(date, 'サーバーの応答に Date の見出しがない').toBeDefined()
  const wait = waitBeforeDayChange(new Date(String(date)))
  test.setTimeout(300_000 + wait)
  if (wait > 0) await page.waitForTimeout(wait)
  await page.setViewportSize(size)
  await page.goto('/')
  await loginByScreen(page, 'dev-admin')
  const source = `L${pick('ABCDEFGHJKLMNPQRSTUVWXYZ23456789', 6)}`
  await apiOk(page, 'POST', '/api/admin/lab-result-sources', { code: source, name: `架空検査センター ${source}`, format: 'zero-fictional-v1', active: true })
  await logout(page)
  await loginByScreen(page, 'dev-clerk')
  return source
}
const stranger = () => ({ name: '架空 未登録', kana: `カクウ ${pick(letters, 6)}`, birthDate: '1949-11-30' })

// ---- 画面の操作 ----

async function openImport(page: Page): Promise<void> {
  const entry = nav(page).getByRole('button', { name: '検査結果の取り込み' })
  await expect(entry).toBeVisible() // 行き先がなければ、試験の持ち時間いっぱい待たずに落とす
  await entry.click()
  await expect(page.getByRole('heading', { name: '検査結果の取り込み', level: 1 })).toBeVisible()
}
async function importByScreen(page: Page, file: { name: string; mimeType: string; buffer: Buffer }): Promise<void> {
  await page.locator('input[type=file]').setInputFiles(file)
  await main(page).getByRole('button', { name: '取り込む', exact: true }).click()
}
async function openList(page: Page): Promise<void> {
  const entry = nav(page).getByRole('button', { name: /^照合できなかった結果/ })
  await expect(entry).toBeVisible()
  await entry.click()
  await expect(page.getByRole('heading', { name: /^照合できなかった結果/, level: 1 })).toBeVisible()
}
async function openReport(page: Page, accession: string): Promise<void> {
  await openList(page)
  await main(page).getByRole('textbox', { name: /受付番号/ }).fill(accession)
  await main(page).getByRole('button', { name: '患者を開く', exact: true }).click()
  await expect(page.getByRole('heading', { name: /^検査結果の報告/, level: 1 })).toBeVisible()
  await expect(main(page)).toContainText(accession)
}
/** 一覧の行から LM2 を開き、カナで探して患者を選び、「指示を選ばずに結び付ける」を選ぶ。 */
async function choosePatient(page: Page, accession: string, p: Person): Promise<void> {
  await openList(page)
  await bodyRows(page).filter({ hasText: accession }).click()
  await main(page).getByRole('button', { name: '患者を選んで結び付ける' }).click()
  await expect(main(page).getByRole('textbox', { name: /^カナ/ })).toHaveValue(p.kana)
  await main(page).getByRole('textbox', { name: /^生年月日/ }).fill('')
  await main(page).getByRole('button', { name: '探す', exact: true }).click()
  await bodyRows(page).filter({ hasText: p.number }).getByRole('button', { name: /この患者を選ぶ/ }).click()
  await main(page).getByRole('radio', { name: /指示を選ばずに結び付ける/ }).check()
}
/** 確認する医師の候補（名前）。 */
async function reviewers(page: Page): Promise<string[]> {
  const list = main(page).getByRole('combobox', { name: /確認する医師/ })
  await expect.poll(async () => (await list.getByRole('option').allTextContents()).filter((x) => x.includes('架空')).length).toBeGreaterThanOrEqual(2)
  return (await list.getByRole('option').allTextContents()).filter((x) => x.includes('架空'))
}
async function openLinkDialog(page: Page, reviewer: string): Promise<Locator> {
  await main(page).getByRole('combobox', { name: /確認する医師/ }).selectOption({ label: reviewer })
  await main(page).getByRole('button', { name: '内容を確かめて結び付ける' }).click()
  await expect(linkDialog(page)).toBeVisible()
  return linkDialog(page)
}
/** 左の列の件数。 */
async function navCount(page: Page): Promise<{ total: number; urgent: number }> {
  const button = nav(page).getByRole('button', { name: /^照合できなかった結果（\d+件/ })
  await expect(button).toHaveCount(1)
  const text = ((await button.textContent()) ?? '').replace(/\s/g, '')
  return { total: Number(/（(\d+)件/.exec(text)?.[1]), urgent: Number(/緊急の印(\d+)件/.exec(text)?.[1] ?? 0) }
}
const focusKept = async (page: Page) => expect(await page.evaluate(() => document.activeElement !== null && document.activeElement !== document.body), 'フォーカスがページの外（body）に落ちた').toBe(true)

// ======================================================================
// 本物のサーバーで
// ======================================================================

for (const size of sizes) {
  test(`REQ-601・LI-V1（V-34）・LI-V8 の (a)：${size.width}×${size.height} で、取り込みの結果・照合できなかった件数・開く操作がスクロールせずに見え、フォーカスが見出しにある。拒まれた直後は5つの段が見える（採取日だけが違う訂正）`, async ({ page }) => {
    const source = await start(page, size)
    const [a, b] = [stranger(), stranger()]
    await openImport(page)
    await importByScreen(page, fileOf(source, [{ accession: `${source}-1`, who: a, urgent: true }, { accession: `${source}-2`, who: b }]))
    const heading = main(page).getByRole('heading', { name: '取り込みの結果' })
    await expect(heading).toBeFocused()
    await expectSeen([
      ['取り込みの結果の見出し', heading],
      ['取り込んだ時刻', main(page).getByText(/取り込みました（\d\d:\d\d）/)],
      ['件数の文', main(page).getByText(/報告\s*2件/)],
      ['照合できなかった件数', main(page).getByText(/照合できなかった結果が\s*2件あります/)],
      ['一覧全体の件数と緊急の件数', main(page).getByText(/一覧には、前からのものと合わせて\s*\d+件あります（うち検査会社の緊急の印あり\s*\d+件）/)],
      ['［照合できなかった結果を開く］', main(page).getByRole('button', { name: '照合できなかった結果を開く' })],
    ])

    // 採取日だけが違う訂正：検体の取り違えの疑いとして、ファイルの全部を拒む
    await importByScreen(page, fileOf(source, [{ accession: `${source}-1`, who: a, urgent: true, collected: daysAgo(4), reported: daysAgo(1) }]))
    await expect(main(page).getByText(/患者・検体の情報（採取日）が前の報告と違います/).first()).toBeVisible() // 「これまでの取り込み」の行にも同じ理由が出る
    await expect(heading).toBeFocused()
    await expectSeen([
      ['1 取り込めなかったこと', main(page).getByText(/取り込めませんでした。\s*このファイルの結果は、1件も取り込まれていません。/)],
      ['2 理由', main(page).getByText(/患者・検体の情報（採取日）が前の報告と違います/)],
      ['3 次にすること', main(page).getByText(/検査会社に確かめ、直したファイルを取り込んでください。/)],
      ['3 取り違えの疑い', main(page).getByText(/検体の取り違えの疑いがあります/)],
      ['4 緊急の結果の扱い', main(page).getByText('緊急の結果は、検査会社からの連絡で別に扱ってください。')],
      ['5 報告を開く操作', main(page).getByRole('button', { name: new RegExp(`${source}-1\\s*の報告を開く`) })],
    ])
    await expect(main(page)).not.toContainText('collectedOn')
    await expect(main(page)).not.toContainText('不明な欄')
  })
}

test('REQ-601・LI-V9：取り込みが終わった後に応答が失われたら、入っていないと言わず、同じ操作として送り直して「取り込み済み」と出る。報告は二重に入らない', async ({ page }) => {
  const source = await start(page)
  await openImport(page)
  let dropped = 0
  await page.route('**/api/lab-result-imports', async (route) => {
    if (route.request().method() !== 'POST' || dropped > 0) return route.fallback()
    dropped++
    const done = await route.fetch() // サーバーでは入り終えている
    expect(done.status()).toBe(201)
    await route.abort('connectionreset')
  })
  await importByScreen(page, fileOf(source, [{ accession: `${source}-1`, who: stranger() }]))
  await expect(main(page).getByText(/取り込みが終わったか、確かめられませんでした/)).toBeVisible()
  await expect(main(page)).not.toContainText('1件も取り込まれていません')
  await main(page).getByRole('button', { name: 'もう一度取り込む' }).click()
  await expect(main(page).getByText(/取り込み済みです。\s*今回は何も足していません。/)).toBeVisible()
  await openList(page)
  await expect(bodyRows(page).filter({ hasText: `${source}-1` })).toHaveCount(1)
})

test("REQ-602・HZ-521・LI-V13・LI-V14（取り消した直後）：同じ読みの P1・P1' を見分けて P1' に結び付け、取り消すと、結び付いていないことに替わる。左の列の件数が、受付一覧を開いたままでも変わる", async ({ page }) => {
  const source = await start(page)
  const kana = `カクウ ${pick(letters, 6)}`
  const p1 = await register(page, kana, '1958-03-14')
  const p1dash = await register(page, kana, '1961-07-02')
  await page.reload()
  const before = await navCount(page)
  await openImport(page)
  await importByScreen(page, fileOf(source, [{ accession: `${source}-1`, who: { ...p1dash }, urgent: true }]))
  await expect(main(page).getByRole('heading', { name: '取り込みの結果' })).toBeFocused()
  const reception = nav(page).getByRole('button', { name: /受付一覧/ })
  await reception.click()
  await expect.poll(() => navCount(page)).toEqual({ total: before.total + 1, urgent: before.urgent + 1 })

  await choosePatient(page, `${source}-1`, p1dash)
  const table = main(page).getByRole('table').filter({ hasText: '比べた結果' })
  await expect(table).toContainText(p1dash.number)
  await expect(table).not.toContainText(p1.number)
  await expect(table.getByRole('row').filter({ hasText: '生年月日' })).toContainText('1961/07/02')
  const d = await openLinkDialog(page, (await reviewers(page))[0]!)
  await expect(d).toContainText(p1dash.number)
  await expect(d).toContainText('1961/07/02')
  await expect(d).not.toContainText(p1.number)
  await expect(d.getByRole('button', { name: 'やめる' })).toBeFocused()
  const sent = page.waitForRequest((r) => r.method() === 'POST' && r.url().endsWith('/links'))
  await d.getByRole('button', { name: '結び付ける', exact: true }).click()
  expect(((await sent).postDataJSON() as Json).patientId).toBe(p1dash.patientId)
  await expect(main(page).getByText(new RegExp(`患者ID ${p1dash.number}）に結び付けました`))).toBeVisible()
  await focusKept(page)
  await expect(bodyRows(page).filter({ hasText: `${source}-1` })).toHaveCount(0)
  await reception.click()
  await expect.poll(() => navCount(page)).toEqual(before)

  await openReport(page, `${source}-1`)
  await expect(main(page).getByText(/の［検査結果］に出ます/)).toBeVisible()
  await main(page).getByRole('button', { name: '結び付けを取り消す' }).click()
  await expect(unlinkDialog(page)).toContainText(p1dash.number)
  await unlinkDialog(page).getByRole('textbox', { name: /理由/ }).fill('別の患者の検体だった')
  await unlinkDialog(page).getByRole('button', { name: '結び付けを取り消す' }).click()
  await expect(main(page).getByText(new RegExp(`患者ID ${p1dash.number}）との結び付けを取り消しました`))).toBeVisible()
  await focusKept(page)
  await expect(main(page).getByText(/の［検査結果］に出ます/)).toHaveCount(0)
  await expect(main(page).getByText(/医師の［検査結果］には出ていません/)).toBeVisible()
  await expect(main(page).getByText(/この結果は、どの患者にも結び付いていません/)).toBeVisible()
  await reception.click()
  await expect.poll(() => navCount(page)).toEqual({ total: before.total + 1, urgent: before.urgent + 1 })
})

/** 最初の1回だけ、応答を失い、送った中身を後で記録できるように持つ（まだサーバーに届いていない要求）。 */
async function holdFirst(page: Page, url: RegExp): Promise<() => Promise<void>> {
  let held: { path: string; body: unknown } | undefined
  await page.route(url, async (route) => {
    if (route.request().method() !== 'POST' || held !== undefined) return route.fallback()
    held = { path: new URL(route.request().url()).pathname, body: route.request().postDataJSON() }
    await route.abort('connectionreset')
  })
  return async () => {
    expect(held, '最初の要求が送られていない').toBeDefined()
    await apiOk(page, 'POST', held!.path, held!.body)
  }
}

test('REQ-602・HZ-521・LI-V10 の (a)・(c)（結び付け）：応答がないまま閉じると「後から記録されることがあります」と出し、後から記録された最初の操作の医師を、変えた医師の代わりに正しく出す', async ({ page }) => {
  const source = await start(page)
  const p = await register(page, `カクウ ${pick(letters, 6)}`, '1961-07-02')
  await importByApi(page, source, [{ accession: `${source}-1`, who: p }])
  const recordLate = await holdFirst(page, /\/links$/)
  await choosePatient(page, `${source}-1`, p)
  const [first, second] = await reviewers(page)
  let d = await openLinkDialog(page, first!)
  await d.getByRole('button', { name: '結び付ける', exact: true }).click()
  await expect(d.getByText(/結び付けられたか、確かめられませんでした/)).toBeVisible()
  await d.getByRole('button', { name: 'やめる' }).click()
  await expect(main(page).getByText(/の時点では、どの患者にも結び付いていません/)).toBeVisible()
  await expect(main(page).getByText(/送った操作が、後から記録されることがあります/)).toBeVisible()
  // 医師を変えて開き直した後に、最初の操作が記録される
  d = await openLinkDialog(page, second!)
  await recordLate()
  await d.getByRole('button', { name: '結び付ける', exact: true }).click()
  await expect(main(page).getByText(/あなたが先に結び付けています/)).toBeVisible()
  await expect(main(page).getByText(new RegExp(`確認する医師：?\\s*${first!.trim()}`)).first()).toBeVisible()
  await expect(main(page).getByText(new RegExp(`に結び付けました。\\s*確認する医師：?\\s*${second!.trim()}`))).toHaveCount(0)
})

test('REQ-602・LI-V10 の (a)・(c)（取消）：応答がないまま閉じると「まだ結び付いています」と時刻を付けて出し、後から記録されたら、記録された理由を出す', async ({ page }) => {
  const source = await start(page)
  const p = await register(page, `カクウ ${pick(letters, 6)}`, '1961-07-02')
  await importByApi(page, source, [{ accession: `${source}-1`, who: p }])
  await choosePatient(page, `${source}-1`, p)
  const d = await openLinkDialog(page, (await reviewers(page))[0]!)
  await d.getByRole('button', { name: '結び付ける', exact: true }).click()
  await expect(main(page).getByText(/に結び付けました/)).toBeVisible()

  const recordLate = await holdFirst(page, /\/unlink$/)
  await openReport(page, `${source}-1`)
  const askUnlink = async (reason: string) => {
    await main(page).getByRole('button', { name: '結び付けを取り消す' }).click()
    await unlinkDialog(page).getByRole('textbox', { name: /理由/ }).fill(reason)
    return unlinkDialog(page)
  }
  let u = await askUnlink('最初の理由')
  await u.getByRole('button', { name: '結び付けを取り消す' }).click()
  await expect(u.getByText(/取り消せたか、確かめられませんでした/)).toBeVisible()
  await expect(u.getByRole('textbox', { name: /理由/ })).not.toBeEditable()
  await u.getByRole('button', { name: 'やめる' }).click()
  await expect(main(page).getByText(/\d\d:\d\d の時点では、まだ/)).toBeVisible()
  await expect(main(page).getByText(/送った取消が、後から記録されることがあります/)).toBeVisible()
  u = await askUnlink('直した理由')
  await recordLate()
  await u.getByRole('button', { name: '結び付けを取り消す' }).click()
  await expect(main(page).getByText(/あなたが先に取り消しています/)).toBeVisible()
  await expect(main(page)).toContainText('最初の理由')
  await expect(main(page)).not.toContainText('直した理由')
})

// ======================================================================
// 応答を差し替えて、見える範囲を測る
// ======================================================================

const long = { name: '架空川原　美知恵莉', nameKana: 'カクウガワ　ジュンイチロウエモ', birthDate: '1951-06-15' }
const accession = 'K-20261221-005212345' // 20字（書式の上限）
const doctor = { staffId: 'd-713', displayName: '架空川原　美知恵莉' }
const clerkRef = { staffId: 'c-713', displayName: '架空 美咲' }
const subject = { ...long, sex: 'F', patientNumber: '9900101', orderRef: '6f1c2a90-4d1e-4b7e-9a51-0c2d7e3b8f10' }
const chosen = { patientId: 'p-713', patientNumber: '9900102', ...long, birthDate: '1961-07-02', age: 65, sex: 'male', hasSameKana: true, hasActiveIdentityLink: false }
const tests = Array.from({ length: 12 }, (_, i) => `架空検査${i + 1}`)
const blocked = { latestRejectedAt: '2026-12-22T00:12:00Z', reason: 'identity-changed', count: 1 }

const listItems = Array.from({ length: 20 }, (_, i): Json => ({
  reportId: `r713-${i}`, sourceName: '架空臨床検査センター 第二検査所', accessionNo: i === 1 ? accession : `K-20261221-${String(5300 + i)}`,
  subject: i === 2 ? { ...subject, name: '', patientNumber: null, orderRef: null } : i % 2 === 1 ? subject : { ...subject, name: `架空 患者${i}`, nameKana: `カクウ ${letters[i]}コ` },
  collectedOn: '2026-12-21', reportedOn: '2026-12-22', itemNames: tests.join('・'), hasUrgentFlag: i < 2, hasAbnormalFlag: true, reason: i === 3 ? 'unlinked' : 'patient-order-mismatch', unlinkedAt: i === 3 ? '2026-12-22T06:30:00Z' : null,
  importedAt: '2026-12-22T06:20:00Z', blockedCorrection: i === 1 || i === 2 ? blocked : null,
}))
const link = (over: Json = {}): Json => ({
  linkNo: 1, patientId: chosen.patientId, patient: chosen, labOrderId: null, order: null, method: 'manual', identityDiffer: true, differingFields: ['patientNumber', 'orderRef', 'birthDate', 'sex', 'kana', 'collectedOn'],
  reason: '理'.repeat(500), reviewer: doctor, linkedBy: clerkRef, linkedAt: '2026-12-22T06:24:00Z', byMe: false, unlink: null, reviews: [{ reviewId: 'rv-713', reviewedBy: doctor, reviewedAt: '2026-12-22T07:10:00Z', byMe: false }],
  sameSpecimenLinks: [], ...((over.unlink ?? null) === null ? { previousUnlinks: [], sameSpecimenUnlinked: false } : {}), ...over, // 同じ検体かもしれない別の報告（#1145。7.7）。既定は、当たる報告がない場合
})
const detail = (links: Json[]): Json => ({
  patientId: links.length > 0 ? chosen.patientId : null, reportId: 'r713-1', accessionNo: accession, source: { sourceId: 's-713', code: 'KKC', name: '架空臨床検査センター 第二検査所' }, subject, collectedOn: '2026-12-21', reportedOn: '2026-12-22',
  initialOutcome: 'unmatched', unmatchedReason: 'patient-order-mismatch', reviewState: links.length > 0 ? 'reviewed' : null, correctionState: 'none', blockedCorrections: [{ rejectionId: 'rej-713', rejectedAt: blocked.latestRejectedAt, reason: blocked.reason }],
  orderedTests: [], revisions: [{ revisionNo: 1, reportedOn: '2026-12-22', importedAt: '2026-12-22T06:20:00Z' }], valuesWithheld: true, links, itemNames: tests,
})
const preview: Json = {
  patientId: chosen.patientId, demographicsVersionId: 'v-713', reportId: 'r713-1', patient: chosen, subject, differences: { patientNumber: true, birthDate: true, sex: true, kana: true }, fileOrderRef: subject.orderRef, orderRefDiffersWithoutOrder: true,
  orders: Array.from({ length: 5 }, (_, i) => ({ labOrderId: `o713-${i}`, serviceDate: `2026-12-2${2 - (i % 3)}`, author: doctor, testNames: tests.slice(0, 6 + i).join('・'), matchesFileOrderRef: false, orderRefDiffers: true, collectedBeforeOrder: i % 3 === 0, identityDiffers: true })),
  sameSpecimenUnlinks: [], // 別の報告で取り消した、同じ検体と見なせる結び付け（#1133）
}
type Fake = { linked?: boolean; links?: Json[]; /** 並べ（7.4）の応答に足す項目。 */ preview?: Json; post?: (route: Route) => Promise<void> }
async function openFake(page: Page, size: { width: number; height: number }, user: DevUserId, fake: Fake = {}): Promise<void> {
  const reply = (route: Route, body: unknown) => route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body) })
  await page.route('**/api/lab-reports/**', async (route) => {
    const path = new URL(route.request().url()).pathname
    if (path.endsWith('/unmatched/count')) return reply(route, { totalCount: 20, urgentCount: 2 })
    if (path.endsWith('/unmatched')) return reply(route, { totalCount: 20, urgentCount: 2, items: listItems })
    if (path.endsWith('/search')) return reply(route, { items: [{ reportId: 'r713-1', sourceName: '架空臨床検査センター 第二検査所', collectedOn: '2026-12-21', linked: true }] })
    if (path.endsWith('/link-preview')) return reply(route, { ...preview, ...fake.preview })
    if (route.request().method() === 'POST' && fake.post !== undefined) return fake.post(route)
    if (path.endsWith('/r713-1')) return reply(route, detail(fake.links ?? (fake.linked === true ? [link()] : [])))
    return route.fulfill({ status: 404, contentType: 'application/problem+json', body: '{}' })
  })
  await page.route('**/api/patients/search', (route) => reply(route, { results: [chosen], truncated: false }))
  await page.setViewportSize(size)
  await page.goto('/')
  await loginByScreen(page, user)
  await openList(page)
}

for (const [size, rows] of [[sizes[0], 4], [sizes[1], 3]] as const) {
  for (const user of ['dev-clerk', 'dev-nurse'] as const) {
    test(`LI-V2（V-35。左の列から開いた一覧だけ。継続管理から開いた状態は開発用のアプリに連携元がないため含まない）：${user}、${size.width}×${size.height} で、件数・${rows}行以上・選んだ行の帯が見える`, async ({ page }) => {
      await openFake(page, size, user)
      const row = bodyRows(page).filter({ hasText: accession })
      await row.click()
      expect(await fullRows(bodyRows(page)), '入りきった行の数').toBeGreaterThanOrEqual(rows)
      const band = page.getByRole('region', { name: '選んだ行の操作' })
      await expectSeen([
        ['件数', main(page).getByText(/20件（うち検査会社の緊急の印あり\s*2件）/)],
        ['帯の氏名', band.getByText(long.name)],
        ['帯の生年月日', band.getByText(slash(long.birthDate))],
        ['帯の受付番号', band.getByText(accession)],
        ['［患者を選んで結び付ける］', band.getByRole('button', { name: '患者を選んで結び付ける' })],
        ['［報告を開く］', band.getByRole('button', { name: '報告を開く' })],
      ])
    })
  }
}

/** LM2 で患者と指示を選び、500字の理由を入れる。 */
async function compareAll(page: Page): Promise<void> {
  await bodyRows(page).filter({ hasText: accession }).click()
  await main(page).getByRole('button', { name: '患者を選んで結び付ける' }).click()
  await main(page).getByRole('button', { name: '探す', exact: true }).click()
  await main(page).getByRole('button', { name: /この患者を選ぶ/ }).click()
  await expect(main(page).getByRole('table').filter({ hasText: '比べた結果' })).toContainText(chosen.patientNumber)
}
async function whoIn(d: Locator): Promise<[string, Locator][]> {
  return [
    ['患者ID', d.getByText(chosen.patientNumber)],
    ['氏名', d.getByText(chosen.name)],
    ['生年月日と年齢', d.getByText(/1961\/07\/02.*65\s*歳/)],
    ['［やめる］', d.getByRole('button', { name: 'やめる' })],
  ]
}

for (const size of sizes) {
  test(`HZ-521・LI-V3（V-36）：${size.width}×${size.height} で、比べた5行と「違う」の印・違う欄の注意・選んだ患者・［内容を確かめて結び付ける］が見える（指示5件）`, async ({ page }) => {
    await openFake(page, size, 'dev-clerk')
    await compareAll(page)
    const table = main(page).getByRole('table').filter({ hasText: '比べた結果' })
    const line = (label: string) => table.getByRole('row').filter({ has: page.getByText(label, { exact: true }) })
    await expectSeen([
      ...['患者ID', '氏名', 'カナ', '生年月日', '性別'].map((x): [string, Locator] => [`比べた表の${x}`, line(x)]),
      ...['患者ID', 'カナ', '生年月日', '性別'].map((x): [string, Locator] => [`${x}の「違う」`, line(x).getByText(/違う/)]),
      ['違う欄の注意', main(page).getByText(/違う欄があります：/)],
      ['［内容を確かめて結び付ける］', main(page).getByRole('button', { name: '内容を確かめて結び付ける' })],
    ])
    // 帯の選んだ患者：表のほかに、もう1か所に患者IDが見えている
    const elsewhere = main(page).getByText(chosen.patientNumber).last()
    expect(await elsewhere.evaluate((el) => el.closest('table') === null), '選んだ患者の帯がない').toBe(true)
    await expectSeen([['選んだ患者の帯', elsewhere]])
  })

  test(`HZ-521・LI-V4（V-37。LC1）：${size.width}×${size.height} で、開いた直後・送信中・結果が分からないときに、患者と2つのボタンが見える（違う欄6つ・理由500字）`, async ({ page }) => {
    let release: () => void = () => undefined
    const gate = new Promise<void>((r) => (release = r))
    await openFake(page, size, 'dev-clerk', {
      post: async (route) => {
        await gate
        await route.abort('connectionreset')
      },
    })
    await compareAll(page)
    await main(page).getByRole('radio', { name: /2026\/12\/22 の指示/ }).first().check()
    await main(page).getByRole('textbox', { name: /違いがあっても結び付ける理由/ }).fill('理'.repeat(500))
    await main(page).getByRole('button', { name: '内容を確かめて結び付ける' }).click()
    const d = linkDialog(page)
    const items = async (): Promise<[string, Locator][]> => [...(await whoIn(d)), ['実行のボタン', d.getByRole('button', { name: /結び付け/ }).last()]]
    await expect(d).toBeVisible()
    await expectSeen(await items())
    await d.getByRole('button', { name: '結び付ける', exact: true }).click()
    await expectSeen(await items())
    release()
    await expect(d.getByText(/結び付けられたか、確かめられませんでした/)).toBeVisible()
    await expectSeen([...(await items()), ['分からないという知らせ', d.getByText(/結び付けられたか、確かめられませんでした/)]])
  })

  test(`LI-V4（V-37。LC2）：${size.width}×${size.height} で、開いた直後・送信中・断られたとき・結果が分からないときに、患者と2つのボタンが見える（取り込めていない訂正つき・理由500字）`, async ({ page }) => {
    let release: () => void = () => undefined
    let nth = 0
    let gate = new Promise<void>((r) => (release = r))
    await openFake(page, size, 'dev-clerk', {
      linked: true,
      post: async (route) => {
        await gate
        if (++nth === 1) return route.fulfill({ status: 400, contentType: 'application/problem+json', body: JSON.stringify({ title: 'x', status: 400, errors: { reason: ['理由を500文字以内で入れてください'] } }) })
        await route.abort('connectionreset')
      },
    })
    await main(page).getByRole('textbox', { name: /受付番号/ }).fill(accession)
    await main(page).getByRole('button', { name: '患者を開く', exact: true }).click()
    await main(page).getByRole('button', { name: '結び付けを取り消す' }).click()
    const d = unlinkDialog(page)
    const items = async (): Promise<[string, Locator][]> => [...(await whoIn(d)), ['実行のボタン', d.getByRole('button', { name: /取り消/ }).last()]]
    await expect(d).toBeVisible()
    await expectSeen(await items())
    await d.getByRole('textbox', { name: /理由/ }).fill('理'.repeat(500))
    await d.getByRole('button', { name: '結び付けを取り消す' }).click()
    await expectSeen(await items())
    release()
    const refused = d.getByRole('alert').filter({ hasText: '理由' })
    await expect(refused).toBeVisible()
    await expectSeen([...(await items()), ['断られた知らせ', refused]])
    gate = Promise.resolve()
    await d.getByRole('button', { name: '結び付けを取り消す' }).click()
    const unknown = d.getByText(/取り消せたか、確かめられませんでした/)
    await expect(unknown).toBeVisible()
    await expectSeen([...(await items()), ['分からないという知らせ', unknown]])
  })
}

// ここから実装者が足した試験（PR #1119 の画面 U2・臨床安全 S1 の直し）
for (const size of sizes) {
  test(`HZ-521・HZ-528・LI-V16・LI-V3（V-36）：${size.width}×${size.height} で、前の取消の理由が500字あり、指示5件の下の理由の欄を書いているときも、比べた5行・違う欄の注意が見える。窓は患者・取消の知らせの1行目・2つのボタンが見える`, async ({ page }) => {
    const unlink = { reason: '取'.repeat(500), unlinkedBy: clerkRef, unlinkedAt: '2026-12-22T06:30:00Z', byMe: false }
    // 取り消した結び付けだけの報告（生きている結び付けはない）
    await openFake(page, size, 'dev-clerk', { links: [link({ reason: null, reviews: [], unlink })] })
    await compareAll(page)
    const before = 'この患者との結び付けは、前に取り消されています。'
    await expectSeen([['取消の知らせの1行目', main(page).getByText(before)]])
    await main(page).getByRole('radio', { name: /2026\/12\/22 の指示/ }).last().check()
    const reason = main(page).getByRole('textbox', { name: /結び付ける理由（必須。500字まで）/ })
    await reason.fill('検査会社に電話で確かめた')
    const table = main(page).getByRole('table').filter({ hasText: '比べた結果' })
    await expectSeen([
      ['理由の欄', reason],
      ...['患者ID', '氏名', 'カナ', '生年月日', '性別'].map((x): [string, Locator] => [`比べた表の${x}`, table.getByRole('row').filter({ has: page.getByText(x, { exact: true }) })]),
      ['違う欄の注意', main(page).getByText(/違う欄があります：/)],
      ['［内容を確かめて結び付ける］', main(page).getByRole('button', { name: '内容を確かめて結び付ける' })],
    ])
    await main(page).getByRole('button', { name: '内容を確かめて結び付ける' }).click()
    const d = linkDialog(page)
    await expect(d).toBeVisible()
    await expectSeen([...(await whoIn(d)), ['［結び付ける］', d.getByRole('button', { name: '結び付ける', exact: true })], ['取消の知らせの1行目', d.getByText(before)]])
  })
}

// ======================================================================
// #1133：取り消した検体が、別の受付番号で送り直されたとき（実装より先に qa が書いた受入テスト。文は #1133 の【画面の設計】）
// ======================================================================

const resentHead = '同じ検体かもしれない別の報告で、この患者との結び付けが前に取り消されています。'

for (const size of sizes) {
  test(`HZ-528（#1133）：${size.width}×${size.height} で、理由500字の別の報告の取消2件と同じ報告の取消1件・違う欄6つ・書いた理由500字でも、指示の選びと理由の欄へスクロールで届き、窓は開いた直後と結果が分からないときに患者と2つのボタンが見える`, async ({ page }) => {
    const undone = (n: number): Json => ({
      linkId: `ln-1133-${n}`, sourceName: '架空臨床検査センター 第二検査所', accessionNo: `K-20261221-00521234${n}`, collectedOn: '2026-12-21', sameCollectedOn: true, sameOrder: n === 6,
      unlinkedAt: `2026-12-22T0${n}:30:00Z`, unlinkedBy: clerkRef, byMe: false, reason: '消'.repeat(500), nowLinkedToThisPatient: n === 6,
    })
    await openFake(page, size, 'dev-clerk', {
      links: [link({ reason: null, reviews: [], unlink: { reason: '取'.repeat(500), unlinkedBy: clerkRef, unlinkedAt: '2026-12-22T06:30:00Z', byMe: false } })],
      preview: { sameSpecimenUnlinks: [undone(7), undone(6)] },
      post: (route) => route.abort('connectionreset'),
    })
    await compareAll(page)
    // 知らせの全体が出ている（代わりの短い文のままでは確かめたことにならない）
    const panel = main(page).getByRole('region', { name: '検査の指示を選ぶ' })
    await expect(panel).toContainText('この患者との結び付けは、前に取り消されています。')
    await expect(panel).toContainText(resentHead)
    for (const n of [7, 6]) await expect(panel).toContainText(`受付番号 K-20261221-00521234${n}（`)
    await expect(panel).toContainText('消'.repeat(500))

    const orders = panel.getByRole('radio', { name: /の指示/ })
    await expect(orders).toHaveCount(5)
    for (const [name, order] of [['最初の指示', orders.first()], ['最後の指示', orders.last()]] as const) {
      await order.scrollIntoViewIfNeeded()
      await expectSeen([[name, order]])
    }
    await panel.getByRole('radio', { name: /2026\/12\/22 の指示/ }).last().check()
    const reason = panel.getByRole('textbox', { name: /違いがあっても結び付ける理由（必須。500字まで）/ })
    await reason.scrollIntoViewIfNeeded()
    await reason.fill('理'.repeat(500))
    await expectSeen([
      ['理由の欄', reason],
      ['［内容を確かめて結び付ける］', main(page).getByRole('button', { name: '内容を確かめて結び付ける' })],
    ])

    await main(page).getByRole('button', { name: '内容を確かめて結び付ける' }).click()
    const d = linkDialog(page)
    await expect(d).toContainText(resentHead)
    const items = async (): Promise<[string, Locator][]> => [...(await whoIn(d)), ['［結び付ける］', d.getByRole('button', { name: '結び付ける', exact: true })]]
    await expectSeen(await items())
    await d.getByRole('button', { name: '結び付ける', exact: true }).click()
    const unknown = d.getByText(/結び付けられたか、確かめられませんでした/)
    await expect(unknown).toBeVisible()
    await expectSeen([...(await items()), ['分からないという知らせ', unknown]])
  })
}

test('REQ-602・HZ-528（#1133。本物のサーバー）：比べている間に、同じ採取日の別の報告の結び付けが取り消されたら、理由を書いて送っても結び付かず、取消を読んで理由を書き直すと結び付く', async ({ page }) => {
  const source = await start(page)
  const p = await register(page, `カクウ ${pick(letters, 6)}`, '1961-07-02')
  await importByApi(page, source, [{ accession: `${source}-1`, who: p }])
  await choosePatient(page, `${source}-1`, p)
  let d = await openLinkDialog(page, (await reviewers(page))[0]!)
  await d.getByRole('button', { name: '結び付ける', exact: true }).click()
  await expect(main(page).getByText(/に結び付けました/)).toBeVisible()

  // 同じ採取日の結果が、別の受付番号・生年月日の書き誤りで届く。並べた時点では、まだ取消がない
  await importByApi(page, source, [{ accession: `${source}-2`, who: { ...p, birthDate: '1961-07-20' } }])
  await main(page).getByRole('button', { name: '一覧を読み直す' }).click()
  await choosePatient(page, `${source}-2`, p)
  await expect(main(page)).not.toContainText(resentHead)
  const doctorName = (await reviewers(page))[0]!
  const reason = () => main(page).getByRole('textbox', { name: /違いがあっても結び付ける理由/ })
  await main(page).getByRole('combobox', { name: /確認する医師/ }).selectOption({ label: doctorName })
  await reason().fill('架空：生年月日は検査会社の誤記')
  d = await openLinkDialog(page, doctorName)

  // その間に、前の報告の結び付けが取り消される
  const found = (await apiOk(page, 'POST', '/api/lab-reports/search', { accessionNo: `${source}-1` })) as { items: { reportId: string }[] }
  await apiOk(page, 'POST', `/api/lab-reports/${found.items[0]!.reportId}/links/1/unlink`, { requestId: crypto.randomUUID(), patientId: p.patientId, reason: '架空：検体の取り違えと連絡' })
  await d.getByRole('button', { name: '結び付ける', exact: true }).click()
  await expect(main(page).getByText(/結び付けていません。\s*比べている間に、同じ検体かもしれない別の報告で、この患者との結び付けが取り消されました。書いてあった理由は消しました。/)).toBeVisible()
  await expect(linkDialog(page)).toHaveCount(0)
  await focusKept(page)
  await expect(main(page)).toContainText(resentHead)
  await expect(main(page)).toContainText(new RegExp(`受付番号\\s*${source}-1（架空検査センター ${source}、採取 ${slash(daysAgo(3))}。この結果と採取日が同じ）：あなたが`))
  await expect(main(page)).toContainText('理由：架空：検体の取り違えと連絡')
  await expect(reason()).toHaveValue('')
  await expect(main(page).getByRole('button', { name: '内容を確かめて結び付ける' })).toBeDisabled()

  await reason().fill('架空：取り直した検体と検査会社に確かめた')
  d = await openLinkDialog(page, doctorName)
  await expect(d).toContainText(`${source}-1`)
  await d.getByRole('button', { name: '結び付ける', exact: true }).click()
  await expect(main(page).getByText(new RegExp(`患者ID ${p.number}）に結び付けました`))).toBeVisible()
  await expect(bodyRows(page).filter({ hasText: `${source}-2` })).toHaveCount(0)
})
