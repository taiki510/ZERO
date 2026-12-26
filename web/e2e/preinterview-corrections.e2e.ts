// #531（予診の訂正・取消の画面。リスクA。REQ-106・REQ-204）の通し試験。実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。
// 設計は docs/specs/preinterview.md 15節。確かめの表（15.13）のうち「通し試験」の項目：
//   V-PI-1・V-PI-2：訂正・取消の窓で、送らずに見えるもの（1366×660 と 1366×768、最も長いデータ、時点ごと）
//   V-PI-3：札の［訂正する］［取消にする］の間と、予診の入力の最初の欄
//   V-PI-4：訂正した値が画面P・診察画面・過去の記録に出て、前の値は版の窓だけに出る
//   V-PI-5：前の日の受付の予診を過去の記録から取消す（送った先と文）。V-PI-6：取消した値が画面P・診察画面に既定で出ない
//   V-PI-11：応答が届かず送り直しても、サーバーに二重に残らない
// ほかの状態・職種の組・順番の入れ替えは画面の試験（web/src/records/preinterview*.acceptance.test.tsx）。
// 「前の日の受付」は、ブラウザの時計を翌日にして作る（サーバーの今日の受付が、画面にとって前の日の受付になる。disease-cancel.e2e.ts と同じ）。
// 架空の患者だけを使う。動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e preinterview-corrections
import type { Browser, Locator, Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { addAllergy, apiOk, button, expectText, hiddenBecause, main, nav, openExam, prepareVisit, rowOf, sameDay, staffPage, uniqueKana, type Json, type Staff, type Visit } from './support/nutrition.ts'

const dayMs = 24 * 3600_000
const heights = [660, 768] as const
const newId = () => crypto.randomUUID()
const strip = (text: string) => text.replace(/\s/g, '')

// ---- 準備（API） ----

type Kind = 'systolic_bp' | 'diastolic_bp' | 'pulse_rate' | 'body_temperature' | 'body_height' | 'body_weight' | 'spo2'
type Values = Partial<Record<Kind, number>>
type Item = Json & { itemId: string; standardKind: string | null; name: string; unit: string; displayOrder: number }
type Row = { preinterviewId: string; versionNumber: number; measuredAt: string; interview: string | null; measurements: { itemId: string; standardKind: string | null; unit: string; value: string }[]; voiding: { reason: string } | null }

const fullValues: Values = { systolic_bp: 138, diastolic_bp: 82, pulse_rate: 72, body_temperature: 36.4, body_height: 158.2, body_weight: 584, spo2: 98 }
const own = (v: Visit) => ({ patientId: v.patientId, encounterId: v.encounterId })

async function measurements(nurse: Page, values: Values): Promise<Json[]> {
  const items = (await apiOk(nurse, 'GET', '/api/measurement-items')).items as Item[]
  return Object.entries(values).map(([kind, value]) => {
    const item = items.find((i) => i.standardKind === kind)
    expect(item, `標準の測定の項目 ${kind} がない`).toBeDefined()
    return { itemId: item!.itemId, unit: item!.unit, value, confirmOutOfRange: false }
  })
}
/** 看護師の予診を1件記録し、その予診のIDを返す。 */
async function record(nurse: Page, v: Visit, values: Values, interview: string | null = null): Promise<string> {
  const made = await apiOk(nurse, 'POST', `/api/encounters/${v.encounterId}/preinterviews`, {
    requestId: newId(), patientId: v.patientId, measuredAt: new Date().toISOString(), measurements: await measurements(nurse, values), ...(interview === null ? {} : { interview }),
  })
  return String(made.preinterviewId)
}
const rowsOf = async (who: Page, v: Visit): Promise<Row[]> => (await apiOk(who, 'GET', `/api/encounters/${v.encounterId}/preinterviews?patientId=${v.patientId}`)).preinterviews as Row[]
async function current(who: Page, v: Visit, id: string): Promise<Row> {
  const found = (await rowsOf(who, v)).find((r) => r.preinterviewId === id)
  expect(found, 'サーバーにその予診がない').toBeDefined()
  return found!
}
const versionsOf = async (who: Page, v: Visit, id: string): Promise<Row[]> => (await apiOk(who, 'GET', `/api/preinterviews/${id}/versions?patientId=${v.patientId}&encounterId=${v.encounterId}`)).versions as Row[]
const weightOf = (r: Row) => r.measurements.find((m) => m.standardKind === 'body_weight')?.value
/** 別の画面で、同じ看護師が先に訂正した。 */
async function correctElsewhere(nurse: Page, v: Visit, id: string, values: Values): Promise<void> {
  const now = await current(nurse, v, id)
  await apiOk(nurse, 'POST', `/api/preinterviews/${id}/corrections`, {
    requestId: newId(), ...own(v), expectedVersionNumber: now.versionNumber, reason: '架空の、別の画面での訂正', measuredAt: now.measuredAt, measurements: await measurements(nurse, values), ...(now.interview === null ? {} : { interview: now.interview }),
  })
}
const voidByApi = (nurse: Page, v: Visit, id: string, reason: string) => apiOk(nurse, 'POST', `/api/preinterviews/${id}/void`, { requestId: newId(), ...own(v), expectedVersionNumber: 1, reason })

/** 氏名14字・カナ22字・同じ読みの印あり・アレルギーあり（15.13）。 */
const longName = '架空 長名前春子左衛門尉之子'
async function prepareLong(clerk: Page, doctor: Page): Promise<Visit> {
  const kana = uniqueKana(18)
  expect([longName.length, kana.length]).toEqual([14, 22])
  await prepareVisit(clerk, '架空 長名前花子左衛門尉之子', '1957-02-03', kana)
  const v = await prepareVisit(clerk, longName, '1958-03-14', kana)
  await addAllergy(doctor, v)
  return v
}
const longEnd = '（架空の聞き取りの終わり）'
const longInterview = `${'架空の長い聞き取り。'.repeat(200).slice(0, 2000 - longEnd.length)}${longEnd}`

/** 使い終わったら必ず閉じる、職員ごとのブラウザの枠。 */
async function withStaff(browser: Browser, run: (open: (user: 'dev-clerk' | 'dev-doctor' | 'dev-nurse', now?: Date) => Promise<Page>) => Promise<void>): Promise<void> {
  const opened: Staff[] = []
  try {
    await run(async (user, now) => {
      const staff = await staffPage(browser, user, now)
      opened.push(staff)
      return staff.page
    })
  } finally {
    for (const s of opened) await s.close()
  }
}

// ---- 画面の操作 ----

async function openP(page: Page, v: Visit): Promise<void> {
  await button(nav(page), '受付一覧').click()
  await rowOf(page, v).click()
  await button(page.getByRole('region', { name: '選んだ行の操作' }), '予診を開く').click()
  await expect(page.getByRole('heading', { name: new RegExp(`^予診\\s*対象：患者ID\\s*${v.number}`) })).toBeVisible()
  await expect(page.getByRole('form', { name: '予診を記録する' })).toBeVisible()
}
async function openH(page: Page, v: Visit): Promise<void> {
  await button(nav(page), '過去の記録').click()
  await expect(page.getByRole('heading', { level: 1, name: /過去の記録/ })).toContainText(v.number)
}
/** 窓の外の、その予診の札。 */
const card = (page: Page, id: string) => page.locator(`[data-preinterview-id="${id}"]:not([role="dialog"] *)`)
async function openWindow(page: Page, id: string, press: string, title: string): Promise<Locator> {
  await button(card(page, id), press).click()
  const dialog = page.getByRole('dialog', { name: title })
  await expect(dialog).toBeVisible()
  return dialog
}
const openCorrection = async (page: Page, id: string): Promise<Locator> => {
  const dialog = await openWindow(page, id, '訂正する', '予診を訂正する')
  await expect(dialog.getByRole('table')).toBeVisible()
  return dialog
}
const openVoid = (page: Page, id: string) => openWindow(page, id, '取消にする', '予診を取消にする')
const rowOfItem = (dialog: Locator, name: string) => dialog.getByRole('row').filter({ has: dialog.page().getByRole('rowheader', { name, exact: true }) })
const fieldOf = (dialog: Locator, name: string) => rowOfItem(dialog, name).getByRole('textbox')
const reasonBox = (dialog: Locator) => dialog.getByRole('textbox', { name: /の理由（200文字まで）/ })
const textIn = async (scope: Locator) => strip(await scope.innerText())
async function expectSays(scope: Locator, ...texts: string[]): Promise<void> {
  for (const t of texts) await expect.poll(() => textIn(scope), { message: `「${t}」が出ない`, timeout: 10_000 }).toContain(strip(t))
}

type Post = { path: string; body: Json }
/** この画面が送った訂正・取消の要求（送った順）。 */
function watchPosts(page: Page): Post[] {
  const posts: Post[] = []
  page.on('request', (r) => {
    const path = new URL(r.url()).pathname
    if (r.method() === 'POST' && path.startsWith('/api/preinterviews/')) posts.push({ path, body: r.postDataJSON() as Json })
  })
  return posts
}
/** 次の送信を途中で止める。fail を呼ぶと、サーバーに届かないまま応答が失われる。 */
async function holdSend(page: Page): Promise<{ fail: () => Promise<void> }> {
  const path = /\/api\/preinterviews\/[^/]+\/(corrections|void)$/
  let release: () => void = () => undefined
  const held = new Promise<void>((r) => (release = r))
  await page.route(path, async (route) => {
    await held
    await route.abort('connectionreset')
  })
  return {
    fail: async () => {
      release()
      await expectText(page, '確かめられませんでした')
      await page.unroute(path)
    },
  }
}

// ---- 送らずに見えるか ----

const literal = (text: string) => strip(text).replace(/[.*+?^${}()|[\]\\]/g, '\\$&')
/**
 * root の中の文（要素の切れ目と空白によらない。正規表現は空白を除いた文に当てる）の全部の行が、画面とスクロールする区画の中にあり、
 * 上に何も重なっていないか。見えていれば null。
 */
async function unseen(root: Locator, text: string | RegExp): Promise<string | null> {
  return root.evaluate((el, source) => {
    const places: { node: Node; offset: number }[] = []
    let all = ''
    const walker = document.createTreeWalker(el, NodeFilter.SHOW_TEXT)
    for (let node = walker.nextNode(); node !== null; node = walker.nextNode()) {
      const s = node.textContent ?? ''
      for (let offset = 0; offset < s.length; offset++) {
        if (/\s/.test(s[offset]!)) continue
        all += s[offset]
        places.push({ node, offset })
      }
    }
    const found = new RegExp(source).exec(all)
    if (found === null) return 'その文がない'
    const first = places[found.index]!
    const last = places[found.index + found[0].length - 1]!
    const range = document.createRange()
    range.setStart(first.node, first.offset)
    range.setEnd(last.node, last.offset + 1)
    let top = 0
    let bottom = window.innerHeight
    for (let p = first.node.parentElement; p !== null && p !== document.documentElement; p = p.parentElement) {
      const style = getComputedStyle(p)
      if (style.overflowY !== 'visible') {
        top = Math.max(top, p.getBoundingClientRect().top)
        bottom = Math.min(bottom, p.getBoundingClientRect().bottom)
      }
      // 画面に固定された窓は、その外側の区画の端では切れない
      if (style.position === 'fixed') break
    }
    const lines = [...range.getClientRects()].filter((r) => r.width > 0 && r.height > 0)
    if (lines.length === 0) return '文字の行がない'
    for (const r of lines) {
      if (r.top < top - 1 || r.bottom > bottom + 1) return `はみ出している（上${Math.round(r.top)} 下${Math.round(r.bottom)}、見える範囲 上${Math.round(top)} 下${Math.round(bottom)}）`
      const hit = document.elementFromPoint((r.left + r.right) / 2, (r.top + r.bottom) / 2)
      if (hit === null || !el.contains(hit)) return `ほかの要素（${hit?.tagName ?? 'なし'}）が重なっている`
    }
    return null
  }, typeof text === 'string' ? literal(text) : text.source)
}
/** 窓が画面に収まり、文・理由の欄・ボタンの全部が見えていること。ボタンは、挙げたものだけが窓にある。 */
async function expectWindow(dialog: Locator, at: string, texts: readonly (string | RegExp)[], buttons: readonly string[] | null): Promise<void> {
  for (const t of texts) expect.soft(await unseen(dialog, t), `${at}：「${String(t)}」の全部が見えない`).toBeNull()
  expect.soft(await hiddenBecause(reasonBox(dialog)), `${at}：理由の欄の全部が見えない`).toBeNull()
  const shown = await dialog.getByRole('button').all()
  expect(shown.length, `${at}：窓のボタンの数`).toBeGreaterThanOrEqual(2)
  for (const b of shown) expect.soft(await hiddenBecause(b), `${at}：ボタン［${await b.innerText()}］の全部が見えない`).toBeNull()
  if (buttons !== null) for (const name of buttons) await expect.soft(button(dialog, name), `${at}：［${name}］がない`).toHaveCount(1)
  const page = dialog.page()
  const box = (await dialog.boundingBox())!
  expect.soft(box.y >= 0 && box.y + box.height <= page.viewportSize()!.height + 0.5, `${at}：窓が画面からはみ出た`).toBe(true)
}
/** 内容の区画（表か、測った日時の文を囲むスクロールする区画）を、上の端か下の端へ送る。 */
async function scrollContent(inside: Locator, to: 'top' | 'end'): Promise<void> {
  await inside.evaluate((el, where) => {
    for (let p = el.parentElement; p !== null && p.closest('[role="dialog"]') !== null; p = p.parentElement) {
      if (/auto|scroll/.test(getComputedStyle(p).overflowY)) p.scrollTop = where === 'end' ? p.scrollHeight : 0
    }
  }, to)
}
/** 訂正の表の、全部が見えている行の数（留めた列の見出しの下に隠れた行は数えない）。 */
const visibleRows = (dialog: Locator) =>
  dialog.getByRole('table').evaluate((table) => {
    let top = table.querySelector('thead')?.getBoundingClientRect().bottom ?? 0
    let bottom = window.innerHeight
    for (let p = table.parentElement; p !== null; p = p.parentElement) {
      const style = getComputedStyle(p)
      if (style.overflowY !== 'visible') {
        top = Math.max(top, p.getBoundingClientRect().top)
        bottom = Math.min(bottom, p.getBoundingClientRect().bottom)
      }
      if (style.position === 'fixed') break
    }
    return [...table.querySelectorAll('tbody tr')].map((r) => r.getBoundingClientRect()).filter((r) => r.top >= top - 1 && r.bottom <= bottom + 1).length
  })
/** el を囲むスクロールする区画の、今見えている高さが何行分か。 */
const visibleLinesAround = (el: Locator) =>
  el.evaluate((inner) => {
    const s = getComputedStyle(inner)
    const line = s.lineHeight === 'normal' ? parseFloat(s.fontSize) * 1.2 : parseFloat(s.lineHeight)
    let top = 0
    let bottom = window.innerHeight
    for (let p = inner.parentElement; p !== null; p = p.parentElement) {
      const ps = getComputedStyle(p)
      if (ps.overflowY !== 'visible') {
        top = Math.max(top, p.getBoundingClientRect().top + parseFloat(ps.paddingTop))
        bottom = Math.min(bottom, p.getBoundingClientRect().bottom - parseFloat(ps.paddingBottom))
      }
      if (ps.position === 'fixed') break
    }
    return (bottom - top) / line
  })

const patientTexts = (v: Visit) => [v.name, v.kana, v.number, /1958\/03\/14（満\d+歳）/]

test('V-PI-1・PI-H1：訂正の窓で、患者・版の番号・取り違えのときの案内・理由の欄・押せない理由か変更の一覧か知らせ・ボタンが、1366×660 と 1366×768 で時点ごとに見え、内容の区画を最後まで送れる', async ({ browser, page: clock }) => {
  await sameDay(clock, 420_000)
  await withStaff(browser, async (open) => {
    const clerk = await open('dev-clerk')
    const doctor = await open('dev-doctor')
    const nurse = await open('dev-nurse')
    const v = await prepareLong(clerk, doctor)
    const id = await record(nurse, v, fullValues, longInterview)
    // 医療機関の項目5つ（名前20字）は、この画面の応答にだけ足す（ほかの試験と分け合う設定を変えない。足した項目の値はサーバーに送らない）
    const extra = Array.from({ length: 5 }, (_, i) => `架空の医療機関が足した長い名前の項目${'甲乙丙丁戊'[i]!}号`)
    expect(extra[0]!.length).toBe(20)
    await nurse.route(/\/api\/measurement-items(\?.*)?$/, async (route) => {
      const response = await route.fetch()
      const json = (await response.json()) as { items: Item[] }
      const base = json.items.find((i) => i.standardKind === 'body_height')!
      await route.fulfill({ response, json: { items: [...json.items, ...extra.map((name, i) => ({ ...base, itemId: `00000000-0000-4000-8000-00000000b00${i}`, code: `extra_${i}`, standardKind: null, name, displayOrder: 900 + i }))] } })
    })
    await openP(nurse, v)

    for (const height of heights) {
      await nurse.setViewportSize({ width: 1366, height })
      const now = (await current(nurse, v, id)).versionNumber
      const fixed = [...patientTexts(v), `第${now}版`, `訂正後の内容を第${now + 1}版として記録します。第${now}版は「訂正済み」として残ります。別の患者の予診だったときは、訂正でなく［取消にする］を使ってください。`]
      const normal = ['やめる', '訂正を記録する']
      const at = (when: string) => `1366×${height}・${when}`

      let d = await openCorrection(nurse, id)
      const table = () => d.getByRole('table')
      await expectWindow(d, at('開いた直後'), [...fixed, /訂正するところがありません。|訂正の理由を入れると［訂正を記録する］を押せます。/], normal)
      expect.soft(await visibleRows(d), at('開いた直後に見える行の数')).toBeGreaterThanOrEqual(3)

      await fieldOf(d, '脈拍').fill('73')
      await fieldOf(d, '体重').fill('58.4')
      await reasonBox(d).fill('架空の訂正の理由。'.repeat(30).slice(0, 200))
      await scrollContent(table(), 'top')
      await expect(button(d, '訂正を記録する')).toBeEnabled()
      await expectWindow(d, at('2つ変えて押せるとき'), [...fixed, '変更 2件：脈拍、体重'], normal)
      expect.soft(await visibleRows(d), at('2つ変えて押せるときに見える行の数')).toBeGreaterThanOrEqual(2)

      const time = await fieldOf(d, '測った時刻').inputValue()
      await fieldOf(d, '測った時刻').fill(time === '00:01' ? '00:00' : '00:01')
      for (const name of ['血圧（上）', '血圧（下）', '脈拍', '体温', '身長', '体重', 'SpO2', ...extra]) await fieldOf(d, name).fill('1')
      await fieldOf(d, '聞き取り').fill(`${longInterview.slice(1)}`)
      await scrollContent(table(), 'top')
      const many = /変更14件：.+ほか\d+件/
      await expectWindow(d, at('全部の行を変えたとき'), [...fixed, many], normal)
      expect.soft(await visibleRows(d), at('全部の行を変えたときに見える行の数')).toBeGreaterThanOrEqual(2)

      await scrollContent(table(), 'end')
      await expectWindow(d, at('最後まで送った後'), [...fixed, many], normal)
      expect.soft(await unseen(rowOfItem(d, '聞き取り').getByRole('cell').first(), longEnd), at('今の版の聞き取りの終わり')).toBeNull()

      const held = await holdSend(nurse)
      await button(d, '訂正を記録する').click()
      await expectSays(d, '訂正を記録しています…')
      await scrollContent(table(), 'top')
      await expectWindow(d, at('記録中'), [...fixed, '訂正を記録しています…'], null)
      expect.soft(await visibleRows(d), at('記録中に見える行の数')).toBeGreaterThanOrEqual(2)
      await held.fail()
      await scrollContent(table(), 'top')
      await expectWindow(d, at('結果が分からない間'), [...fixed, '訂正を記録できたか、確かめられませんでした。［もう一度送って確かめる］を押してください。二重には記録しません。'], ['やめる', 'もう一度送って確かめる'])
      expect.soft(await visibleRows(d), at('結果が分からない間に見える行の数')).toBeGreaterThanOrEqual(2)
      await button(d, 'やめる').click()
      await expect(d).toBeHidden()

      // 別の画面で先に訂正されていた（サーバーの本物の 409。何も記録されない）
      d = await openCorrection(nurse, id)
      await fieldOf(d, '体重').fill('58.4')
      await reasonBox(d).fill('架空の訂正の理由。'.repeat(30).slice(0, 200))
      await correctElsewhere(nurse, v, id, { ...fullValues, pulse_rate: 70 + now })
      await button(d, '訂正を記録する').click()
      const conflict = `この予診は、別の画面であなたが先に訂正しています（今は第${now + 1}版）。この訂正はまだ記録していません。入力は残っています。左の「今の版」と見比べて、もう一度［訂正を記録する］を押してください。`
      await expectSays(d, conflict)
      await scrollContent(table(), 'top')
      await expectWindow(d, at('先に訂正されていたとき'), [...patientTexts(v), `第${now + 2}版`, conflict, '別の患者の予診だったときは、訂正でなく［取消にする］を使ってください。'], normal)
      expect.soft(await visibleRows(d), at('先に訂正されていたときに見える行の数')).toBeGreaterThanOrEqual(2)
      expect((await current(nurse, v, id)).versionNumber).toBe(now + 1)

      await button(d, 'やめる').click()
      const discard = '記録していない訂正があります。入力を捨てて閉じますか。'
      await expectSays(d, discard)
      await expectWindow(d, at('入力を捨てるかを確かめる間'), [...patientTexts(v), discard], ['閉じずに戻る', '入力を捨てて閉じる'])
      await button(d, '入力を捨てて閉じる').click()
      await expect(d).toBeHidden()
      // 次の大きさのために、画面P の並びを今の版にする
      await openP(nurse, v)
    }
  })
})

const caution = '取り違えた相手の患者の氏名・患者IDは書かないでください（この患者の記録に残ります）。'
const mistype = '打ち間違いは［訂正する］で直せます。'
const guides = {
  本日: '別の患者の予診だったときは、取消の後、正しい患者の本日の受付を開いて、新しく記録してください（値は写りません）。',
  前の日: '前の日の受付には、新しく記録できません。別の患者の予診だったときも、正しい患者の本日の受付に入れないでください（今日の値として読まれます）。残す必要があれば、医師に伝えてください。',
} as const

for (const day of ['前の日', '本日'] as const) {
  test(`V-PI-2・PI-H6：${day}の受付の取消の窓で、患者・版の番号・取り違えのときの案内・理由の欄・押せない理由か知らせ・ボタンが、1366×660 と 1366×768 で開いた直後・取消している間・結果が分からない間に見え、内容の区画を最後まで送れる`, async ({ browser, page: clock }) => {
    await sameDay(clock, 300_000)
    await withStaff(browser, async (open) => {
      const clerk = await open('dev-clerk')
      const doctor = await open('dev-doctor')
      const nurse = await open('dev-nurse', day === '前の日' ? new Date(Date.now() + dayMs) : undefined)
      const v = await prepareLong(clerk, doctor)
      const id = await record(nurse, v, fullValues, longInterview)
      await openP(nurse, v)
      if (day === '前の日') await openH(nurse, v)

      for (const height of heights) {
        await nurse.setViewportSize({ width: 1366, height })
        const at = (when: string) => `1366×${height}・${when}`
        const d = await openVoid(nurse, id)
        const inside = d.getByText(/測った日時/).first()
        const fixed = [...patientTexts(v), '第1版', '次の予診を取消にします。元に戻せません。', guides[day]]
        await expectWindow(d, at('開いた直後'), [...fixed, '予診は「取消」の印と理由を付けて残ります。受付の状態は変わりません。', mistype, caution, '理由を入れると［取消にする］を押せます。'], ['やめる', '取消にする'])
        expect.soft(await visibleLinesAround(inside), at('開いた直後の内容の区画の行の数')).toBeGreaterThanOrEqual(2)
        await scrollContent(inside, 'end')
        expect.soft(await unseen(d, longEnd), at('聞き取りの終わりまで送れる')).toBeNull()
        await expectWindow(d, at('最後まで送った後'), fixed, ['やめる', '取消にする'])

        await reasonBox(d).fill('架空の取消の理由。'.repeat(30).slice(0, 200))
        const held = await holdSend(nurse)
        await button(d, '取消にする').click()
        await expectSays(d, '取消しています…')
        await expectWindow(d, at('取消している間'), [...fixed, '取消しています…'], null)
        await held.fail()
        await expectWindow(d, at('結果が分からない間'), [...fixed, '取消にできたか、確かめられませんでした。'], ['やめる', 'もう一度送って確かめる'])
        expect.soft(await visibleLinesAround(inside), at('結果が分からない間の内容の区画の行の数')).toBeGreaterThanOrEqual(2)
        // 結果が分からない間は、要らない文を出さない（15.4。余りがないため）
        for (const gone of [mistype, caution, '受付の状態は変わりません。', '理由を入れると［取消にする］を押せます。']) expect.soft(await textIn(d), at(`結果が分からない間に「${gone}」が残っている`)).not.toContain(strip(gone))
        await button(d, 'やめる').click()
        await expect(d).toBeHidden()
      }
      expect((await current(nurse, v, id)).voiding, '一度もサーバーに届いていない').toBeNull()
    })
  })
}

test('V-PI-3（訂正あり（第2版）の自分の予診1件だけ。取消・ほかの職員の予診が混ざる並びは画面の確認）・DC-V6：札の［訂正する］と［取消にする］が同じ行で間が空き、病名6件でも予診の入力の最初の欄が、送らずに見える', async ({ browser, page: clock }) => {
  await sameDay(clock, 240_000)
  await withStaff(browser, async (open) => {
    const clerk = await open('dev-clerk')
    const doctor = await open('dev-doctor')
    const nurse = await open('dev-nurse')
    const v = await prepareLong(clerk, doctor)
    for (const [i, n] of ['一', '二', '三', '四', '五', '六'].entries()) {
      await apiOk(doctor, 'POST', `/api/encounters/${v.encounterId}/diseases`, {
        requestId: newId(), patientId: v.patientId, disease: { name: { coded: false, text: `架空の継続病名${n}` }, modifiers: [], startedOn: '2026-01-01', suspected: i === 1, primary: i === 0, outcome: { kind: 'none' } },
      })
    }
    const id = await record(nurse, v, { systolic_bp: 138, diastolic_bp: 82, pulse_rate: 72, body_weight: 584 }, '低血糖の症状はなし。食事は間食が増えた。')
    await correctElsewhere(nurse, v, id, { systolic_bp: 138, diastolic_bp: 82, pulse_rate: 72, body_weight: 58.4 })
    for (const height of heights) {
      await nurse.setViewportSize({ width: 1366, height })
      await openP(nurse, v)
      await expect(nurse.getByText('架空の継続病名六')).toBeVisible()
      const at = `1366×${height}`
      await expectSays(card(nurse, id), '訂正あり（第2版）', '体重 58.4 kg')
      const correct = button(card(nurse, id), '訂正する')
      const cancel = button(card(nurse, id), '取消にする')
      for (const b of [correct, cancel]) expect.soft(await hiddenBecause(b), `${at}：札のボタン`).toBeNull()
      const [a, b] = [(await correct.boundingBox())!, (await cancel.boundingBox())!]
      expect.soft(Math.abs(a.y + a.height / 2 - (b.y + b.height / 2)), `${at}：2つのボタンが同じ行`).toBeLessThan(4)
      expect.soft(b.x - (a.x + a.width), `${at}：［訂正する］の右に、間を空けて［取消にする］`).toBeGreaterThanOrEqual(16)
      const first = nurse.getByRole('form', { name: '予診を記録する' }).locator('input, textarea, select').first()
      expect.soft(await hiddenBecause(first), `${at}：予診の入力の最初の欄`).toBeNull()
      expect(await nurse.evaluate(() => window.scrollY), `${at}：ページを送っていない`).toBe(0)
    }
  })
})

test('V-PI-4・REQ-106：画面P から体重を 584.0 → 58.4 に訂正すると、画面P・過去の記録・診察画面に新しい値だけが出て、前の値と理由は版の窓だけに出る', async ({ browser, page: clock }) => {
  await sameDay(clock, 240_000)
  await withStaff(browser, async (open) => {
    const clerk = await open('dev-clerk')
    const nurse = await open('dev-nurse')
    const v = await prepareVisit(clerk, '架空 春子', '1958-03-14', uniqueKana())
    const id = await record(nurse, v, { pulse_rate: 72, body_weight: 584 }, '低血糖の症状はなし。\n食事は間食が増えた。')
    const before = await current(nurse, v, id)
    const posts = watchPosts(nurse)
    await openP(nurse, v)
    const d = await openCorrection(nurse, id)
    await expect(d.getByRole('heading', { name: '予診を訂正する' })).toBeFocused()
    await fieldOf(d, '体重').fill('58.4')
    await reasonBox(d).fill('体重の小数点の打ち忘れ')
    await button(d, '訂正を記録する').click()
    await expect(d).toBeHidden()
    await expectText(nurse, '予診を訂正しました（', '前の版は［古い版を見る］で読めます。医師には自動で知らせません。')

    expect(posts.map((p) => p.path)).toEqual([`/api/preinterviews/${id}/corrections`])
    expect(posts[0]!.body).toMatchObject({ patientId: v.patientId, encounterId: v.encounterId, expectedVersionNumber: 1, reason: '体重の小数点の打ち忘れ' })
    const after = await current(nurse, v, id)
    expect([after.versionNumber, weightOf(after), after.interview]).toEqual([2, '58.4', before.interview])
    expect(Date.parse(after.measuredAt), '時刻に触らなければ、測った日時は秒まで元のまま').toBe(Date.parse(before.measuredAt))

    const reason = '体重の小数点の打ち忘れ'
    const expectNewOnly = async (page: Page, where: string) => {
      await expectSays(card(page, id), '体重 58.4 kg', '訂正あり（第2版）')
      for (const old of ['584.0', reason]) expect(await textIn(main(page)), `${where}に「${old}」が出ている`).not.toContain(old)
    }
    await expectNewOnly(nurse, '画面P')
    const expectVersions = async (page: Page) => {
      const versions = await openWindow(page, id, '古い版を見る', '予診の版')
      await expectSays(versions, '第2版　最新（訂正あり）', '第1版　訂正済み（第2版に置き換え）', '体重 58.4 kg', '体重 584.0 kg', reason)
      await button(versions, '閉じる').click()
      await expect(versions).toBeHidden()
    }
    await expectVersions(nurse)
    await openH(nurse, v)
    await expectNewOnly(nurse, '過去の記録')
    await expectVersions(nurse)

    const doctor = await open('dev-doctor')
    await openExam(doctor, v)
    await expectNewOnly(doctor, '診察画面')
    // 診察画面には訂正・取消を置かない（15.2）。版は読める
    for (const name of ['訂正する', '取消にする']) await expect(button(card(doctor, id), name)).toHaveCount(0)
    await expectVersions(doctor)
  })
})

test('V-PI-5（前の日の受付の取消だけ。訂正・本日の受付・日付の境目は画面の試験）・PI-H6・HZ-131：過去の記録から取消すと、選んだ行の患者・受付・予診・版を送り、同じ受付の別の予診と同じ読みの別の患者の予診は変わらず、窓と完了の知らせに前の日の文だけが出る', async ({ browser, page: clock }) => {
  await sameDay(clock, 240_000)
  await withStaff(browser, async (open) => {
    const clerk = await open('dev-clerk')
    const nurse = await open('dev-nurse', new Date(Date.now() + dayMs))
    const kana = uniqueKana()
    const p1 = await prepareVisit(clerk, '架空 春子', '1958-03-14', kana)
    const p1dash = await prepareVisit(clerk, '架空 春子', '1959-04-15', kana)
    const wrong = await record(nurse, p1dash, { body_weight: 712 }, 'P1のつもりの聞き取り（架空）')
    const right = await record(nurse, p1dash, { body_weight: 61.3 })
    const others = await record(nurse, p1, { body_weight: 71.2 })
    const posts = watchPosts(nurse)
    await openP(nurse, p1dash)
    await openH(nurse, p1dash)
    const d = await openVoid(nurse, wrong)
    await expectSays(d, p1dash.number, '1959/04/15', '体重 712.0 kg', 'P1のつもりの聞き取り（架空）', guides['前の日'])
    for (const absent of [p1.number, '61.3', '71.2', '新しく記録してください']) expect(await textIn(d), `窓に「${absent}」が出ている`).not.toContain(absent)
    await reasonBox(d).fill('別の患者の予診だった')
    await button(d, '取消にする').click()
    await expect(d).toBeHidden()
    await expectText(nurse, '予診を取消しました（', '別の患者の予診だったときも、値を正しい患者の本日の受付に入れないでください。残す必要があれば、医師に伝えてください。')
    expect(await textIn(main(nurse))).not.toContain('新しく記録してください')

    expect(posts.map((p) => p.path)).toEqual([`/api/preinterviews/${wrong}/void`])
    expect(posts[0]!.body).toMatchObject({ patientId: p1dash.patientId, encounterId: p1dash.encounterId, expectedVersionNumber: 1, reason: '別の患者の予診だった' })
    await expect(card(nurse, wrong), '取消した行は、過去の記録の並びから消える').toHaveCount(0)
    await expectSays(card(nurse, right), '体重 61.3 kg')
    expect((await current(nurse, p1dash, wrong)).voiding).toMatchObject({ reason: '別の患者の予診だった' })
    for (const [v, id] of [[p1dash, right], [p1, others]] as const) expect(await current(nurse, v, id)).toMatchObject({ versionNumber: 1, voiding: null })
  })
})

test('V-PI-6（画面P と診察画面。過去の記録と管理栄養士は画面の試験）・PI-H2・HZ-133：取消した予診の値は開くまで出ず、開くと帯が付く。有効な予診がない受付にだけ注意が出る', async ({ browser, page: clock }) => {
  await sameDay(clock, 240_000)
  await withStaff(browser, async (open) => {
    const clerk = await open('dev-clerk')
    const nurse = await open('dev-nurse')
    const alone = await prepareVisit(clerk, '架空 春子', '1958-03-14', uniqueKana())
    const mixed = await prepareVisit(clerk, '架空 夏子', '1961-07-08', uniqueKana())
    const hidden = '取消した聞き取り（架空）'
    const ids = new Map<Visit, string>()
    for (const v of [alone, mixed]) {
      const id = await record(nurse, v, { body_weight: 711.5 }, hidden)
      await voidByApi(nurse, v, id, '別の患者の予診だった')
      ids.set(v, id)
    }
    await record(nurse, mixed, { pulse_rate: 71 })
    const doctor = await open('dev-doctor')
    for (const [page, show, where] of [[nurse, openP, '画面P'], [doctor, openExam, '診察画面']] as const) {
      for (const v of [alone, mixed]) {
        await show(page, v)
        const c = card(page, ids.get(v)!)
        await expectSays(c, '取消', '別の患者の予診だった')
        for (const value of ['711.5', hidden]) expect(await textIn(main(page)), `${where}に取消した値「${value}」が出ている`).not.toContain(value)
        const notice = strip('この受付に、有効な予診はありません（取消 1件）。')
        if (v === alone) await expectSays(main(page), notice)
        else {
          await expectSays(main(page), '脈拍 71 回/分')
          expect(await textIn(main(page)), `${where}：有効な予診があるのに注意が出ている`).not.toContain('有効な予診はありません')
        }
        await button(c, '取消した内容を開く').click()
        await expectSays(c, '取消した予診です。有効な予診ではありません。', '体重 711.5 kg', hidden)
      }
    }
  })
})

test('V-PI-11（二重にならないことだけ。知らせの文と送り直しが断られたときは画面の試験）・PI-H7・HZ-104：サーバーに届いた後で応答が失われ、送り直すと、同じ本文・同じ requestId が送られ、訂正の版も取消も1つだけ残る', async ({ browser, page: clock }) => {
  await sameDay(clock, 240_000)
  await withStaff(browser, async (open) => {
    const clerk = await open('dev-clerk')
    const nurse = await open('dev-nurse')
    const v = await prepareVisit(clerk, '架空 春子', '1958-03-14', uniqueKana())
    const id = await record(nurse, v, { body_weight: 584 })
    const posts = watchPosts(nurse)
    await openP(nurse, v)
    /** 次の1回だけ、サーバーで処理が終わってから応答を失わせる。 */
    const loseAnswer = async (kind: 'corrections' | 'void') => {
      const statuses: number[] = []
      await nurse.route(new RegExp(`/api/preinterviews/[^/]+/${kind}$`), async (route) => {
        statuses.push((await route.fetch()).status())
        await route.abort('connectionreset')
      }, { times: 1 })
      return statuses
    }

    const lostCorrection = await loseAnswer('corrections')
    let d = await openCorrection(nurse, id)
    await fieldOf(d, '体重').fill('58.4')
    await reasonBox(d).fill('体重の小数点の打ち忘れ')
    await button(d, '訂正を記録する').click()
    await expectSays(d, '訂正を記録できたか、確かめられませんでした。')
    expect(lostCorrection, 'この試験の前提：1回目はサーバーで記録できている').toEqual([200])
    await expect(button(d, '訂正を記録する')).toHaveCount(0)
    await button(d, 'もう一度送って確かめる').click()
    await expect(d).toBeHidden()
    await expectText(nurse, '予診を訂正しました（')
    expect(posts).toHaveLength(2)
    expect(posts[1]).toEqual(posts[0])
    expect((await versionsOf(nurse, v, id)).map((r) => [r.versionNumber, weightOf(r)]).sort()).toEqual([[1, '584.0'], [2, '58.4']])

    const lostVoid = await loseAnswer('void')
    d = await openVoid(nurse, id)
    await reasonBox(d).fill('別の患者の予診だった')
    await button(d, '取消にする').click()
    await expectSays(d, '取消にできたか、確かめられませんでした。')
    expect(lostVoid, 'この試験の前提：1回目はサーバーで取消できている').toEqual([200])
    await button(d, 'もう一度送って確かめる').click()
    await expect(d).toBeHidden()
    await expectText(nurse, '予診を取消しました（')
    expect(posts).toHaveLength(4)
    expect(posts[3]).toEqual(posts[2])
    expect(posts[2]!.body.expectedVersionNumber).toBe(2)
    const rows = await rowsOf(nurse, v)
    expect(rows.map((r) => [r.preinterviewId, r.versionNumber, r.voiding?.reason])).toEqual([[id, 2, '別の患者の予診だった']])
  })
})
