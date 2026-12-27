// 記録の追記の通し試験（#658、リスクA。実装前の受入テスト。実装より先に、実装者とは別に qa が書いた）。本物のブラウザと手元で起動したアプリで確かめる。
//   1. docs/specs/record-addenda.md 11.2（REQ-322、HZ-147・HZ-150）：同じ読みの P1・P1' で、別の医師が P1' の過去の記録から追記し、訂正し、取消す。
//      追記は P1' の元の記録の下にだけ出て、P1 には出ない。追記が残る間は元を取消せず、追記を取消した後は取消せる。
//   2. チケット #658 の【画面の設計】7節：V-07 の物差しで、追記の訂正の確定の窓を、いちばん長くなるデータで測る。
//      体験の設計 7節の V-07 の表は追記の確定の窓を「この表の外」としているので、試験の名前は「V-07 の物差しで」とした。
// API の約束は tests/Zero.Api.Tests/Records/Issue548*、画面の細かい分かれ道は web/src/records/addendum*.acceptance.test.tsx が受け持つ。
// 架空の患者だけを使う（カナは毎回ちがう値）。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e record-addenda（CI は ci.yml の e2e）。
import type { Browser, Locator, Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { waitBeforeDayChange } from './support/caseClock.ts'
import { appUrl, loginByScreen, restrictToApp } from './support/devApp.ts'
import { resizeAndSettle } from './support/layout.ts'

// 押す相手がないときに、試験の持ち時間を使い切らずに落とす
test.use({ viewport: { width: 1366, height: 768 }, actionTimeout: 20_000 })

const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワ'
function uniqueKana(): string {
  let given = ''
  for (let i = 0; i < 6; i++) given += letters[Math.floor(Math.random() * letters.length)]
  return `カクウ ${given}`
}

type Json = Record<string, unknown>

async function api(page: Page, method: string, path: string, body?: unknown): Promise<{ status: number; json: Json }> {
  const token = (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? ''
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

/** 本日の受付一覧から開くので、日付の変わる前は、変わるまで待つ（caseClock.ts）。 */
async function startSameDay(page: Page, baseMs: number): Promise<void> {
  const wait = waitBeforeDayChange(new Date())
  test.setTimeout(baseMs + wait)
  if (wait > 0) await page.waitForTimeout(wait)
  await page.goto('/')
}

// ---------- 準備（流れの外。API） ----------

type Visit = { number: string; patientId: string; encounterId: string }

/** 医事職員として、架空の患者と、担当医 dev-doctor（架空 医師）の受付を作る。 */
async function prepareVisit(page: Page, name: string, kana: string, birthDate: string): Promise<Visit> {
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const person = { name, nameKana: kana, birthDate, sex: 'male', postalCode: null, address: null, phone: null }
  let created = await api(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), ...person })
  if (created.status === 409) {
    const candidatePatientIds = (created.json.candidates as { patientId: string }[]).map((c) => c.patientId)
    created = await api(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), ...person, duplicateDecision: { kind: 'register_as_distinct', candidatePatientIds } })
  }
  expect(created.status, '架空の患者を登録できない').toBeLessThan(400)
  const physician = options.physicians.find((p) => p.displayName === '架空 医師')
  expect(physician, '担当医 dev-doctor が受付の選択肢にない').toBeDefined()
  const encounter = await apiOk(page, 'POST', '/api/encounters', {
    requestId: crypto.randomUUID(), patientId: created.json.patientId, departmentId: options.departments.find((d) => d.name === '内科')!.id,
    attendingPhysician: physician!.staffId, visitKind: 'first', identityLinkAcknowledged: false,
  })
  return { number: String(created.json.patientNumber).padStart(7, '0'), patientId: String(created.json.patientId), encounterId: String(encounter.encounterId) }
}

const soap = (over: Json) => ({ subjective: '', objective: '', assessment: '', plan: '', ...over })
const context = (v: Visit) => ({ patientId: v.patientId, encounterId: v.encounterId })

