// #1415 の PR A（検査結果 LR・結果への対応 LF2 を器に載せ替える。リスクA）の実装前の受入テスト（通し試験）。テスト担当が実装より先に、実装者とは独立に書いた。
// 画面の試験（jsdom。src/shell/labFrame.acceptance.test.tsx）では測れない、見える位置・送っても残るか・区画の高さを、本物のブラウザで確かめる。
// 照らしたもの：#1415 の受入条件1・7・8・10と【画面の設計】の5・6節、experience-design.md 7節（V-01）、ui-guidelines.md（UI-2-1・3-7・5-9・6-10）。
// 患者・受付・報告・指示は、API で作った実データ（帯2が最も高くなる患者：氏名15字・カナ25字・同じ読み・薬のアレルギー・同一人物の疑い3人）。
// 空・失敗の状態だけ、本物の応答をブラウザの中で差し替える。V-11（知らせ4つ）は今ある lab-followups-patient、V-14（管理栄養士）は実装者が足す（画面の設計6節）。
// ヘッドレスの Chromium はスクロールバーを描かないので、その幅が効く崩れはここでは分からない（画面の確認で見る）。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e lab-frame
import type { Locator, Page } from '@playwright/test'
import { waitBeforeDayChange } from './support/caseClock.ts'
import { apiHeaders, loginByScreen } from './support/devApp.ts'
import { layoutSettled, resizeAndSettle } from './support/layout.ts'
import { expect, test } from './support/test.ts'
import { expectSeen, hiddenBecause } from './support/visible.ts'

type Json = Record<string, unknown>
type Items = [string, Locator][]

const SIZES = [
  { width: 1366, height: 660 },
  { width: 1366, height: 768 },
  { width: 1920, height: 1080 },
] as const
const low = SIZES[0]
const nameOf = (s: { width: number; height: number }) => `${s.width}×${s.height}`

const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワ'
const pick = (from: string, n: number) => Array.from({ length: n }, () => from[Math.floor(Math.random() * from.length)]).join('')
const dayBefore = (days: number) => new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Tokyo' }).format(new Date(Date.now() - days * 24 * 3600_000))
const slash = (iso: string) => iso.replaceAll('-', '/')

// ---------------------------------------------------------------------------
// 準備（API）
// ---------------------------------------------------------------------------

async function api(page: Page, method: string, path: string, body?: unknown): Promise<{ status: number; json: Json }> {
  const response = await page.request.fetch(path, { method, headers: { ...(await apiHeaders(page)), 'Content-Type': 'application/json' }, data: body === undefined ? undefined : JSON.stringify(body) })
  const text = await response.text()
  return { status: response.status(), json: (text.startsWith('{') ? JSON.parse(text) : {}) as Json }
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

type Person = { patientId: string; number: string; versionId: string; name: string; kana: string; birthDate: string }
type Lab = { reportId: string; collectedOn: string }
type Prepared = { p: Person; labs: Lab[]; source: string }

async function register(page: Page, name: string, kana: string, birthDate: string): Promise<Person> {
  const input = { name, nameKana: kana, birthDate, sex: 'male', postalCode: null, address: null, phone: '03-0000-1415' }
  let r = await api(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), ...input })
  if (r.status === 409) {
    const candidatePatientIds = ((r.json.candidates ?? []) as { patientId: string }[]).map((c) => c.patientId)
    r = await api(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), ...input, duplicateDecision: { kind: 'register_as_distinct', candidatePatientIds } })
  }
  expect(r.status, '架空の患者の登録').toBeLessThan(400)
  const patientId = String(r.json.patientId)
  const read = await apiOk(page, 'GET', `/api/patients/${patientId}`)
  return { patientId, number: String(r.json.patientNumber).padStart(7, '0'), versionId: String((read.demographicsVersion as Json).versionId), name, kana, birthDate }
}

const itemName = (i: number) => `架空検査項目${String(i + 1).padStart(2, '0')}`
const ITEMS = 24

