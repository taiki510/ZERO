// 結び付けを取り消しても、同じ検体かもしれない別の報告が前の患者に残ること（#1145。リスクA。HZ-528・HZ-555）の通し試験。
// 実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。文と置き場は #1145 の【画面の設計】、番号（LI-V17 など）はその6節の表。
//   ここで確かめる：LI-V17・V18・V19・V21・V22（対応の行き先の文が全部出る場合は #1169）、LI-V26（ほかの報告がある場合の1本）。
//   ここで確かめない：LI-V20（実装者が測り、画面の確認で見る）、LI-V23〜V25・V27 と V26 のほかの報告がない場合（画面の試験）。
// 用語：A は取り消す（取り消した）報告、X は同じ患者に残る、採取日が同じ別の報告。
// 患者・報告・結び付け・取消は、どれも API で作った実データ。差し替えるのは、送信中・結果が分からない間を作る POST と、LI-V19 の理由の長さだけ。
// 架空の患者・架空の検査会社・架空の検査だけを使う。受付番号は上限の20字。
// ヘッドレスの Chromium はスクロールバーを描かないので、縦のスクロールバーが幅を取る場合はここでは確かめない（画面の確認で見る）。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e lab-remaining-resend
import type { Locator, Page } from '@playwright/test'
import { waitBeforeDayChange } from './support/caseClock.ts'
import { loginByScreen } from './support/devApp.ts'
import { expect, test } from './support/test.ts'

type Json = Record<string, unknown>
type Person = { patientId: string; number: string; versionId: string; name: string; kana: string; birthDate: string }
type Report = { reportId: string; accession: string; collectedOn: string }
type Site = { source: string; reviewer: string; p: Person }

const SIZES = [
  { width: 1366, height: 768 },
  { width: 1366, height: 660 },
] as const
/** 架空の8項目（カリウムは検査会社の緊急の印つき）。 */
const ITEMS = [
  ['HBA1C', 'HbA1c', '7.40', '%', '4.6', '6.2', 'H'],
  ['FPG', '空腹時血糖', '131', 'mg/dL', '70', '109', 'H'],
  ['LDL', 'LDLコレステロール', '118', 'mg/dL', '65', '139', ''],
  ['TG', '中性脂肪', '148', 'mg/dL', '30', '149', ''],
  ['CRE', 'クレアチニン', '0.70', 'mg/dL', '0.46', '0.79', ''],
  ['AST', 'AST', '22', 'U/L', '13', '30', ''],
  ['ALT', 'ALT', '25', 'U/L', '10', '42', ''],
  ['K', 'カリウム', '6.4', 'mmol/L', '3.6', '4.8', 'HH'],
] as const
/** 500字の理由：切れ目のない文と、改行の入った文。 */
const UNBROKEN = '消'.repeat(500)
const WITH_LINES = `${'架空：検体の取り違えと検査会社から連絡\n'.repeat(30).slice(0, 499)}。`

const nav = (page: Page) => page.getByRole('navigation', { name: '業務の行き先' })
const main = (page: Page) => page.getByRole('main')
const slash = (iso: string) => iso.replaceAll('-', '/')
const dayBefore = (days: number) => new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Tokyo' }).format(new Date(Date.now() - days * 24 * 3600_000))
const pick = (from: string, n: number) => Array.from({ length: n }, () => from[Math.floor(Math.random() * from.length)]).join('')
const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワ'
const article = (page: Page, day: string) => page.getByRole('article', { name: `検査結果 採取 ${slash(day)}` })
const focusKept = async (page: Page) => expect(await page.evaluate(() => document.activeElement !== null && document.activeElement !== document.body), 'フォーカスがページの外（body）に落ちた').toBe(true)

// ---- 見えているか（文字の全部の行が、画面とスクロールする区画の中に入り、上に何も重なっていない） ----
// lab-matching.e2e.ts の判定と違うのは、固定（position: fixed）の窓の扱いだけ。固定の要素は、DOM の上の区画の overflow では切り取られず、画面で切り取られる。
// 窓を描く場所がスクロールする区画の中（LX・LP）でも、その区画の枠では測らない。窓そのものと窓の中の区画の枠では、今までどおり測る。
// 祖先に固定の基準を変える指定（transform など）が付いたら、本物のブラウザと同じく、その祖先から上の枠でまた測る。