/** 下書き（既定は第1版の試み1）を保存して確定する。確定した版の ID を返す。 */
async function saveAndFinalize(page: Page, v: Visit, recordId: string, revision: unknown, content: Json, versionNumber = 1): Promise<string> {
  const saved = await apiOk(page, 'PUT', `/api/records/${recordId}/draft`, { ...context(v), versionNumber, attemptNumber: 1, expectedRevision: revision, ...content })
  return String((await apiOk(page, 'POST', `/api/records/${recordId}/finalize`, { requestId: crypto.randomUUID(), ...context(v), versionNumber, attemptNumber: 1, expectedRevision: saved.revision })).versionId)
}

/** 医師として、その受付の記録を書いて確定する。 */
async function finalizeOriginal(page: Page, v: Visit, subjective: string): Promise<{ recordId: string; versionId: string; clinicalAt: unknown }> {
  const created = await apiOk(page, 'POST', `/api/encounters/${v.encounterId}/records`, { requestId: crypto.randomUUID(), patientId: v.patientId, recordType: 'physician_soap' })
  const clinicalAt = (await apiOk(page, 'GET', `/api/encounters/${v.encounterId}`)).acceptedAt
  const recordId = String(created.recordId)
  return { recordId, clinicalAt, versionId: await saveAndFinalize(page, v, recordId, created.revision, { ...soap({ subjective }), clinicalAt }) }
}

type RecordRow = { recordId: string; versionNumber: number; subjective: string; voiding: Json | null; addenda: { recordId: string; versionNumber: number; voiding: Json | null }[] }
async function finalizedOf(page: Page, v: Visit): Promise<RecordRow[]> {
  return (await apiOk(page, 'GET', `/api/encounters/${v.encounterId}/records`)).finalizedVersions as RecordRow[]
}

// ---------- 画面の部品 ----------

const nav = (page: Page) => page.getByRole('navigation', { name: '業務の行き先' })
const examHeading = (page: Page, v: Visit) => page.getByRole('heading', { name: new RegExp(`診察\\s対象：患者ID ${v.number}`) })

async function openExam(page: Page, v: Visit): Promise<void> {
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  const row = page.getByRole('row').filter({ hasText: v.number })
  await expect(row).toHaveCount(1) // 同じ読みの2人がいるので、患者番号で選ぶ
  await row.click()
  await row.press('Enter')
  await expect(examHeading(page, v)).toBeVisible()
}

async function openHistory(page: Page, v: Visit): Promise<void> {
  await openExam(page, v)
  await nav(page).getByRole('button', { name: /過去の記録/ }).click()
  await expect(page.getByRole('heading', { level: 1, name: /過去の記録：/ })).toBeVisible()
  await expect(page.getByRole('region', { name: '開いている患者' })).toContainText(v.number)
}

/** 元の記録のカード（画面X・画面H とも data-record-id を持つ）。 */
const card = (page: Page, recordId: string): Locator => page.locator(`article[data-record-id="${recordId}"]`)
const liveAddendum = (page: Page, recordId: string): Locator => card(page, recordId).locator('article.addendum:not(.addendum-draft):not(.voided)')
const addendumDraft = (page: Page, recordId: string): Locator => card(page, recordId).locator('article.addendum-draft')

/** 今の画面（画面X か画面H）で、元の記録の下に、追記が1件（この版・この中身）出ている。 */
async function expectAddendum(page: Page, recordId: string, band: RegExp, text: string): Promise<void> {
  await expect(card(page, recordId)).toContainText('追記あり（1件）')
  await expect(liveAddendum(page, recordId)).toHaveCount(1)
  await expect(liveAddendum(page, recordId)).toContainText(band)
  await expect(liveAddendum(page, recordId)).toContainText('書いた職員：架空 医師B')
  await expect(liveAddendum(page, recordId)).toContainText(text)
}