/** 帯2が最も高くなる患者の今日の受付と、days（日数前の採取日）ごとの報告（24項目ずつ）。終わったときは、だれもログインしていない。 */
async function prepare(page: Page, days: number[]): Promise<Prepared> {
  // 流している途中で日付をまたぐと受付が「本日」でなくなる。lab-followups-patient と同じ形でよける（どのログインよりも前に待つ）
  const dateHeader = (await page.request.get('/')).headers()['date']
  expect(dateHeader, 'サーバーの応答に Date の見出しがない').toBeDefined()
  const wait = waitBeforeDayChange(new Date(String(dateHeader)))
  test.setTimeout(300_000 + wait)
  if (wait > 0) await page.waitForTimeout(wait)

  await page.goto('/')
  await loginByScreen(page, 'dev-admin')
  const source = `G${pick('ABCDEFGHJKLMNPQRSTUVWXYZ23456789', 6)}`
  await apiOk(page, 'POST', '/api/admin/lab-result-sources', { code: source, name: `架空検査センター ${source}`, format: 'zero-fictional-v1', active: true })
  await logout(page)

  await loginByScreen(page, 'dev-clerk')
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const physician = options.physicians.find((x) => x.displayName === '架空 医師')!.staffId
  const p = await register(page, '試験　長い名前の太郎左衛門之助輔', `カクウ　${pick(letters, 5)}ナガイナマエノタロウザエモンノスケ`, '1958-03-14')
  await apiOk(page, 'POST', '/api/encounters', { requestId: crypto.randomUUID(), patientId: p.patientId, departmentId: options.departments.find((d) => d.name === '内科')!.id, attendingPhysician: physician, visitKind: 'first', identityLinkAcknowledged: false })
  await register(page, p.name, p.kana, '1961-07-02')
  for (const [i, name] of ['試験　一郎', '試験　二郎', '試験　三郎'].entries()) {
    const other = await register(page, name, `カクウ　${pick(letters, 6)}`, `1960-01-0${i + 1}`)
    await apiOk(page, 'POST', `/api/patients/${p.patientId}/identity-links`, { otherPatientId: other.patientId, reason: '架空の理由：同じ保険証の番号で別の番号に受付がある' })
  }
  const labs: Lab[] = []
  for (const [n, d] of days.entries()) {
    const accession = `${source}-${n + 1}`
    const collectedOn = dayBefore(d)
    const file = [
      `H,ZLR,1,${source},B-${accession},${collectedOn}T09:00:00+09:00`,
      ...Array.from({ length: ITEMS }, (_, i) => ['R', accession, '', '', p.name, p.kana, p.birthDate, 'M', collectedOn, collectedOn, `ITEM${i + 1}`, itemName(i), 'N', `${100 + i}.${n + 1}`, 'mg/dL', '70', '109', '', ''].join(',')),
      `T,${ITEMS}`,
      '',
    ].join('\n')
    const imported = await page.request.fetch('/api/lab-result-imports', {
      method: 'POST',
      headers: await apiHeaders(page),
      multipart: { requestId: crypto.randomUUID(), file: { name: `${accession}.csv`, mimeType: 'text/csv', buffer: Buffer.from(file, 'utf8') } },
    })
    expect(imported.status(), '架空の検査結果の取り込み').toBeLessThan(400)
    const items = (await apiOk(page, 'GET', '/api/lab-reports/unmatched?limit=500')).items as { reportId: string; accessionNo: string }[]
    const reportId = items.find((x) => x.accessionNo === accession)?.reportId
    expect(reportId, `取り込んだ報告 ${accession} が結び付け待ちにない`).toBeDefined()
    await apiOk(page, 'POST', `/api/lab-reports/${reportId}/links`, { requestId: crypto.randomUUID(), patientId: p.patientId, expectedDemographicsVersionId: p.versionId, expectedLinkNo: 1, labOrderId: null, reviewerStaffId: physician, reason: null })
    labs.push({ reportId: String(reportId), collectedOn })
  }
  await logout(page)
  return { p, labs, source }
}