async function hiddenBecause(target: Locator): Promise<string | null> {
  return target.evaluate((el) => {
    const range = document.createRange()
    range.selectNodeContents(el)
    const boxes = Array.from(range.getClientRects()).filter((r) => r.width > 0 && r.height > 0)
    if (boxes.length === 0 || el instanceof HTMLButtonElement) boxes.push(el.getBoundingClientRect())
    const clip = { left: 0, top: 0, right: window.innerWidth, bottom: window.innerHeight }
    const holdsFixed = (s: CSSStyleDeclaration) =>
      [s.transform, s.translate, s.rotate, s.scale, s.perspective, s.filter, s.backdropFilter].some((v) => v !== 'none') ||
      /layout|paint|strict|content/.test(s.contain) ||
      /transform|translate|rotate|scale|perspective|filter|contain/.test(s.willChange)
    let outOfAncestors = false
    for (let n: Element | null = el; n !== null && n !== document.documentElement; n = n.parentElement) {
      const style = getComputedStyle(n)
      if (outOfAncestors && !holdsFixed(style)) continue
      outOfAncestors = style.position === 'fixed'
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

async function expectSeen(at: string, items: [string, Locator][]): Promise<void> {
  for (const [name, target] of items) {
    await expect(target, `${at}：${name} がない`).not.toHaveCount(0)
    expect.soft(await hiddenBecause(target.first()), `${at}：${name} の全部が見えない`).toBeNull()
  }
}

/** 窓の患者（氏名・カナ・患者ID・生年月日・年齢）と、［やめる］・実行のボタン。実行のボタンは送信中に名前が変わるので、窓の最後のボタンで見る。 */
const frame = (d: Locator, p: Person, action: string): [string, Locator][] => [
  ['患者の氏名', d.getByText(p.name)],
  ['患者のカナ', d.getByText(p.kana)],
  ['患者ID', d.getByText(p.number)],
  ['生年月日', d.getByText(new RegExp(slash(p.birthDate)))],
  ['年齢', d.getByText(/\d+\s*歳/)],
  ['［やめる］', d.getByRole('button', { name: 'やめる', exact: true })],
  [`［${action}］`, d.getByRole('button').last()],
]

// ---- 準備（公開の API） ----

async function apiOk(page: Page, method: string, path: string, body?: unknown): Promise<Json> {
  const token = (await page.context().cookies()).find((x) => x.name === 'XSRF-TOKEN')?.value ?? ''
  const response = await page.request.fetch(path, { method, headers: { 'X-XSRF-TOKEN': token }, ...(body === undefined ? {} : { data: body }) })
  const text = await response.text()
  expect(response.status(), `${method} ${path}`).toBeLessThan(400)
  return (text === '' ? {} : JSON.parse(text)) as Json
}

async function logout(page: Page): Promise<void> {
  await page.getByRole('banner').getByRole('button', { name: 'ログアウト' }).click()
  await expect(page.getByRole('form', { name: 'ログイン' })).toBeVisible()
}

/** 日付をまたぐ時間帯をよけ、管理者で検査会社を、医事職員で本日の受付のある患者を作る。医事職員のログインのまま返す。 */
async function start(page: Page): Promise<Site> {
  const date = (await page.request.get('/')).headers()['date']
  expect(date, 'サーバーの応答に Date の見出しがない').toBeDefined()
  const wait = waitBeforeDayChange(new Date(String(date)))
  test.setTimeout(300_000 + wait)
  if (wait > 0) await page.waitForTimeout(wait)
  await page.goto('/')
  await loginByScreen(page, 'dev-admin')
  const source = `R${pick('ABCDEFGHJKLMNPQRSTUVWXYZ23456789', 6)}`
  await apiOk(page, 'POST', '/api/admin/lab-result-sources', { code: source, name: `架空検査センター ${source}`, format: 'zero-fictional-v1', active: true })
  await logout(page)
  await loginByScreen(page, 'dev-clerk')
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const reviewer = options.physicians.find((x) => x.displayName === '架空 医師')!.staffId
  const [name, kana, birthDate] = ['架空川原 美知恵莉子', `カクウガワ${pick(letters, 4)} ${pick(letters, 8)}`, '1961-07-02']
  const made = await apiOk(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), name, nameKana: kana, birthDate, sex: 'male', postalCode: null, address: null, phone: null })
  const patientId = String(made.patientId)
  await apiOk(page, 'POST', '/api/encounters', { requestId: crypto.randomUUID(), patientId, departmentId: options.departments.find((x) => x.name === '内科')!.id, attendingPhysician: reviewer, visitKind: 'first', identityLinkAcknowledged: false })
  const read = await apiOk(page, 'GET', `/api/patients/${patientId}`)
  const p = { patientId, number: String(made.patientNumber).padStart(7, '0'), versionId: String((read.demographicsVersion as Json).versionId), name, kana, birthDate }
  return { source, reviewer, p }
}

/** 8項目の報告を1つ取り込み、手で患者に結び付ける。受付番号は20字。 */
async function importLinked(page: Page, s: Site, tag: string, collectedOn: string, reason: string | null = null): Promise<Report> {
  const accession = `${s.source}-${tag}-`.padEnd(20, '0')
  const file = [
    `H,ZLR,1,${s.source},B-${crypto.randomUUID().slice(0, 8)},${collectedOn}T09:00:00+09:00`,
    ...ITEMS.map(([code, name, value, unit, low, high, flag]) => ['R', accession, '', '', s.p.name, s.p.kana, s.p.birthDate, 'M', collectedOn, collectedOn, code, name, 'N', value, unit, low, high, '', flag].join(',')),
    `T,${ITEMS.length}`,
    '',
  ].join('\n')
  const token = (await page.context().cookies()).find((x) => x.name === 'XSRF-TOKEN')?.value ?? ''
  const imported = await page.request.fetch('/api/lab-result-imports', {
    method: 'POST',
    headers: { 'X-XSRF-TOKEN': token },
    multipart: { requestId: crypto.randomUUID(), file: { name: `${accession}.csv`, mimeType: 'text/csv', buffer: Buffer.from(file, 'utf8') } },
  })
  expect(imported.status(), '架空の検査結果の取り込み').toBeLessThan(400)
  const found = (await apiOk(page, 'POST', '/api/lab-reports/search', { accessionNo: accession })) as { items: { reportId: string }[] }
  const report = { reportId: found.items[0]!.reportId, accession, collectedOn }
  await linkByApi(page, s, report, 1, reason)
  return report
}

async function linkByApi(page: Page, s: Site, r: Report, expectedLinkNo: number, reason: string | null): Promise<void> {
  await apiOk(page, 'POST', `/api/lab-reports/${r.reportId}/links`, { requestId: crypto.randomUUID(), patientId: s.p.patientId, expectedDemographicsVersionId: s.p.versionId, expectedLinkNo, labOrderId: null, reviewerStaffId: s.reviewer, reason })
}

const unlinkByApi = (page: Page, s: Site, r: Report, reason: string, linkNo = 1) => apiOk(page, 'POST', `/api/lab-reports/${r.reportId}/links/${linkNo}/unlink`, { requestId: crypto.randomUUID(), patientId: s.p.patientId, reason })

async function reviewByApi(page: Page, s: Site, r: Report): Promise<void> {
  const resultIds = ((await apiOk(page, 'GET', `/api/lab-reports/${r.reportId}`)).items as { resultId: string }[]).map((x) => x.resultId)
  await apiOk(page, 'POST', `/api/lab-reports/${r.reportId}/reviews`, { requestId: crypto.randomUUID(), patientId: s.p.patientId, linkNo: 1, resultIds })
}

// ---- 画面の操作 ----

/** ［照合できなかった結果］から受付番号で報告（LM3）を開く。 */
async function openMatching(page: Page, r: Report): Promise<void> {
  await nav(page).getByRole('button', { name: /^照合できなかった結果/ }).click()
  await main(page).getByRole('textbox', { name: /受付番号/ }).fill(r.accession)
  await main(page).getByRole('button', { name: '開く', exact: true }).click()
  await expect(page.getByRole('heading', { name: /^検査結果の報告/, level: 1 })).toBeVisible()
  await expect(main(page)).toContainText(r.accession)
}

/** 診察画面の［検査結果］のタブを開き、押した後の読み直しを待つ（lab-followups-patient.e2e.ts の openLabTab と同じ）。 */
async function openLabTab(page: Page, p: Person): Promise<void> {
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  await page.getByRole('row').filter({ hasText: p.number }).click()
  await page.getByRole('region', { name: '選んだ行の操作' }).getByRole('button', { name: '診察画面を開く' }).click()
  await expect(page.getByRole('heading', { name: new RegExp(`診察\\s*対象：患者ID ${p.number}`) })).toBeVisible()
  const tab = page.getByRole('tab', { name: /^検査結果/ })
  await expect(tab).toHaveText(/未確認 \d+/)
  let reread = false
  const asked = page.waitForRequest((r) => {
    const path = new URL(r.url()).pathname
    if (path === `/api/patients/${p.patientId}/lab-results`) reread = true
    return reread && r.method() === 'GET' && /^\/api\/lab-reports\/[^/]+$/.test(path)
  })
  await tab.click()
  expect((await (await asked).response())?.status(), '読み直した報告の応答').toBe(200)
  await expect(page.getByRole('article', { name: /^検査結果 採取/ })).toBeVisible()
}

/** 医師の左の列の「未確認の結果」の下の［知らせ］を開き、この患者の結び付けの取消の知らせを返す。 */
async function openNotice(page: Page, p: Person): Promise<Locator> {
  await nav(page).getByRole('button', { name: /^未確認の結果/ }).click()
  await page.getByRole('group', { name: '範囲' }).getByRole('button', { name: /^知らせ/ }).click()
  const notice = main(page).getByRole('status').filter({ hasText: '結び付けを取り消した結果' }).filter({ hasText: p.number })
  await expect(notice).toHaveCount(1)
  return notice
}

/** その口への POST を、放すまで止めてから切る（送信中と、結果が分からない間を作る）。サーバーには届かない。 */
async function holdAndCut(page: Page, url: RegExp): Promise<{ cut: () => void; restore: () => Promise<void> }> {
  let cut: () => void = () => undefined
  const held = new Promise<void>((r) => (cut = r))
  await page.route(url, async (route) => {
    if (route.request().method() !== 'POST') return route.fallback()
    await held
    await route.abort('connectionreset')
  })
  return { cut, restore: () => page.unroute(url) }
}

const twoRemain = /同じ検体かもしれない別の報告は、この患者に結び付いたままです（2件）。/
const boxHead = '同じ検体かもしれない別の報告の結び付けが、この患者から取り消されています。'
const newMark = '別の報告で結び付けの取消あり'

// ======================================================================

test('HZ-528・LI-V17（取り違えの疑いの注意が出ているときは含まない）：取り消す窓で、残る報告が2件あるとき、開いた直後に残る報告の太字の文の全体が見え、開いた直後・理由500字を入れた後・送信中・結果が分からない間に、患者と2つのボタンが見える（医事職員・1366×768 と 1366×660）', async ({ page }) => {
  const s = await start(page)
  const day = dayBefore(3)
  const a = await importLinked(page, s, 'A', day)
  const x = [await importLinked(page, s, 'X1', day), await importLinked(page, s, 'X2', day)]
  for (const size of SIZES) {
    const at = `${size.width}×${size.height}`
    await page.setViewportSize(size)
    for (const [kind, reason] of [['切れ目なし', UNBROKEN], ['改行入り', WITH_LINES]] as const) {
      await openMatching(page, a)
      await main(page).getByRole('button', { name: '結び付けを取り消す' }).click()
      const d = page.getByRole('dialog', { name: '結び付けを取り消す' })
      const items = frame(d, s.p, '結び付けを取り消す')
      await expect(d).toBeVisible()
      await expectSeen(`${at} 開いた直後`, [...items, ['残る報告の太字の文', d.getByText(twoRemain)]])
      for (const r of x) await expect(d, '残る報告は、1件ずつ全部出す').toContainText(`受付番号 ${r.accession}`)
      await expect(d.getByRole('button', { name: /の報告を開く/ }), '窓の中に、別の報告を開く操作を置かない').toHaveCount(0)

      await d.getByRole('textbox', { name: /理由/ }).fill(reason)
      await expectSeen(`${at} 理由500字（${kind}）`, items)
      const net = await holdAndCut(page, /\/unlink$/)
      await d.getByRole('button', { name: '結び付けを取り消す' }).click()
      await expect(d.getByRole('button', { name: 'やめる', exact: true })).toBeDisabled()
      await expectSeen(`${at} 送信中（${kind}）`, items)
      net.cut()
      await expect(d.getByText(/取り消せたか、確かめられませんでした/)).toBeVisible()
      await expectSeen(`${at} 結果が分からない間（${kind}）`, items)
      await net.restore()
      await d.getByRole('button', { name: 'やめる', exact: true }).click()
      await expect(d).toHaveCount(0)
    }
  }
})

for (const size of SIZES) {
  test(`HZ-528・LI-V18：取り消した直後の報告の画面で、完了の知らせ・残る報告の太字の文・［受付番号 … の報告を開く］がスクロールせずに見え、フォーカスは完了の知らせにある。押すと残る報告だけが開く（医事職員・${size.width}×${size.height}・残り1件・受付番号20字）`, async ({ page }) => {
    const s = await start(page)
    await page.setViewportSize(size)
    const day = dayBefore(3)
    const a = await importLinked(page, s, 'A', day)
    const x = await importLinked(page, s, 'X1', day)
    await openMatching(page, a)
    await main(page).getByRole('button', { name: '結び付けを取り消す' }).click()
    const d = page.getByRole('dialog', { name: '結び付けを取り消す' })
    await d.getByRole('textbox', { name: /理由/ }).fill(UNBROKEN)
    await d.getByRole('button', { name: '結び付けを取り消す' }).click()

    const done = main(page).getByText(/との結び付けを取り消しました/)
    await expect(done).toBeVisible()
    await expect(page.locator(':focus')).toContainText('との結び付けを取り消しました')
    await expect(page.locator(':focus')).toContainText('同じ検体かもしれない別の報告が残っています。下の注意を読んでください。')
    const open = main(page).getByRole('button', { name: `受付番号 ${x.accession} の報告を開く` })
    await expectSeen(`${size.width}×${size.height} 取り消した直後`, [
      ['完了の知らせ', done],
      ['残る報告の太字の文', main(page).getByText(new RegExp(`同じ検体かもしれない別の報告が、前の患者（患者ID\\s*${s.p.number}\\s*${s.p.name.replace(' ', '\\s')}）に結び付いたままです（1件）。`))],
      ['［受付番号 … の報告を開く］', open],
    ])

    await open.click()
    await expect(main(page)).toContainText(x.accession)
    await expect(page.getByRole('heading', { name: /^検査結果の報告/, level: 1 })).toBeFocused()
    await expect(main(page).getByText(/との結び付けを取り消しました/), '前の報告の知らせが残っている').toHaveCount(0)
    await expect(main(page).getByText(boxHead), '残る報告に、取消の囲みがない').toBeVisible()
    await expect(main(page).getByRole('button', { name: '結び付けを取り消す' })).toBeEnabled()
  })
}

test('HZ-528・LI-V19（先頭の値が見えるかは LI-V20）：診察画面で残る報告を開いた直後に、見出しの採取日・前回・状態・新しい印・［確認済みにする］と、囲みの太字の文・［取消の理由と、次にすることを読む］が見え、閉じている間の囲みの高さが理由5字と500字で同じ（医師・1366×768 と 1366×660・報告4件・取消2件）', async ({ page }) => {
  const s = await start(page)
  const day = dayBefore(1)
  const a = [await importLinked(page, s, 'A1', day), await importLinked(page, s, 'A2', day)]
  const x = await importLinked(page, s, 'X1', day)
  for (const days of [8, 15, 22]) await importLinked(page, s, `N${days}`, dayBefore(days))
  await unlinkByApi(page, s, a[0]!, UNBROKEN)
  await unlinkByApi(page, s, a[1]!, WITH_LINES)
  await logout(page)

  // 高さの差は、同じ応答の理由の長さだけを変えて測る
  let short = false
  await page.route(new RegExp(`/api/lab-reports/${x.reportId}(\\?.*)?$`), async (route) => {
    if (!short || route.request().method() !== 'GET') return route.fallback()
    const real = await route.fetch()
    const body = (await real.json()) as { links: { previousUnlinks?: { reason: string }[] }[] }
    const undone = body.links.flatMap((l) => l.previousUnlinks ?? [])
    expect(undone, '短くする理由が応答にない（高さの差を測ったことにならない）').toHaveLength(2)
    for (const u of undone) u.reason = '架空の誤り'
    await route.fulfill({ response: real, json: body })
  })
  await loginByScreen(page, 'dev-doctor')
  for (const size of SIZES) {
    await page.setViewportSize(size)
    await openLabTab(page, s.p)
    const list = page.getByRole('list', { name: '報告の並び' })
    await expect(list.getByRole('listitem')).toHaveCount(4)
    const row = list.getByRole('listitem').filter({ hasText: slash(day) })
    const report = article(page, day)
    const details = report.getByText('取消の理由と、次にすることを読む', { exact: true })
    /** 報告の上の端から、先頭の値の行までの距離（囲みのほかは同じ中身なので、差は囲みの高さの差）。 */
    const openAndMeasure = async (isShort: boolean): Promise<number> => {
      short = isShort
      await list.getByRole('listitem').filter({ hasText: slash(dayBefore(8)) }).getByRole('button').click()
      await expect(article(page, dayBefore(8))).toBeVisible()
      await row.getByRole('button').click()
      await expect(report).toContainText(x.accession)
      await expect(details).toBeVisible()
      await expect(report.getByText(/理由の全文を読む/), '診察画面では、理由を字数で分けない').toHaveCount(0)
      const [top, first] = [await report.boundingBox(), await report.getByRole('listitem').filter({ hasText: 'HbA1c' }).boundingBox()]
      return first!.y - top!.y
    }
    const long = await openAndMeasure(false)
    const head = report.locator('header')
    await expectSeen(`${size.width}×${size.height} 開いた直後`, [
      ['採取日と前回', head.getByText(new RegExp(`前回（採取 ${slash(day)}）`))],
      ['確認の状態', head.getByText('未確認', { exact: true })],
      ['新しい印', head.getByText(newMark)],
      ['［確認済みにする］', head.getByRole('button', { name: '確認済みにする' })],
      ['囲みの太字の文', report.getByText(boxHead)],
      ['囲みの「この患者の検体かを確かめてください。」', report.getByText(/この患者の検体かを確かめてください。/)],
      ['［取消の理由と、次にすることを読む］', details],
    ])
    await expect(row, '報告の並びの行に、新しい印がない').toContainText(newMark)
    expect(Math.abs(long - (await openAndMeasure(true))), '閉じた囲みの高さが、理由の長さで変わる').toBeLessThanOrEqual(1)

    // 開くと、2件の理由の全文が読める
    await openAndMeasure(false)
    await details.click()
    await expect(report.getByText(UNBROKEN)).toBeVisible()
    await expect(report.getByText(WITH_LINES.slice(-60).trim().split('\n').at(-1)!).last()).toBeVisible()
    for (const r of a) await expect(report).toContainText(`受付番号 ${r.accession}`)
  }
})

test('HZ-528・LI-V21：手で結び付けた残る報告（理由500字）を確認済みにする窓で、開いた直後に囲みの太字の文の全体が見え、開いた直後・最後まで送った後・送信中・結果が分からない間に、患者と2つのボタンが見え、8項目の値がスクロールで全部読める（医師・1366×768 と 1366×660・取消の理由500字）', async ({ page }) => {
  const s = await start(page)
  // 取消の理由が、切れ目のない文の日と、改行の入った文の日
  const cases: { day: string; kind: string }[] = []
  for (const [days, kind, reason] of [[1, '切れ目なし', UNBROKEN], [8, '改行入り', WITH_LINES]] as const) {
    const day = dayBefore(days)
    const a = await importLinked(page, s, `A${days}`, day)
    await importLinked(page, s, `X${days}`, day, reason.replaceAll('消', '理'))
    await unlinkByApi(page, s, a, reason)
    cases.push({ day, kind })
  }
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  for (const size of SIZES) {
    await page.setViewportSize(size)
    await openLabTab(page, s.p)
    for (const { day, kind } of cases) {
      const at = `${size.width}×${size.height} 理由500字（${kind}）`
      await page.getByRole('list', { name: '報告の並び' }).getByRole('listitem').filter({ hasText: slash(day) }).getByRole('button').click()
      await article(page, day).getByRole('button', { name: '確認済みにする' }).click()
      const d = page.getByRole('dialog', { name: '検査結果を確認済みにする' })
      const items = frame(d, s.p, '確認済みにする')
      await expect(d).toBeVisible()
      await expectSeen(`${at} 開いた直後`, [...items, ['囲みの太字の文', d.getByText(boxHead)]])

      const body = d.getByRole('region', { name: '確認する値' })
      await expect(body, '囲みは、スクロールする区画の中に置く').toContainText(boxHead)
      for (const [, name] of ITEMS) {
        const line = body.getByRole('row').filter({ has: page.getByRole('rowheader', { name, exact: true }) })
        await line.scrollIntoViewIfNeeded()
        await expectSeen(`${at} 値の表`, [[`${name} の行`, line]])
      }
      await body.evaluate((el) => el.scrollTo({ top: el.scrollHeight }))
      await expectSeen(`${at} 最後まで送った後`, items)

      const net = await holdAndCut(page, /\/reviews$/)
      await d.getByRole('button', { name: '確認済みにする', exact: true }).click()
      await expect(d.getByRole('button', { name: 'やめる', exact: true })).toBeDisabled()
      await expectSeen(`${at} 送信中`, items)
      net.cut()
      const unknown = d.getByText(/確認済みにできたか分かりません/)
      await expect(unknown).toBeVisible()
      await expectSeen(`${at} 結果が分からない間`, [...items, ['分からないという知らせ', unknown]])
      await net.restore()
      await d.getByRole('button', { name: 'やめる', exact: true }).click()
      await expect(d).toHaveCount(0)
    }
  }
})

test('HZ-528・LI-V22：残る報告だけを確認した医師への知らせを、確かめたと記録する窓で、残り2件・理由500字・結び付け直しありでも、開いた直後・送信中・失敗のときに、患者・「元に戻せません」・［やめる］・［記録する］が見える（1366×768 と 1366×660）', async ({ page }) => {
  const s = await start(page)
  const day = dayBefore(3)
  const a = await importLinked(page, s, 'A', day)
  const x = [await importLinked(page, s, 'X1', day), await importLinked(page, s, 'X2', day)]
  await logout(page)
  await loginByScreen(page, 'dev-doctor', { exact: true }) // 確認した医師本人にだけ出るので、予備の利用者に替えない
  await reviewByApi(page, s, x[0]!)
  await logout(page)
  await loginByScreen(page, 'dev-clerk')
  await unlinkByApi(page, s, a, WITH_LINES)
  await linkByApi(page, s, a, 2, '架空：検査会社に確かめた')
  await logout(page)

  await loginByScreen(page, 'dev-doctor', { exact: true })
  const remain = '同じ検体かもしれない別の報告が、この患者に結び付いたままです（2件）。'
  for (const size of SIZES) {
    const at = `${size.width}×${size.height}`
    await page.setViewportSize(size)
    const notice = await openNotice(page, s.p)
    await expect(notice).toContainText(remain)
    await expect(notice).toContainText('あなたは、この報告でなく、下の報告を確認しています。')
    await expect(notice).toContainText('その後、この患者に結び付け直されています。')
    for (const r of x) await expect(notice.getByRole('button', { name: `受付番号 ${r.accession} の結果を開く` })).toBeVisible()
    await notice.getByRole('button', { name: '確かめたと記録する' }).click()
    const d = page.getByRole('dialog', { name: '結び付けの取消の知らせを確かめたと記録する' })
    const items: [string, Locator][] = [...frame(d, s.p, '記録する'), ['「元に戻せません」の文', d.getByText(/記録すると、この知らせは消え、元に戻せません。/)]]
    await expect(d).toBeVisible()
    await expect(d.getByRole('region', { name: '確かめる知らせ' })).toContainText(remain)
    await expectSeen(`${at} 開いた直後`, items)
    const net = await holdAndCut(page, /\/unlink-notices\/ack$/)
    await d.getByRole('button', { name: '記録する', exact: true }).click()
    await expect(d.getByRole('button', { name: 'やめる', exact: true })).toBeDisabled()
    await expectSeen(`${at} 送信中`, items)
    net.cut()
    const failed = d.getByText(/記録できたか分かりません/)
    await expect(failed).toBeVisible()
    await expectSeen(`${at} 失敗`, [...items, ['失敗の知らせ', failed]])
    await net.restore()
    await d.getByRole('button', { name: 'やめる', exact: true }).click()
    await expect(d).toHaveCount(0)
  }
})

test('HZ-572・LI-V22（#1169。残り2件とも、自分が確認し、患者に伝えた記録がある場合）：確かめたと記録する窓で、残り2件・受付番号20字・理由500字・結び付け直しありでも、開いた直後・送信中・失敗のときに、患者・スクロールしない所の文の全部・［やめる］・［記録する］が見える（1366×768 と 1366×660）', async ({ page }) => {
  const s = await start(page)
  const day = dayBefore(3)
  const a = await importLinked(page, s, 'A', day)
  const x = [await importLinked(page, s, 'X1', day), await importLinked(page, s, 'X2', day)]
  await logout(page)
  await loginByScreen(page, 'dev-doctor', { exact: true }) // 確認した医師本人にだけ出るので、予備の利用者に替えない
  const kinds = (await apiOk(page, 'GET', '/api/lab-followup-kinds')).items as { kindId: string; code: string }[]
  for (const r of x) {
    const resultIds = ((await apiOk(page, 'GET', `/api/lab-reports/${r.reportId}`)).items as { resultId: string }[]).map((i) => i.resultId)
    const review = await apiOk(page, 'POST', `/api/lab-reports/${r.reportId}/reviews`, { requestId: crypto.randomUUID(), patientId: s.p.patientId, linkNo: 1, resultIds })
    const made = await apiOk(page, 'POST', `/api/lab-reports/${r.reportId}/follow-ups`, { requestId: crypto.randomUUID(), patientId: s.p.patientId, linkNo: 1, reviewId: review.reviewId, resultIds, kindId: kinds.find((k) => k.code === 'phone')!.kindId, memo: '架空の相談', encounterId: null, completeAtVisit: false, occurredAt: null, note: null })
    await apiOk(page, 'POST', `/api/lab-followups/${String(made.followUpId)}/actions`, { requestId: crypto.randomUUID(), patientId: s.p.patientId, entryKind: 'completion', occurredAt: new Date().toISOString(), method: 'phone', result: null, note: null, encounterId: null, retractsActionId: null })
  }
  await logout(page)
  await loginByScreen(page, 'dev-clerk')
  await unlinkByApi(page, s, a, WITH_LINES)
  await linkByApi(page, s, a, 2, '架空：検査会社に確かめた')
  await logout(page)

  await loginByScreen(page, 'dev-doctor', { exact: true })
  for (const size of SIZES) {
    const at = `${size.width}×${size.height}`
    await page.setViewportSize(size)
    const notice = await openNotice(page, s.p)
    await expect(notice).toContainText('その後、この患者に結び付け直されています。')
    await expect(notice.getByText('患者に伝えた記録があります。')).toHaveCount(2)
    await notice.getByRole('button', { name: '確かめたと記録する' }).click()
    const d = page.getByRole('dialog', { name: '結び付けの取消の知らせを確かめたと記録する' })
    await expect(d).toBeVisible()
    // #1169 の画面の設計 5.2 の1〜5。どれも、スクロールする区画（確かめる知らせ）の外の文
    const sentences: [string, Locator][] = [
      ['5.2 の1', d.getByText(/記録すると、この知らせは消え、元に戻せません。/)],
      ['5.2 の2（対応済みにできるようになる）', d.getByText(/の結果への対応を、担当が対応済みにできるようになります。/)],
      ['5.2 の2（この患者の検体でなければ）', d.getByText(/この患者の検体でなければ、記録の前に［やめる］で閉じ、その結果を開いて［結び付けを確かめる］から取り消してください。/)],
      ['5.2 の3（伝え直し）', d.getByText(/の結果は、患者に伝えた記録があります。伝え直しが要るかを判断してから記録してください。/)],
      ['5.2 の4（一覧の先頭に出なくなる）', d.getByText(/の対応済みの対応は、担当の一覧の先頭に出なくなります。/)],
      ['5.2 の5', d.getByText(/患者に伝えたことや、渡した紙・写しがあれば、訂正の連絡が要るかを判断してから記録してください。/)],
    ]
    const region = d.getByRole('region', { name: '確かめる知らせ' })
    for (const [name, sentence] of sentences.slice(1, 5)) await expect(sentence, `${name} が1つに決まらない`).toHaveCount(1)
    await expect(region.getByText(/担当が対応済みにできるようになります|伝え直しが要るかを判断してから|担当の一覧の先頭に出なくなります/), '5.2 の文を、スクロールする区画の中に置いた').toHaveCount(0)
    // 2〜4 は、当てはまる報告の受付番号を名指しする（2件なので「ほか」にしない）
    for (const r of x) for (const [name, sentence] of [sentences[1]!, sentences[3]!, sentences[4]!]) await expect(sentence, `${name} の受付番号`).toContainText(r.accession)
    const items = [...frame(d, s.p, '記録する'), ...sentences]
    await expectSeen(`${at} 開いた直後`, items)
    const net = await holdAndCut(page, /\/unlink-notices\/ack$/)
    await d.getByRole('button', { name: '記録する', exact: true }).click()
    await expect(d.getByRole('button', { name: 'やめる', exact: true })).toBeDisabled()
    await expectSeen(`${at} 送信中`, items)
    net.cut()
    const failed = d.getByText(/記録できたか分かりません/)
    await expect(failed).toBeVisible()
    await expectSeen(`${at} 失敗`, [...items, ['失敗の知らせ', failed]])
    await net.restore()
    await d.getByRole('button', { name: 'やめる', exact: true }).click()
    await expect(d).toHaveCount(0)
  }
})

test('HZ-589・HZ-528（#1199）：同じ患者へ結び付け直した後、誰も確認しないうちに取り消されても、前の結び付けで確認した医師に、残っている報告の側・取り消した報告の側のどちらの知らせも出て、前の結び付けのことだと書く。確かめたと記録すると消える（医師・1366×768）', async ({ page, browser }) => {
  // page は医事職員、doctor は別のブラウザの医師。入り直すたびに次の確認コードを待たないよう、両方を開いたままにする
  const s = await start(page)
  const day = dayBefore(3)
  const a = await importLinked(page, s, 'A', day)
  const x = await importLinked(page, s, 'X1', day)
  const context = await browser.newContext({ viewport: SIZES[0] })
  try {
    const doctor = await context.newPage()
    await doctor.goto(page.url())
    await loginByScreen(doctor, 'dev-doctor', { exact: true }) // 知らせは確認した医師本人にだけ出るので、予備の利用者に替えない
    await expect(nav(doctor)).toBeVisible()
    const record = async (why: string, inDialog: string) => {
      await doctor.reload()
      const notice = await openNotice(doctor, s.p)
      await expect(notice).toContainText(why)
      await expect(notice).not.toContainText('あなたが確認')
      await notice.getByRole('button', { name: '確かめたと記録する' }).click()
      const d = doctor.getByRole('dialog', { name: '結び付けの取消の知らせを確かめたと記録する' })
      await expect(d.getByRole('region', { name: '確かめる知らせ' })).toContainText(inDialog)
      await expectSeen('開いた直後', frame(d, s.p, '記録する'))
      await d.getByRole('button', { name: '記録する', exact: true }).click()
      await expect(d).toHaveCount(0)
      await expect(notice).toHaveCount(0)
    }

    // X を結び付け1で確認 → 取り消す → 1回目の知らせを既読にする → 結び付け直す（結び付け2は誰も確認しない）
    await reviewByApi(doctor, s, x)
    await unlinkByApi(page, s, x, '架空：検体の取り違えと連絡')
    await apiOk(doctor, 'POST', `/api/lab-reports/${x.reportId}/links/1/unlink-notices/ack`, { requestId: crypto.randomUUID(), patientId: s.p.patientId })
    await linkByApi(page, s, x, 2, '架空：検査会社に確かめた')

    // 残っている X の側：A を取り消す
    await unlinkByApi(page, s, a, '架空：別の患者の検体だった')
    await record('あなたは、この報告でなく、下の報告が前にこの患者に結び付いていたときに、確認したか、対応を指示しました。', '残っている報告が前にこの患者に結び付いていたときに、確認したか、対応を指示しました。')

    // 取り消した報告の側：X をもう一度取り消す
    await unlinkByApi(page, s, x, '架空：やはり別の患者の検体だった', 2)
    const again = 'あなたは、この結果がこの患者に結び付いていたとき（前の結び付けを含みます）に、確認したか、対応を指示しました。'
    await record(again, again)
  } finally {
    await context.close()
  }
})

test('HZ-555・HZ-528・LI-V26（ほかの報告がある場合だけ）：知らせを開いた後に残る報告が取り消されたら、［受付番号 … の結果を開く］を押しても別の報告の値を出さず、そのことを書いてフォーカスを移す。［読み直す］でも別の報告を開かず、職員が選ぶと開く（医師・1366×768）', async ({ page, browser }) => {
  const s = await start(page)
  const day = dayBefore(3)
  const a = await importLinked(page, s, 'A', day)
  const x = await importLinked(page, s, 'X1', day)
  const other = await importLinked(page, s, 'N8', dayBefore(8))
  await logout(page)
  await loginByScreen(page, 'dev-doctor', { exact: true })
  await reviewByApi(page, s, x)
  await logout(page)
  await loginByScreen(page, 'dev-clerk')
  await unlinkByApi(page, s, a, '架空：検体の取り違えと連絡')
  await logout(page)

  await page.setViewportSize(SIZES[0])
  await loginByScreen(page, 'dev-doctor', { exact: true })
  const notice = await openNotice(page, s.p)
  const open = notice.getByRole('button', { name: `受付番号 ${x.accession} の結果を開く` })
  await expect(open).toBeVisible()

  // 知らせを開いたままの間に、医事職員が残る報告も取り消す（別のブラウザ）
  const context = await browser.newContext()
  try {
    const clerk = await context.newPage()
    await clerk.goto(page.url())
    await loginByScreen(clerk, 'dev-clerk')
    await expect(nav(clerk)).toBeVisible()
    await unlinkByApi(clerk, s, x, '架空：同じ検体の送り直しだった')
  } finally {
    await context.close()
  }

  await open.click()
  const table = page.getByRole('table', { name: '検査結果の時系列' })
  await expect(table).toBeVisible()
  const text = '選んだ結果は、もうこの患者の結果ではありません（結び付けが変わりました）。別の報告は開いていません。'
  const reports = page.getByRole('article', { name: /^検査結果 採取/ })
  await expect(main(page).getByText(text)).toBeVisible()
  await expect(reports, '別の報告を開いた').toHaveCount(0)
  await expect(page.locator(':focus')).toContainText(text)
  await focusKept(page)

  await main(page).getByRole('button', { name: '読み直す', exact: true }).click()
  await expect(table).toBeVisible()
  await expect(reports, '［読み直す］で別の報告を開いた').toHaveCount(0)
  await table.getByRole('button', { name: slash(other.collectedOn) }).click()
  await expect(article(page, other.collectedOn)).toContainText(other.accession)
  await expect(main(page).getByText(text), '報告を選んだのに、知らせが残っている').toHaveCount(0)
})