test('REQ-322・HZ-147・HZ-150：P1\' の記録に別の医師が過去の記録から追記し、訂正すると、P1\' の診察画面と過去の記録で元の下に「追記あり（1件）」と訂正した版・古い版が出て、同じ読みの P1 には出ない。追記が残る間は元を取消せず、追記を取消した後は取消せる', async ({ page }) => {
  await startSameDay(page, 300_000)
  const kana = uniqueKana()
  await loginByScreen(page, 'dev-clerk')
  const p1 = await prepareVisit(page, '試験 太郎', kana, '1975-04-05')
  const p1b = await prepareVisit(page, '試験 太朗', kana, '1980-04-03')
  await logout(page)

  // 医師A：P1' の記録（と、混ざらないことを見るための P1 の記録）を確定する。
  await loginByScreen(page, 'dev-doctor', { exact: true })
  const mine = await finalizeOriginal(page, p1b, 'P1\'の架空の訴え')
  const others = await finalizeOriginal(page, p1, 'P1の架空の訴え')
  const p1Before = await finalizedOf(page, p1)
  await logout(page)

  // 医師B：P1' の過去の記録で、元の記録に追記して確定する。
  await loginByScreen(page, 'dev-doctor-b', { exact: true })
  await openHistory(page, p1b)
  await card(page, mine.recordId).getByRole('button', { name: '追記する' }).click()
  await expect(addendumDraft(page, mine.recordId)).toHaveCount(1)
  await addendumDraft(page, mine.recordId).getByLabel('S（患者の訴え）').fill('電話で聞いた架空の情報')
  await addendumDraft(page, mine.recordId).getByRole('button', { name: '確定へ進む' }).click()
  const finalize = page.getByRole('dialog', { name: '追記を確定する' })
  await expect(finalize).toContainText(`患者ID ${p1b.number}`)
  await finalize.getByRole('button', { name: '確定する', exact: true }).click()
  await expectAddendum(page, mine.recordId, /追記（確定：/, '電話で聞いた架空の情報')

  // 続けて、書いた医師が訂正する。下書きは追記の下に出て、今の追記はそのまま読める。
  await liveAddendum(page, mine.recordId).getByRole('button', { name: 'この追記を訂正する' }).click()
  const draft = addendumDraft(page, mine.recordId)
  await expect(draft.getByRole('heading', { name: /^追記の訂正の下書き（追記の第2版。今の追記は第1版のまま）：.*第1版への追記$/ })).toBeVisible()
  await expect(draft.getByLabel('S（患者の訴え）')).toHaveValue('電話で聞いた架空の情報')
  await expect(draft.getByLabel('S（患者の訴え）')).toBeFocused()
  await draft.getByLabel('S（患者の訴え）').fill('聞き直した架空の情報')
  await expect(draft.getByRole('button', { name: '内容を確かめて訂正を確定する' })).toBeDisabled()
  await draft.getByLabel(/^訂正の理由/).fill('架空の理由：聞き取りの誤り')
  await draft.getByRole('button', { name: '内容を確かめて訂正を確定する' }).click()
  const correct = page.getByRole('dialog', { name: '追記の訂正を確定する' })
  await expect(correct).toContainText(`患者ID ${p1b.number}`)
  await expect(correct).toContainText('架空の理由：聞き取りの誤り')
  await correct.getByRole('button', { name: '訂正を確定する' }).click()
  const done = card(page, mine.recordId).getByText(/への追記を訂正しました（第2版）。/)
  await expect(done).toBeInViewport({ ratio: 1 })

  // 画面H（過去の記録）と画面X（診察画面）のどちらでも、訂正した版が出て、古い版を読める。P1 には追記が出ない。
  const openers = [['過去の記録', openHistory], ['診察画面', openExam]] as const
  for (const [where, open] of openers) {
    await test.step(`${where}：P1' には訂正した追記と古い版、P1 には追記なし`, async () => {
      await open(page, p1b)
      await expectAddendum(page, mine.recordId, /追記・訂正あり（第2版。/, '聞き直した架空の情報')
      await expect(liveAddendum(page, mine.recordId)).not.toContainText('電話で聞いた架空の情報')
      await liveAddendum(page, mine.recordId).getByRole('button', { name: 'この追記の古い版を見る' }).click()
      const panel = card(page, mine.recordId).locator('.versions-panel')
      await expect(panel).toContainText('訂正済み（第2版に置き換え）')
      await expect(panel).toContainText('架空の理由：聞き取りの誤り')
      await panel.getByRole('row').filter({ hasText: '第1版' }).filter({ hasText: '訂正済み' }).getByRole('button', { name: 'この版を開く' }).click()
      await expect(panel).toContainText('電話で聞いた架空の情報')
      await open(page, p1)
      await expect(card(page, others.recordId)).toContainText('P1の架空の訴え')
      await expect(card(page, mine.recordId)).toHaveCount(0)
      await expect(page.locator('article.addendum')).toHaveCount(0)
      await expect(page.locator('main')).not.toContainText(/追記あり|聞き直した架空の情報|電話で聞いた架空の情報/)
    })
  }
  await logout(page)

  // 医師A：追記が残る間は、元を取消せない（確かめの窓も開かない）。別の医師の追記には、訂正も取消も出ない。
  await loginByScreen(page, 'dev-doctor', { exact: true })
  await openExam(page, p1b)
  await expectAddendum(page, mine.recordId, /追記・訂正あり（第2版。/, '聞き直した架空の情報')
  await expect(liveAddendum(page, mine.recordId).getByRole('button', { name: /この追記を(訂正する|取消にする)/ })).toHaveCount(0)
  await card(page, mine.recordId).getByRole('button', { name: '取消にする', exact: true }).click()
  await expect(card(page, mine.recordId)).toContainText('この記録には有効な追記が1件あります（架空 医師Bの確定した追記）。')
  await expect(page.getByRole('dialog')).toHaveCount(0)
  expect((await finalizedOf(page, p1b))[0]!.voiding).toBeNull()
  await logout(page)

  // 医師B：追記を取消す。
  await loginByScreen(page, 'dev-doctor-b', { exact: true })
  await openHistory(page, p1b)
  await liveAddendum(page, mine.recordId).getByRole('button', { name: 'この追記を取消にする' }).click()
  const voidAddendum = page.getByRole('dialog', { name: '追記を取消にする' })
  await expect(voidAddendum).toContainText(`患者ID ${p1b.number}`)
  await voidAddendum.getByLabel(/取消の理由/).fill('架空の理由：別の記録への追記だった')
  await voidAddendum.getByRole('button', { name: '取消にする' }).click()
  await expect(card(page, mine.recordId)).toContainText('取消した追記が1件あります')
  await expect(liveAddendum(page, mine.recordId)).toHaveCount(0)
  await logout(page)

  // 医師A：元を取消せる。P1 の記録は、始めから終わりまで何も変わらない。
  await loginByScreen(page, 'dev-doctor', { exact: true })
  await openExam(page, p1b)
  await card(page, mine.recordId).getByRole('button', { name: '取消にする', exact: true }).click()
  const voidOriginal = page.getByRole('dialog', { name: '記録を取消にする' })
  await expect(voidOriginal).toContainText(`患者ID ${p1b.number}`)
  await voidOriginal.getByLabel(/取消の理由/).fill('架空の理由：書く受付を誤った')
  await voidOriginal.getByRole('button', { name: '取消にする' }).click()
  await expect(card(page, mine.recordId)).toContainText('取消（取消：')
  const [voided] = await finalizedOf(page, p1b)
  expect(voided!.voiding).not.toBeNull()
  expect(voided!.versionNumber).toBe(1) // 追記の訂正は、元の版を増やさない
  expect(voided!.addenda.map((a) => [a.versionNumber, a.voiding !== null])).toEqual([[2, true]])
  expect(await finalizedOf(page, p1)).toEqual(p1Before)
})