const recordAllergy = (page: Page, p: Person) =>
  apiOk(page, 'POST', `/api/patients/${p.patientId}/allergies/entries`, { requestId: crypto.randomUUID(), patientId: p.patientId, category: 'drug', cause: '架空薬Ｘ（帯2の試験）', symptom: '全身の発疹' })

// ---------------------------------------------------------------------------
// 画面の場所
// ---------------------------------------------------------------------------

const nav = (page: Page) => page.getByRole('navigation', { name: '業務の行き先' })
const main = (page: Page) => page.getByRole('main')
const band2 = (page: Page) => page.getByRole('region', { name: '開いている患者' })
const rowBand = (page: Page) => page.getByRole('region', { name: '選んだ行の操作' })
const heading = (page: Page, screen: string, p: Person) => main(page).getByRole('heading', { level: 1, name: new RegExp(`^${screen}\\s*対象：患者ID ${p.number}\\s*${p.name.replace(/\s/g, '\\s')}$`) })
const orders = (page: Page) => main(page).getByRole('navigation', { name: '指示の並び' })

/** V-01：帯1（利用者の氏名・職種・［ロック］）、帯2（準備した患者の値で。患者を見分ける項目ごと）、列の現在の項目、見出しの行。 */
async function alwaysSeen(page: Page, screen: '検査結果' | '結果への対応', role: string, p: Person): Promise<Items> {
  const user = (await apiOk(page, 'GET', '/api/auth/session')).displayName
  const top = page.getByRole('banner')
  return [
    ['帯1の利用者の氏名', top.getByText(`利用者：${String(user)}`, { exact: true })],
    ['帯1の職種', top.getByText(`職種：${role}`, { exact: true })],
    ['帯1の［ロック］', top.getByRole('button', { name: 'ロック' })],
    ...identity(page, p),
    ['列の現在の項目', nav(page).locator('[aria-current="page"]').filter({ hasText: screen })],
    ['見出し（画面の名前・患者ID・氏名）', heading(page, screen, p)],
  ]
}
function identity(page: Page, p: Person): Items {
  const b = band2(page)
  return [
    ['帯2の患者ID', b.getByText(p.number, { exact: true })],
    ['帯2の氏名', b.getByText(p.name, { exact: true })],
    ['帯2のカナ', b.getByText(p.kana, { exact: true })],
    ['帯2の生年月日と年齢', b.getByText(new RegExp(`^${slash(p.birthDate)}（満\\d+歳）$`))],
    ['帯2の同じ読みの印', b.getByText('同じ読みの患者あり', { exact: true })],
    ['帯2の薬のアレルギー', b.getByText(/^アレルギー[：:]/).first()],
  ]
}

const at = (when: string, items: Items): Items => items.map(([name, l]) => [`${when}：${name}`, l])
async function boxOf(l: Locator, name = '要素'): Promise<{ x: number; y: number; width: number; height: number }> {
  const b = await l.boundingBox()
  expect(b, `${name}が画面にない`).not.toBeNull()
  return b!
}

/** V-01：帯2の項目が帯2の中にあり、帯2の下端が、本体・左の列・見出しより下に出ていない。 */
async function expectBandClear(page: Page, screen: string, p: Person, when: string): Promise<void> {
  const band = await boxOf(band2(page), '帯2')
  for (const [name, l] of identity(page, p)) {
    const b = await boxOf(l, name)
    expect.soft(b.y >= band.y - 1 && b.y + b.height <= band.y + band.height + 1, `${when}：${name} が帯2の外に出ている`).toBe(true)
  }
  for (const [name, l] of [['本体', main(page)], ['左の列', nav(page)], ['見出し', heading(page, screen, p)]] as const)
    expect.soft(band.y + band.height, `${when}：帯2が${name}を覆っている`).toBeLessThanOrEqual((await boxOf(l, name)).y + 1)
}

/** 受入条件1：ページも本体（main）も、縦に送れない（中身だけを区画ごとに送る）。 */
async function expectOnlyPanesScroll(page: Page, when: string): Promise<void> {
  const m = await main(page).evaluate((el) => {
    el.scrollTop = 10_000
    window.scrollTo(0, 10_000)
    const moved = el.scrollTop + window.scrollY
    return { moved, over: el.scrollHeight - el.clientHeight, page: document.documentElement.scrollHeight - window.innerHeight, wide: document.documentElement.scrollWidth - window.innerWidth }
  })
  expect.soft(m.moved, `${when}：本体かページの全体が縦に送れる`).toBe(0)
  expect.soft(m.over, `${when}：本体の中身が、本体の高さを超えている（区画ごとに送る器になっていない）`).toBeLessThanOrEqual(1)
  expect.soft(m.page, `${when}：ページの全体が縦に送れる`).toBeLessThanOrEqual(1)
  expect.soft(m.wide, `${when}：ページの全体が横に送れる`).toBeLessThanOrEqual(1)
}

type Pane = { found: boolean; moved: number; bottom: number }
/** inside を含む、縦に送れるいちばん近い区画（本体 main より内側だけ）を、縦も横も最後まで送る。区画が中身より高ければ送る量は 0。 */
async function sendToEnd(page: Page, inside: Locator): Promise<Pane> {
  const pane = await inside.evaluate((el) => {
    let n = el.parentElement
    while (n !== null && n.tagName !== 'MAIN' && !/(auto|scroll)/.test(getComputedStyle(n).overflowY)) n = n.parentElement
    if (n === null || n.tagName === 'MAIN') return { found: false, moved: 0, bottom: 0 }
    n.scrollTop = n.scrollHeight
    n.scrollLeft = n.scrollWidth
    return { found: true, moved: n.scrollTop, bottom: n.getBoundingClientRect().bottom }
  })
  await layoutSettled(page)
  return pane
}
/** 受入条件10：区画の下の端が、本体の下の端まで届いている（残りの高さを使っている。余白の分だけ許す）。 */
async function expectFillsRest(page: Page, pane: Pane, name: string): Promise<void> {
  const m = await boxOf(main(page), '本体')
  expect.soft(m.y + m.height - pane.bottom, `${name}の下に使っていない高さが残っている`).toBeLessThanOrEqual(24)
  expect.soft(pane.bottom, `${name}が本体の下へはみ出している`).toBeLessThanOrEqual(m.y + m.height + 1)
}

async function openExam(page: Page, p: Person): Promise<void> {
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  await page.getByRole('row').filter({ hasText: p.number }).click()
  await rowBand(page).getByRole('button', { name: '診察画面を開く' }).click()
  await expect(page.getByRole('heading', { name: new RegExp(`診察\\s*対象：患者ID ${p.number}`) })).toBeVisible()
}

/** GET の本物の応答を差し替える。null なら 500 にする。 */
async function overlay(page: Page, path: string, change: (body: Json) => Json | null): Promise<() => Promise<void>> {
  const url = new RegExp(`${path}(\\?.*)?$`)
  await page.route(url, async (route) => {
    if (route.request().method() !== 'GET') return route.fallback()
    const response = await route.fetch()
    const body = change((await response.json()) as Json)
    if (body === null) await route.fulfill({ status: 500, contentType: 'application/problem+json', body: JSON.stringify({ type: 'about:blank', title: '試験の失敗', status: 500 }) })
    else await route.fulfill({ response, json: body })
  })
  return () => page.unroute(url)
}

// ---------------------------------------------------------------------------