// ---------- V-07 の物差し ----------

const longName = '架空 アレクサンドラマリアイザベラフェルナンデス'
const longKana = 'アレクサンドラマリアイザベラフェルナンデス'
const birth = '1954/04/14'

async function openAsNurse(browser: Browser): Promise<Page> {
  const own = await browser.newContext({ baseURL: appUrl(), viewport: { width: 1366, height: 768 }, locale: 'ja-JP', timezoneId: 'Asia/Tokyo' })
  await restrictToApp(own)
  const page = await own.newPage()
  await page.goto('/')
  await loginByScreen(page, 'dev-nurse', { exact: true })
  return page
}

type Pre = { preinterviewId: string; body: Json }
/** 看護師として、血圧・脈拍・体重の予診を記録する（引用すると3件になる）。 */
async function recordPre(nurse: Page, v: Visit): Promise<Pre> {
  const items = (await apiOk(nurse, 'GET', '/api/measurement-items')).items as { itemId: string; standardKind: string | null; unit: string }[]
  const values = { systolic_bp: 128, diastolic_bp: 76, pulse_rate: 72, body_weight: 61.5 }
  const body = {
    patientId: v.patientId, measuredAt: new Date().toISOString(),
    measurements: Object.entries(values).map(([kind, value]) => {
      const item = items.find((i) => i.standardKind === kind)
      expect(item, `標準の測定の項目 ${kind} がない`).toBeDefined()
      return { itemId: item!.itemId, unit: item!.unit, value, confirmOutOfRange: false }
    }),
  }
  const saved = await apiOk(nurse, 'POST', `/api/encounters/${v.encounterId}/preinterviews`, { requestId: crypto.randomUUID(), ...body })
  return { preinterviewId: String(saved.preinterviewId), body }
}

/**
 * 窓の患者の行の中の文字（氏名・患者ID・生年月日と年齢）と2つのボタンを、項目ごとに位置で測り、全体が画面と窓の中にあり、ほかの物に覆われていないことを確かめる。
 * 窓の全体はスクロールせず、中身の区画だけがスクロールする。
 */
async function measure(page: Page, dialog: Locator, v: Visit, when: string, action: string, notice?: Locator): Promise<void> {
  for (const height of [768, 660]) {
    await resizeAndSettle(page, { width: 1366, height })
    const at = `1366×${height}、${when}`
    const line = dialog.locator('p').filter({ hasText: `患者ID ${v.number}` })
    await expect(line, at).toHaveCount(1)
    const texts = [`患者ID ${v.number}`, longName.replace(' ', '　'), longKana, birth, /（満?\d+歳）/.exec((await line.textContent()) ?? '')?.[0] ?? '年齢が患者の行にない']
    const problems = await line.evaluate((p, wanted) => {
      const window_ = p.closest('[role="dialog"], dialog')!.getBoundingClientRect()
      const nodes: Text[] = []
      const walker = document.createTreeWalker(p, NodeFilter.SHOW_TEXT)
      while (walker.nextNode()) nodes.push(walker.currentNode as Text)
      const whole = nodes.map((n) => n.data).join('')
      const place = (offset: number): [Text, number] => {
        let rest = offset
        for (const n of nodes) {
          if (rest <= n.data.length) return [n, rest]
          rest -= n.data.length
        }
        throw new Error('文字の位置が決まらない')
      }
      return wanted.flatMap((text) => {
        const from = whole.indexOf(text)
        if (from < 0) return [`「${text}」が患者の行にない`]
        const range = document.createRange()
        range.setStart(...place(from))
        range.setEnd(...place(from + text.length))
        return [...range.getClientRects()].filter((r) => r.width > 0).flatMap((r) => {
          const inside = r.top >= Math.max(0, window_.top) && r.bottom <= Math.min(innerHeight, window_.bottom) && r.left >= Math.max(0, window_.left) && r.right <= Math.min(innerWidth, window_.right)
          const top = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2)
          return inside && top !== null && p.contains(top) ? [] : [`「${text}」が全部は見えない（上 ${Math.round(r.top)}、下 ${Math.round(r.bottom)}）`]
        })
      })
    }, texts)
    expect(problems, at).toEqual([])
    for (const name of ['やめる', action]) {
      const button = dialog.getByRole('button', { name, exact: true })
      await expect(button, `${at}、［${name}］`).toHaveCount(1)
      const seen = await button.evaluate((b) => {
        const r = b.getBoundingClientRect()
        const top = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2)
        return r.height > 0 && r.top >= 0 && r.left >= 0 && r.bottom <= innerHeight && r.right <= innerWidth && top !== null && b.contains(top)
      })
      expect(seen, `${at}、［${name}］が全部は見えない`).toBe(true)
    }
    if (notice !== undefined) await expect(notice, `${at}、知らせが全部は見えない`).toBeInViewport({ ratio: 0.99 })
    expect(await dialog.evaluate((d) => d.scrollHeight - d.clientHeight), `${at}、窓の全体がスクロールする`).toBeLessThanOrEqual(1)
    const content = await dialog.getByRole('region').evaluate((r) => ({ inner: r.scrollHeight, seen: r.clientHeight }))
    console.log(`計測 V-07 の物差し ${at}：中身の区画の見える高さ ${content.seen}px（中身 ${content.inner}px）`)
    expect(content.inner, `${at}、中身の区画がスクロールしない`).toBeGreaterThan(content.seen)
    expect(content.seen, `${at}、中身の区画がつぶれて読めない`).toBeGreaterThanOrEqual(40)
  }
}