test('#1415 受入条件1・8・10・V-01（検査結果。医師。帯2が最も高くなる患者）・UI-5-9：1366×660・1366×768・1920×1080 で、24項目・8報告の表を右下の端まで、報告を最後まで送っても、帯1・帯2・列の現在の項目・見出しの行（患者ID・氏名の全部、未確認の件数、［読み直す］）が全部見え、本体は送られず、片方を送ってももう片方は動かない。表の見出しと左の列、報告の見出しと［確認済みにする］も残る。区画は残りの高さを使う。空と失敗でも見出しの行が同じ所にある', async ({ page }) => {
  const { p, labs } = await prepare(page, [1, 8, 15, 22, 29, 36, 43, 50])
  await page.setViewportSize(low)
  await loginByScreen(page, 'dev-doctor')
  await recordAllergy(page, p)
  await openExam(page, p)
  await nav(page).getByRole('button', { name: '検査結果', exact: true }).click()

  const newest = labs[0]!
  const oldest = labs.at(-1)!
  const table = main(page).getByRole('table', { name: '検査結果の時系列' })
  const report = main(page).getByRole('article', { name: `検査結果 採取 ${slash(newest.collectedOn)}` })
  await expect(report).toBeVisible()
  await expect(table.getByRole('row')).toHaveCount(ITEMS + 1)
  const reread = main(page).getByRole('button', { name: '読み直す' })
  const always: Items = [...(await alwaysSeen(page, '検査結果', '医師', p)), ['未確認の件数', main(page).getByText('未確認 8件', { exact: true })], ['［読み直す］', reread]]
  const firstRow = table.getByRole('rowheader', { name: new RegExp(`^${itemName(0)}`) })
  const lastRow = table.getByRole('rowheader', { name: new RegExp(`^${itemName(ITEMS - 1)}`) })
  const reportHead: Items = [
    ['報告の見出し（採取日）', report.getByText(new RegExp(`^検査結果（採取 ${slash(newest.collectedOn)}）$`))],
    ['報告の［確認済みにする］', report.getByRole('button', { name: '確認済みにする' })],
  ]
  let headTop = 0

  for (const size of SIZES) {
    const when = nameOf(size)
    await test.step(when, async () => {
      await resizeAndSettle(page, size)
      // 前の大きさで送った分を戻し、開いた直後と同じ所から測る
      await firstRow.evaluate((el) => el.scrollIntoView({ block: 'end', inline: 'end' }))
      await report.evaluate((el) => el.scrollIntoView({ block: 'start' }))
      await layoutSettled(page)
      await expectSeen(at(`${when} 送る前`, always))
      await expectBandClear(page, '検査結果', p, when)
      await expectOnlyPanesScroll(page, when)
      headTop = (await boxOf(heading(page, '検査結果', p))).y

      // 表を右下の端まで：先頭の行は隠れ、最後の行・いちばん右の列（採取日の新しい報告）・項目の列が見え、右の報告は動かない
      const reportBefore = (await boxOf(report)).y
      const left = await sendToEnd(page, lastRow)
      expect(left.found, `${when}：表に、縦に送れる区画がない`).toBe(true)
      if (size !== SIZES[2]) {
        expect(left.moved, `${when}：場面：表が短く、送れていない`).toBeGreaterThan(0)
        expect(await hiddenBecause(firstRow), `${when}：場面：先頭の行が見えたままで、表を送れていない`).not.toBeNull()
      }
      await expectSeen(
        at(`${when} 表を右下の端まで送った後`, [...always, ['最後の行の項目の名前', lastRow], ['いちばん右の列の見出し', table.getByRole('columnheader').last().getByRole('button', { name: slash(newest.collectedOn) })]]),
      )
      expect.soft(Math.abs((await boxOf(report)).y - reportBefore), `${when}：表を送ると、報告も動いた`).toBeLessThanOrEqual(1)
      await expectFillsRest(page, left, `${when}：表の区画`)

      // 報告を最後まで：最後の項目が見え、報告の見出しと［確認済みにする］が残り、左の表は動かない
      const tableBefore = (await boxOf(lastRow)).y
      const lastItem = report.getByRole('listitem').last().getByText(itemName(ITEMS - 1))
      const right = await sendToEnd(page, lastItem)
      expect(right.found, `${when}：報告に、縦に送れる区画がない`).toBe(true)
      expect(right.moved, `${when}：場面：報告が短く、送れていない`).toBeGreaterThan(0)
      await expectSeen(at(`${when} 報告を最後まで送った後`, [...always, ...reportHead, ['報告の最後の項目', lastItem]]))
      expect.soft(Math.abs((await boxOf(lastRow)).y - tableBefore), `${when}：報告を送ると、表も動いた`).toBeLessThanOrEqual(1)
      await expectFillsRest(page, right, `${when}：報告の区画`)
      expect.soft(Math.abs((await boxOf(heading(page, '検査結果', p))).y - headTop), `${when}：送ると見出しが動いた`).toBeLessThanOrEqual(1)
    })
  }

  // 空・失敗：見出しの行は、結果があるときと同じ所。空の文は、本文の大きさ・本文の色（小さな淡い字にしない。UI-6-10）
  await resizeAndSettle(page, low)
  headTop = (await boxOf(heading(page, '検査結果', p))).y
  const path = `/api/patients/${p.patientId}/lab-results`
  const states: [string, (body: Json) => Json | null, string][] = [
    ['空', (body) => ({ ...body, pendingCount: 0, series: [], reports: [] }), 'この患者の検査結果はありません。'],
    ['失敗', () => null, '検査結果を読み込めませんでした。［読み直す］を押してください。'],
  ]
  for (const [state, change, text] of states) {
    await test.step(state, async () => {
      const restore = await overlay(page, path, change)
      await reread.click()
      const shown = main(page).getByText(text)
      await expect(shown).toBeVisible()
      await layoutSettled(page)
      await expectSeen(at(state, [...(await alwaysSeen(page, '検査結果', '医師', p)), ['文', shown], ['［読み直す］', reread]]))
      expect.soft(Math.abs((await boxOf(heading(page, '検査結果', p))).y - headTop), `${state}：見出しの行の位置が、結果があるときと違う`).toBeLessThanOrEqual(4)
      await expectOnlyPanesScroll(page, state)
      if (state === '空') {
        const look = await shown.evaluate((el) => {
          const probe = document.createElement('span')
          probe.style.cssText = 'font-size: var(--zero-font-size-body); color: var(--zero-color-text)'
          el.append(probe)
          const [now, body] = [getComputedStyle(el), getComputedStyle(probe)]
          const result = { size: now.fontSize, color: now.color, bodySize: body.fontSize, bodyColor: body.color }
          probe.remove()
          return result
        })
        expect.soft([look.size, look.color], '空の文が、本文の大きさ・本文の色でない').toEqual([look.bodySize, look.bodyColor])
      }
      await restore()
    })
  }
  // 読めれば、元の中身に戻る（失敗の後の［読み直す］が押せる）
  await reread.click()
  await expect(table.getByRole('columnheader', { name: new RegExp(slash(oldest.collectedOn)) })).toBeVisible()
})