test('V-07 の物差しで：追記の訂正の窓（診察画面。氏名とカナが長く、理由500文字、4欄とも長文、引用3件、版のずれの注意あり）で、1366×768 と 1366×660 の、開いた直後・区画を最後まで送った後・確定中・結果が分からないとき・引用で断られた後に、氏名・患者ID・生年月日と年齢・［やめる］・実行のボタンが全部見える', async ({ page, browser }) => {
  await startSameDay(page, 240_000)
  await loginByScreen(page, 'dev-clerk')
  const v = await prepareVisit(page, longName, `${uniqueKana()}${longKana}`, birth.replaceAll('/', '-'))
  await logout(page)
  const nurse = await openAsNurse(browser)
  const pre = await recordPre(nurse, v)

  // 準備（API）：医師の記録 → 引用3件の追記を確定 → 元を訂正して第2版（追記は第1版のまま＝版のずれ）。
  await loginByScreen(page, 'dev-doctor', { exact: true })
  const original = await finalizeOriginal(page, v, '架空の訴え')
  const list = (await apiOk(page, 'GET', `/api/encounters/${v.encounterId}/preinterviews?patientId=${v.patientId}`)).preinterviews as { measurements: { measurementId: string }[] }[]
  const quotations = list[0]!.measurements.map((m) => ({ sourceKind: 'preinterview_measurement', sourceId: m.measurementId }))
  const created = await apiOk(page, 'POST', `/api/records/${original.recordId}/addenda`, { requestId: crypto.randomUUID(), ...context(v), baseVersionId: original.versionId })
  await saveAndFinalize(page, v, String(created.recordId), created.revision, { ...soap({ subjective: '架空の追記' }), quotations })
  const correction = await apiOk(page, 'POST', `/api/records/${original.recordId}/corrections`, { requestId: crypto.randomUUID(), ...context(v), baseVersionId: original.versionId })
  await saveAndFinalize(page, v, original.recordId, correction.revision, { ...soap({ subjective: '直した架空の訴え' }), clinicalAt: original.clinicalAt, correctionReason: '架空の理由' }, 2)

  await openExam(page, v)
  await liveAddendum(page, original.recordId).getByRole('button', { name: 'この追記を訂正する' }).click()
  const draft = addendumDraft(page, original.recordId)
  await draft.getByRole('button', { name: 'A（評価）・P（計画）の欄も開く' }).click()
  const long = Array.from({ length: 30 }, (_, i) => `試験の文 ${i + 1}`).join('\n')
  for (const label of [/^S（患者の訴え）/, /^O（診察・検査で分かったこと）/, /^A（評価）/, /^P（計画）/]) await draft.getByRole('textbox', { name: label }).fill(long)
  const reason = `${'架空の理由。'.repeat(83)}以上`
  expect(reason).toHaveLength(500)
  await draft.getByLabel(/^訂正の理由/).fill(reason)
  await draft.getByRole('button', { name: '内容を確かめて訂正を確定する' }).click()

  const dialog = page.getByRole('dialog', { name: '追記の訂正を確定する' })
  const content = dialog.getByRole('region')
  await expect(content).toContainText(`訂正の理由：${reason}`)
  await expect(content.getByRole('group', { name: 'O欄に引用した値' })).toContainText(/72/)
  await expect(content.getByRole('group', { name: 'O欄に引用した値' })).toContainText(/61\.5/)
  await expect(dialog).toContainText('第1版に対して書いた追記です（今は第2版）')
  await measure(page, dialog, v, '開いた直後', '訂正を確定する')

  // キーボードだけで区画に入り、最後まで読める（UI-7-1）
  await page.keyboard.press('Tab')
  await expect(content).toBeFocused()
  await page.keyboard.press('End')
  await expect.poll(() => content.evaluate((d) => d.scrollHeight - d.clientHeight - d.scrollTop), { message: '中身の最後までキーボードで送れない' }).toBeLessThanOrEqual(1)
  await measure(page, dialog, v, '区画を最後まで送った後', '訂正を確定する')

  // 確定の要求をサーバーに届けずに止め、応答が届かない形にする
  let release: () => void = () => undefined
  const held = new Promise<void>((r) => (release = r))
  await page.route('**/api/records/*/finalize', async (route) => {
    await held
    await route.abort('connectionreset')
  })
  await dialog.getByRole('button', { name: '訂正を確定する' }).click()
  await expect(dialog.getByRole('button', { name: '訂正を確定する' })).toBeDisabled()
  await measure(page, dialog, v, '確定中', '訂正を確定する')
  release()
  const unknown = dialog.getByText(/確定できたかどうか確かめられませんでした。/)
  await expect(unknown).toBeVisible()
  await measure(page, dialog, v, '結果が分からないとき', '確定されたか確かめる', unknown)

  // やめて開き直した後に、看護師が予診を訂正する。確定は引用で断られ、窓に理由と、とれる道が出る
  await page.unroute('**/api/records/*/finalize')
  await dialog.getByRole('button', { name: 'やめる' }).click()
  await expect(dialog).toHaveCount(0)
  await draft.getByRole('button', { name: '内容を確かめて訂正を確定する' }).click()
  await expect(dialog.getByRole('button', { name: '訂正を確定する' })).toBeEnabled()
  await apiOk(nurse, 'POST', `/api/preinterviews/${pre.preinterviewId}/corrections`, {
    requestId: crypto.randomUUID(), ...pre.body, encounterId: v.encounterId, expectedVersionNumber: 1, reason: '架空の理由：測り直した',
    measurements: (pre.body.measurements as Json[]).map((m) => ({ ...m, value: Number(m.value) + 1 })),
  })
  await dialog.getByRole('button', { name: '訂正を確定する' }).click()
  const refused = dialog.getByText(/引用した値が、引用した後に訂正または取消されているため、この訂正は確定できません。追記の画面では引用を外せません。/)
  await expect(refused).toBeVisible()
  await expect(dialog.getByRole('button', { name: '訂正を確定する' })).toBeDisabled()
  await measure(page, dialog, v, '引用で断られた後', '訂正を確定する', refused)

  // 断られた訂正は残らず、今の追記は第1版のまま
  expect((await finalizedOf(page, v))[0]!.addenda.map((a) => a.versionNumber)).toEqual([1])
  await nurse.context().close()
})