test('#1415 受入条件1・7・V-01（結果への対応。医師は3つの大きさ、看護師は 1366×660 だけ。帯2が最も高くなる患者）：長いメモと20件の記録がある指示で、左の指示・記録と右の連絡の欄をそれぞれ最後まで送っても、帯1・帯2・列の現在の項目・見出しの行（患者ID・氏名の全部、種類、状態、［指示を取り下げる］（医師だけ）、［対応待ちの一覧に戻る］）と指示の並びが全部見え、本体は送られず、左を送っても右の電話番号は動かない（［対応済みにする］が見えるかは、1366×660 では見ない。V-11 が見る）。空と失敗でも見出しの行が同じ所にある', async ({ page }) => {
  const { p, labs, source } = await prepare(page, [1])
  await page.setViewportSize(low)
  await loginByScreen(page, 'dev-doctor')
  await recordAllergy(page, p)
  // 1つの報告に指示を2つ（指示の並びが出る）。長いメモと20件の記録は、電話で連絡の指示に付ける
  const lab = labs[0]!
  const detail = await apiOk(page, 'GET', `/api/lab-reports/${lab.reportId}`)
  const resultIds = (detail.items as { resultId: string }[]).map((x) => x.resultId)
  const review = await apiOk(page, 'POST', `/api/lab-reports/${lab.reportId}/reviews`, { requestId: crypto.randomUUID(), patientId: p.patientId, linkNo: 1, resultIds })
  const kindItems = (await apiOk(page, 'GET', '/api/lab-followup-kinds')).items as { kindId: string; code: string; name: string }[]
  const phone = kindItems.find((k) => k.code === 'phone')!
  const guide = kindItems.find((k) => k.code === 'visit_guidance')!
  expect([phone, guide], '開発の種に、電話で連絡・受診の案内の種類がない').not.toContain(undefined)
  const longMemo = `${source} の長いメモ\n${Array.from({ length: 24 }, (_, i) => `${i + 1}行目：食事と運動の様子を聞く`).join('\n')}`
  const made: string[] = []
  for (const [kind, memo] of [[phone, longMemo], [guide, `${source} の短いメモ`]] as const) {
    const r = await apiOk(page, 'POST', `/api/lab-reports/${lab.reportId}/follow-ups`, { requestId: crypto.randomUUID(), patientId: p.patientId, linkNo: 1, reviewId: review.reviewId, resultIds, kindId: kind.kindId, memo, encounterId: null, completeAtVisit: false, occurredAt: null, note: null })
    made.push(String(r.followUpId))
  }
  for (let i = 0; i < 20; i++)
    await apiOk(page, 'POST', `/api/lab-followups/${made[0]}/actions`, { requestId: crypto.randomUUID(), patientId: p.patientId, entryKind: 'attempt', occurredAt: new Date().toISOString(), method: 'phone', result: 'not_reached', note: `試験の記録${String(i + 1).padStart(2, '0')}`, encounterId: null, retractsActionId: null })

  const m = main(page)
  const backToList = m.getByRole('button', { name: '対応待ちの一覧に戻る' })
  const phoneNumber = m.getByText('03-0000-1415').or(m.getByText('0300001415'))
  const complete = m.getByRole('button', { name: '対応済みにする' })
  const openPhone = async () => {
    await orders(page).getByRole('button', { name: new RegExp(`^${phone.name}`) }).click()
    await expect(m.getByText(/試験の記録20/)).toHaveCount(1)
    await layoutSettled(page)
  }

  const check = async (role: '医師' | '看護師', sizes: readonly { width: number; height: number }[]) => {
    const always: Items = [
      ...(await alwaysSeen(page, '結果への対応', role, p)),
      ['見出しの行の種類', m.getByText(phone.name, { exact: true }).first()],
      ['見出しの行の状態', m.getByText('連絡がつかず残す', { exact: true }).first()],
      ...(role === '医師' ? ([['［指示を取り下げる］', m.getByRole('button', { name: '指示を取り下げる' })]] as Items) : []),
      ['［対応待ちの一覧に戻る］', backToList],
      ['指示の並びの1つ目', orders(page).getByRole('button', { name: new RegExp(`^${phone.name}`) })],
      ['指示の並びの2つ目', orders(page).getByRole('button', { name: new RegExp(`^${guide.name}`) })],
    ]
    for (const size of sizes) {
      const when = `${role} ${nameOf(size)}`
      await test.step(when, async () => {
        await resizeAndSettle(page, size)
        // 別の指示を見てから戻り、開いた直後と同じ所から測る
        await orders(page).getByRole('button', { name: new RegExp(`^${guide.name}`) }).click()
        await expect(m.getByText(/試験の記録20/)).toHaveCount(0)
        await openPhone()
        // ［対応済みにする］：帯2が最も高く、指示の並びも出ている 1366×660 で送らずに見えるかは、設計が決めていないので求めない（V-11 の状態は lab-followups-patient が見る）
        const contact: Items = [['電話番号', phoneNumber], ...(size.height > low.height ? ([['［対応済みにする］', complete]] as Items) : [])]
        await expectSeen(at(`${when} 送る前`, [...always, ...contact]))
        await expectBandClear(page, '結果への対応', p, when)
        await expectOnlyPanesScroll(page, when)
        const headTop = (await boxOf(heading(page, '結果への対応', p))).y

        // 左（指示・値・記録）を最後まで
        const phoneBefore = (await boxOf(phoneNumber)).y
        const instructed = m.getByText(new RegExp(`${source} の長いメモ`))
        const last = m.getByText(/試験の記録/).last()
        const left = await sendToEnd(page, last)
        expect(left.found, `${when}：左に、縦に送れる区画がない`).toBe(true)
        expect(left.moved, `${when}：場面：左が短く、送れていない`).toBeGreaterThan(0)
        expect(await hiddenBecause(instructed), `${when}：場面：指示のメモが全部見えたままで、左を送れていない`).not.toBeNull()
        await expectSeen(at(`${when} 左を最後まで送った後`, [...always, ['最後の記録', last], ...contact]))
        expect.soft(Math.abs((await boxOf(phoneNumber)).y - phoneBefore), `${when}：左を送ると、右の電話番号も動いた`).toBeLessThanOrEqual(1)

        // 右（電話番号・記録の欄・対応済みにする）を最後まで。中身が収まる大きさでは送る量は 0
        const lastBefore = (await boxOf(last)).y
        const openReport = m.getByRole('button', { name: 'この報告の結果を開く' })
        const right = await sendToEnd(page, openReport)
        expect(right.found, `${when}：右に、縦に送れる区画がない`).toBe(true)
        await expectSeen(at(`${when} 右を最後まで送った後`, [...always, ['右の最後の［この報告の結果を開く］', openReport]]))
        expect.soft(Math.abs((await boxOf(last)).y - lastBefore), `${when}：右を送ると、左の記録も動いた`).toBeLessThanOrEqual(1)
        expect.soft(Math.abs((await boxOf(heading(page, '結果への対応', p))).y - headTop), `${when}：送ると見出しが動いた`).toBeLessThanOrEqual(1)
      })
    }
  }

  await openExam(page, p)
  await nav(page).getByRole('button', { name: '結果への対応', exact: true }).click()
  await expect(orders(page)).toBeVisible()
  await check('医師', SIZES)

  // 空・失敗：見出しの行は、指示があるときと同じ所
  await resizeAndSettle(page, low)
  const headTop = (await boxOf(heading(page, '結果への対応', p))).y
  const states: [string, (body: Json) => Json | null, string][] = [
    ['空', (body) => ({ ...body, openCount: 0, openExplainAtVisitCount: 0, reports: [] }), 'この患者への対応の指示はありません。'],
    ['失敗', () => null, '結果への対応を読み込めませんでした。通信を確かめて、読み直してください。'],
  ]
  for (const [state, change, text] of states) {
    await test.step(state, async () => {
      const restore = await overlay(page, `/api/patients/${p.patientId}/lab-followups`, change)
      await nav(page).getByRole('button', { name: '検査結果', exact: true }).click()
      await expect(m.getByRole('table', { name: '検査結果の時系列' })).toBeVisible()
      await nav(page).getByRole('button', { name: '結果への対応', exact: true }).click()
      const shown = m.getByText(text)
      await expect(shown).toBeVisible()
      await layoutSettled(page)
      await expectSeen(at(state, [...(await alwaysSeen(page, '結果への対応', '医師', p)), ['文', shown], ['［対応待ちの一覧に戻る］', backToList]]))
      expect.soft(Math.abs((await boxOf(heading(page, '結果への対応', p))).y - headTop), `${state}：見出しの行の位置が、指示があるときと違う`).toBeLessThanOrEqual(4)
      await expectOnlyPanesScroll(page, state)
      await restore()
    })
  }
  await logout(page)

  // 看護師：対応待ちの一覧の行から開く
  await loginByScreen(page, 'dev-nurse')
  await nav(page).getByRole('button', { name: /^対応待ち/ }).click()
  await expect(page.getByRole('heading', { name: '対応待ち', level: 1 })).toBeVisible()
  await page.getByRole('row').filter({ hasText: p.number }).first().click()
  await rowBand(page).getByRole('button', { name: '患者を開いて対応する' }).click()
  await expect(orders(page)).toBeVisible()
  await check('看護師', [low])
})
