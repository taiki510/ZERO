// #1362（予診の画面P の記録の操作。リスクA。UI-6-2・UI-7-4・UI-7-5・UI-7-6）の通し試験。実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。
// 設計は、チケットの【画面の設計】のコメント。3節の表のうち、本物のブラウザ・配置・サーバーでしか確かめられないもの：
//   1（実際の Enter。看護師だけ。管理栄養士は preinterview-dietitian-visits.e2e.ts、テンプレートの窓の欄は preinterview-templates.e2e.ts の TV-9(3)）、
//   2・3（開いた直後に見えるものとフォーカス）、4（知らせの全文と、名指しするボタンが同時に見える）、6（送り直しても1件）、8（2度押し）。
// ほかの状態・断りの組・別の患者・順番の入れ替えは、画面の試験（web/src/records/preinterviewRecord.acceptance.test.tsx）。
// 範囲の外（422）と送り直しの 403 は、決まった応答で起こす（測定の項目の範囲は医療機関で共有なので、ほかの試験に当てないため）。架空の患者だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e preinterview-record
import type { Browser, Locator, Page, Route } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { apiOk, button, expectSeen, expectText, hiddenBecause, main, nav, own, prepareVisit, rowOf, sameDay, staffPage, uniqueKana, type Json, type Staff, type Visit } from './support/nutrition.ts'
import { snap } from './support/album.ts'
import { unseen } from './support/visible.ts'

const heights = [660, 768] as const
const newId = () => crypto.randomUUID()
const recordName = '予診を記録する'
const resendName = 'もう一度送って確かめる'
const confirmName = '値を確かめたので保存する'

const done = '予診を記録しました。受付の状態：予診済み'
const unknown = '予診を記録できたか、確かめられませんでした。［もう一度送って確かめる］を押してください。同じ内容を送るので、二重には記録しません。'
const outside = '入力の確かめ：範囲の外の値があります。値を確かめてから保存してください。'

// ---- 準備（API） ----

type Item = { itemId: string; standardKind: string | null; unit: string }
type Row = { preinterviewId: string; versionNumber: number; measuredAt: string; interview: string | null; measurements: { standardKind: string | null; value: string }[] }
const rowsOf = async (nurse: Page, v: Visit) => (await apiOk(nurse, 'GET', `/api/encounters/${v.encounterId}/preinterviews?patientId=${v.patientId}`)).preinterviews as Row[]
const itemsOf = async (nurse: Page) => (await apiOk(nurse, 'GET', '/api/measurement-items')).items as Item[]
const pulseOf = (items: Item[], value: number) => {
  const pulse = items.find((i) => i.standardKind === 'pulse_rate')
  expect(pulse, '標準の測定の項目に脈拍がない').toBeDefined()
  return { itemId: pulse!.itemId, unit: pulse!.unit, value, confirmOutOfRange: false }
}
async function record(nurse: Page, v: Visit, pulse: number, interview: string | null = null): Promise<string> {
  const made = await apiOk(nurse, 'POST', `/api/encounters/${v.encounterId}/preinterviews`, {
    requestId: newId(), patientId: v.patientId, measuredAt: new Date().toISOString(), measurements: [pulseOf(await itemsOf(nurse), pulse)], ...(interview === null ? {} : { interview }),
  })
  return String(made.preinterviewId)
}
const longName = '架空 長名前春子左衛門尉之子'
/** 氏名14字・同じ読みの印あり。継続中の病名6件（右の面）。 */
async function prepareLong(clerk: Page, doctor: Page): Promise<Visit> {
  expect(longName).toHaveLength(14)
  const kana = uniqueKana(18)
  await prepareVisit(clerk, '架空 長名前花子左衛門尉之子', '1957-02-03', kana)
  const v = await prepareVisit(clerk, longName, '1958-03-14', kana)
  for (const [i, n] of ['一', '二', '三', '四', '五', '六'].entries()) {
    await apiOk(doctor, 'POST', `/api/encounters/${v.encounterId}/diseases`, {
      requestId: newId(), patientId: v.patientId, disease: { name: { coded: false, text: `架空の継続病名${n}` }, modifiers: [], startedOn: '2026-01-01', suspected: i === 1, primary: i === 0, outcome: { kind: 'none' } },
    })
  }
  return v
}
/** この受付に当たる検査の指示（当日・院内）を1件確定する。 */
async function orderLab(doctor: Page, v: Visit, test: { releaseId: string; code: string }): Promise<void> {
  const created = await apiOk(doctor, 'POST', `/api/encounters/${v.encounterId}/lab-orders`, { requestId: newId(), patientId: v.patientId })
  const path = `/api/lab-orders/${String(created.labOrderId)}`
  const saved = await apiOk(doctor, 'PUT', `${path}/draft`, { ...own(v), expectedRevision: created.revision, timing: 'same_day', destination: 'inside', items: [{ itemNo: 1, testReleaseId: test.releaseId, testCode: test.code }] })
  await apiOk(doctor, 'POST', `${path}/finalize`, { requestId: newId(), ...own(v), expectedRevision: saved.revision })
}

/** 使い終わったら必ず閉じる、職員ごとのブラウザの枠。 */
async function withStaff(browser: Browser, run: (open: (user: 'dev-clerk' | 'dev-doctor' | 'dev-nurse') => Promise<Page>) => Promise<void>): Promise<void> {
  const opened: Staff[] = []
  try {
    await run(async (user) => {
      const staff = await staffPage(browser, user)
      opened.push(staff)
      return staff.page
    })
  } finally {
    for (const s of opened) await s.close()
  }
}

// ---- 画面の操作 ----

const heading = (page: Page, v: Visit) => page.getByRole('heading', { name: new RegExp(`^予診\\s*対象：患者ID\\s*${v.number}`) })
const form = (page: Page) => page.getByRole('form', { name: recordName })
const field = (page: Page, name: string) => form(page).getByLabel(new RegExp(`^${name}`))
const measured = (page: Page) => main(page).getByLabel('測った日', { exact: true })
const measuredTime = (page: Page) => main(page).getByLabel('時刻', { exact: true })
async function openP(page: Page, v: Visit): Promise<void> {
  await button(nav(page), '受付一覧').click()
  await rowOf(page, v).click()
  await button(page.getByRole('region', { name: '選んだ行の操作' }), '予診を開く').click()
  await expect(heading(page, v)).toBeVisible()
  await expect(field(page, '血圧（上）')).toBeAttached()
  await expect(page.getByText('予診を読み込んでいます…')).toHaveCount(0)
}
const createPath = /\/api\/encounters\/[^/]+\/preinterviews$/
/** この画面が送った、予診の作成の要求（送った順）。 */
function watchPosts(page: Page): Json[] {
  const posts: Json[] = []
  page.on('request', (r) => {
    if (r.method() === 'POST' && createPath.test(new URL(r.url()).pathname)) posts.push(r.postDataJSON() as Json)
  })
  return posts
}
/** 次の作成の要求1回だけの扱いを決める。 */
async function nextCreate(page: Page, handle: (route: Route) => Promise<void>): Promise<void> {
  let used = false
  await page.route(createPath, async (route) => {
    if (used || route.request().method() !== 'POST') return route.fallback()
    used = true
    return handle(route)
  })
}
/** サーバーでは記録されて、応答だけが届かない。 */
const loseAnswer = async (route: Route) => {
  const answer = await route.fetch()
  expect(answer.status(), 'サーバーに記録されていない').toBe(201)
  await route.abort('connectionreset')
}
const refuse = (status: number, body: Json) => (route: Route) => route.fulfill({ status, contentType: 'application/problem+json', body: JSON.stringify({ title: 'x', status, ...body }) })
const refuseRange = async (page: Page) => {
  const pulse = pulseOf(await itemsOf(page), 0)
  return refuse(422, { type: 'urn:zero:problem:out-of-range-unconfirmed', outOfRange: [{ itemId: pulse.itemId, value: '720', rangeLow: '30', rangeHigh: '200' }] })
}
/** 予診の面（スクロールする区画とページ）を、上の端か下の端へ送る。 */
async function scrollSurface(page: Page, to: 'top' | 'end'): Promise<void> {
  await form(page).evaluate((el, where) => {
    for (let p: Element | null = el; p !== null; p = p.parentElement) {
      if (/auto|scroll/.test(getComputedStyle(p).overflowY) || p === document.documentElement) p.scrollTop = where === 'end' ? p.scrollHeight : 0
    }
  }, to)
}
const notice = (page: Page, text: string) => main(page).locator('[role="status"], [role="alert"]').filter({ hasText: text.slice(0, 12) }).last()

// ---- 受入条件1 ----

test('#1362 受入条件1・UI-7-5・HZ-192（看護師。測定の7つの欄と測った日時。結果が分からない間も）：欄で実際に Enter を押しても予診が記録されない。［予診を記録する］に移ってからの Enter では記録される', async ({ browser, page: clock }) => {
  await sameDay(clock, 180_000)
  await withStaff(browser, async (open) => {
    const clerk = await open('dev-clerk')
    const nurse = await open('dev-nurse')
    const v = await prepareVisit(clerk, '架空 春子', '1958-03-14', uniqueKana())
    const posts = watchPosts(nurse)
    await openP(nurse, v)
    await field(nurse, '脈拍').fill('72')
    const names = ['血圧（上）', '血圧（下）', '脈拍', '体温', '身長', '体重', 'SpO2']
    const pressEach = async () => {
      for (const target of [...names.map((n) => field(nurse, n)), measured(nurse), measuredTime(nurse)]) {
        await target.focus()
        await nurse.keyboard.press('Enter')
        await expect(target, 'Enter で別の所へ移った').toBeFocused()
      }
      await nurse.waitForTimeout(1_000) // 送っていれば、この間に届く
    }
    await pressEach()
    expect(posts, '欄の Enter で送った').toHaveLength(0)
    expect(await rowsOf(nurse, v)).toHaveLength(0)
    await expect(field(nurse, '脈拍')).toHaveValue('72')

    await nextCreate(nurse, loseAnswer)
    await button(nurse, recordName).focus()
    await nurse.keyboard.press('Enter')
    await expectText(nurse, unknown)
    await pressEach()
    expect(posts, '結果が分からない間の、欄の Enter で送った').toHaveLength(1)
    expect(await rowsOf(nurse, v)).toHaveLength(1)
  })
})

// ---- 受入条件2・3（開いた直後） ----

test('#1362 受入条件2・3・UI-6-2・UI-7-4（1366×660 と 1366×768。氏名14字・病名6件・予診0件・検査の指示0件）：開いた直後に、面を送らずに［予診を記録する］・測った日時・最初の測定の欄の全部が見え、フォーカスが最初の測定の欄にある', async ({ browser, page: clock }) => {
  await sameDay(clock, 240_000)
  await withStaff(browser, async (open) => {
    const v = await prepareLong(await open('dev-clerk'), await open('dev-doctor'))
    const nurse = await open('dev-nurse')
    for (const height of heights) {
      await nurse.setViewportSize({ width: 1366, height })
      await openP(nurse, v)
      await expect(nurse.getByText('架空の継続病名六')).toBeVisible()
      await expect(field(nurse, '血圧（上）'), `1366×${height}：開いた直後のフォーカス`).toBeFocused()
      await snap(nurse, `preinterview-open-${height}`)
      await expectSeen(`1366×${height}：`, [
        ['［予診を記録する］', button(nurse, recordName)],
        ['測った日の欄', measured(nurse)],
        ['時刻の欄', measuredTime(nurse)],
        ['最初の測定の欄', field(nurse, '血圧（上）')],
      ])
    }
  })
})

test('#1362 受入条件2・3・REQ-410 の5（1366×660 と 1366×768。検査の指示5件・病名6件・予診3件（訂正あり・取消・聞き取り8行））：開いた直後に［予診を記録する］の全部と「本日の検査」の見出しが見える。最初の測定の欄が見えないときは面を送らず、フォーカスは見出しにある。下まで送っても、押すボタンのそばに対象の患者IDと氏名が見える', async ({ browser, page: clock }) => {
  await sameDay(clock, 300_000)
  await withStaff(browser, async (open) => {
    const doctor = await open('dev-doctor')
    const v = await prepareLong(await open('dev-clerk'), doctor)
    const tests = ((await apiOk(doctor, 'GET', '/api/order-masters/lab-tests?q=&limit=50')).items as { releaseId: string; code: string; specimen: string }[]).filter((t) => t.specimen === 'blood')
    expect(tests.length, '架空の検査マスタに血液の検査がない').toBeGreaterThan(0)
    for (let i = 0; i < 5; i++) await orderLab(doctor, v, tests[i % tests.length]!)
    const nurse = await open('dev-nurse')
    const corrected = await record(nurse, v, 720)
    const before = (await rowsOf(nurse, v))[0]!
    await apiOk(nurse, 'POST', `/api/preinterviews/${corrected}/corrections`, { requestId: newId(), ...own(v), expectedVersionNumber: 1, reason: '架空の打ち間違い', measuredAt: before.measuredAt, measurements: [pulseOf(await itemsOf(nurse), 72)] })
    const voided = await record(nurse, v, 75)
    await apiOk(nurse, 'POST', `/api/preinterviews/${voided}/void`, { requestId: newId(), ...own(v), expectedVersionNumber: 1, reason: '架空の別の患者の予診だった' })
    await record(nurse, v, 78, Array.from({ length: 8 }, (_, i) => `架空の聞き取り${i + 1}行目`).join('\n'))

    for (const height of heights) {
      const at = `1366×${height}：`
      await nurse.setViewportSize({ width: 1366, height })
      await openP(nurse, v)
      await expect(nurse.locator('[data-preinterview-id]')).toHaveCount(3)
      const lab = nurse.getByRole('heading', { name: /^本日の検査/ })
      await expect(lab).toContainText('5件')
      await nurse.waitForTimeout(500) // 後から届く読みと、それに続くフォーカスの移りを待つ
      const first = field(nurse, '血圧（上）')
      const firstHidden = await hiddenBecause(first)
      await expect(firstHidden === null ? first : heading(nurse, v), `${at}最初の測定の欄は${firstHidden ?? '見えている'}`).toBeFocused()
      await expectSeen(at, [['［予診を記録する］', button(nurse, recordName)], ['「本日の検査」の見出し', lab]])

      await scrollSurface(nurse, 'end')
      const patient = new RegExp(`^\\s*対象：患者ID\\s*${v.number}\\s*${[...longName.replace(/\s/g, '')].join('\\s*')}\\s*$`)
      const shown = await Promise.all((await main(nurse).locator('*').filter({ hasText: patient }).all()).map((l) => hiddenBecause(l)))
      expect.soft(shown, `${at}下まで送ると、対象の患者ID・氏名が画面にない`).toContain(null)
      // #1601 VD-6-3：見出しの行はスクロールする区画の外にあるので、下まで送っても見出しと戻るボタンが残る
      await expectSeen(`${at}下まで送った後：`, [
        ['［予診を記録する］', button(nurse, recordName)],
        ['見出し', heading(nurse, v)],
        ['［受付一覧に戻る］', button(main(nurse), '受付一覧に戻る')],
      ])
    }
  })
})

// ---- 受入条件2（知らせとボタン） ----

test('#1362 受入条件2・UI-6-2（1366×660 と 1366×768。氏名14字・病名6件。範囲の外・結果が分からない・送り直しが 403・記録できた）：面を一番上に送っても一番下に送っても、知らせの全文と、知らせが名指しするボタンが同時に見え、フォーカスが body に落ちない', async ({ browser, page: clock }) => {
  await sameDay(clock, 300_000)
  await withStaff(browser, async (open) => {
    const v = await prepareLong(await open('dev-clerk'), await open('dev-doctor'))
    const nurse = await open('dev-nurse')
    for (const height of heights) {
      await nurse.setViewportSize({ width: 1366, height })
      await openP(nurse, v)
      const check = async (state: string, text: string, names: readonly string[]) => {
        await expectText(nurse, text)
        for (const to of ['top', 'end'] as const) {
          await scrollSurface(nurse, to)
          const at = `1366×${height}・${state}・${to === 'top' ? '一番上' : '一番下'}：`
          expect.soft(await unseen(notice(nurse, text), text), `${at}知らせの全文`).toBeNull()
          await expectSeen(at, names.map((n) => [`［${n}］`, button(nurse, n)] as [string, Locator]))
        }
        await expect.soft(nurse.locator('body'), `${state}の後のフォーカス`).not.toBeFocused()
      }
      await field(nurse, '脈拍').fill('72')
      const place = (await button(nurse, recordName).boundingBox())!
      await nextCreate(nurse, await refuseRange(nurse))
      await button(nurse, recordName).click()
      await check('範囲の外', outside, [confirmName, recordName])
      const after = (await button(nurse, recordName).boundingBox())!
      expect.soft(Math.abs(after.x - place.x) + Math.abs(after.y - place.y), `1366×${height}：確かめのボタンが出ても［予診を記録する］は動かない`).toBeLessThan(2)

      await nurse.waitForTimeout(1_200) // 続けての押しと数えられない間を置く
      await nextCreate(nurse, loseAnswer)
      await button(nurse, recordName).click()
      await check('結果が分からない', unknown, [resendName])

      await nurse.waitForTimeout(1_200)
      await nextCreate(nurse, refuse(403, {}))
      await button(nurse, resendName).click()
      await expectText(nurse, '前に送った予診が記録されたかは、確かめられませんでした。')
      const at = `${await measured(nurse).inputValue()} ${await measuredTime(nurse).inputValue()}`
      await check('送り直しが 403', `前に送った予診が記録されたかは、確かめられませんでした。上の並びに、測った日時が ${at} の予診があるかを確かめてください。`, [resendName])

      await nurse.waitForTimeout(1_200)
      await button(nurse, resendName).click()
      await check('記録できた', done, [recordName])
    }
    expect(await rowsOf(nurse, v), '高さごとに1件ずつ').toHaveLength(2)
  })
})

// ---- 受入条件4 ----

test('#1362 受入条件4・HZ-104：記録がサーバーに届いて応答だけ落ちたとき、測定値・聞き取り・測った日時のどれも書けず、送り直しは同じ本文・同じ requestId で、サーバーの予診は1件のまま。続けて記録した次の測定は別の1件になる', async ({ browser, page: clock }) => {
  await sameDay(clock, 180_000)
  await withStaff(browser, async (open) => {
    const v = await prepareVisit(await open('dev-clerk'), '架空 春子', '1958-03-14', uniqueKana())
    const nurse = await open('dev-nurse')
    const posts = watchPosts(nurse)
    await openP(nurse, v)
    await field(nurse, '脈拍').fill('72')
    await field(nurse, '体重').fill('58.4')
    await field(nurse, '聞き取り').fill('架空の聞き取り。\n二行目。')
    await nextCreate(nurse, loseAnswer)
    await button(nurse, recordName).click()
    await expectText(nurse, unknown)
    await expect(button(nurse, recordName)).toHaveCount(0)
    for (const [name, target] of [['脈拍', field(nurse, '脈拍')], ['体重', field(nurse, '体重')], ['聞き取り', field(nurse, '聞き取り')], ['測った日', measured(nurse)], ['時刻', measuredTime(nurse)]] as const) await expect(target, `${name}が書ける`).not.toBeEditable()
    await expect(field(nurse, '体重')).toHaveValue('58.4')
    expect(await rowsOf(nurse, v), 'サーバーには1件記録されている').toHaveLength(1)

    await nurse.waitForTimeout(1_200)
    await button(nurse, resendName).click()
    await expectText(nurse, done)
    expect(posts).toHaveLength(2)
    expect(posts[1]).toEqual(posts[0])
    const kept = await rowsOf(nurse, v)
    expect(kept.map((r) => [r.versionNumber, r.interview, ...r.measurements.map((m) => m.value)])).toEqual([[1, '架空の聞き取り。\n二行目。', '72', '58.4']])
    await expect(nurse.locator('[data-preinterview-id]')).toHaveCount(1)
    for (const name of ['脈拍', '体重', '聞き取り']) await expect(field(nurse, name)).toHaveValue('')

    await nurse.waitForTimeout(1_200)
    await field(nurse, '脈拍').fill('74')
    await button(nurse, recordName).click()
    await expect.poll(async () => (await rowsOf(nurse, v)).length).toBe(2)
    expect(posts[2]!.requestId).not.toBe(posts[0]!.requestId)
  })
})

// ---- 2度押し ----

test('#1362・HZ-104・HZ-132（記録できた・範囲の外・結果が分からない × 150ms・600ms × ボタンの中央と左右の端）：応答が返った後に同じ点へ届いた2回目の押しで、もう一度送られず、知らせが替わらず、確かめが飛ばされない', async ({ browser, page: clock }) => {
  await sameDay(clock, 240_000)
  await withStaff(browser, async (open) => {
    const v = await prepareVisit(await open('dev-clerk'), '架空 春子', '1958-03-14', uniqueKana())
    const nurse = await open('dev-nurse')
    const posts = watchPosts(nurse)
    await openP(nurse, v)
    const outcomes = [
      ['記録できた', done, null],
      ['範囲の外', outside, await refuseRange(nurse)],
      ['結果が分からない', unknown, (route: Route) => route.abort('connectionreset')],
    ] as const
    let recorded = 0
    for (const [state, text, handle] of outcomes)
      for (const gap of [150, 600])
        for (const where of ['中央', '左の端', '右の端'] as const) {
          const at = `${state}・${gap}ms・${where}`
          await nurse.waitForTimeout(1_200) // 前の組の押しと続けて数えられない間を置く
          await field(nurse, '脈拍').fill('72')
          if (handle !== null) await nextCreate(nurse, handle)
          const box = (await button(nurse, recordName).boundingBox())!
          const x = where === '中央' ? box.x + box.width / 2 : where === '左の端' ? box.x + 4 : box.x + box.width - 4
          const y = box.y + box.height / 2
          const before = posts.length
          await nurse.mouse.click(x, y)
          await expectText(nurse, text)
          await nurse.waitForTimeout(gap)
          await nurse.mouse.down({ clickCount: gap < 500 ? 2 : 1 })
          await nurse.mouse.up({ clickCount: gap < 500 ? 2 : 1 })
          await nurse.waitForTimeout(700) // 送っていれば、この間に届く
          expect(posts.length - before, `${at}：2回目の押しで送った`).toBe(1)
          await expect(notice(nurse, text), `${at}：知らせが替わった`).toBeVisible()
          if (state === '範囲の外') await expect(button(nurse, confirmName), at).toBeVisible()
          if (state === '結果が分からない') {
            await nurse.waitForTimeout(1_200)
            await button(nurse, resendName).click()
            await expectText(nurse, done)
          }
          if (state !== '範囲の外') recorded++
          expect(await rowsOf(nurse, v), at).toHaveLength(recorded)
        }
  })
})

// ---- 記録した後に、続けて入れる（実装のPR #1410 の画面の確認 U1 で、実装者が足した） ----

test('#1362 U1・UI-4-7・UI-6-2（1366×660 と 1366×768。氏名14字・病名6件）：記録した後に次の値を入れると、「今入れている内容は、まだ記録していません。」までの全文と［予診を記録する］が、面の一番上でも一番下でも見え、打っている欄のフォーカスも［予診を記録する］の位置も変わらない。消すと足した文だけが外れる', async ({ browser, page: clock }) => {
  await sameDay(clock, 240_000)
  await withStaff(browser, async (open) => {
    const v = await prepareLong(await open('dev-clerk'), await open('dev-doctor'))
    const nurse = await open('dev-nurse')
    const notYet = '今入れている内容は、まだ記録していません。'
    for (const [i, height] of heights.entries()) {
      await nurse.setViewportSize({ width: 1366, height })
      await openP(nurse, v)
      await field(nurse, '脈拍').fill('72')
      await button(nurse, recordName).click()
      await expectText(nurse, done)
      await expect(main(nurse)).not.toContainText(notYet)
      const place = (await button(nurse, recordName).boundingBox())!
      const weight = field(nurse, '体重')
      await weight.click()
      await nurse.keyboard.type('58.4')
      await expect(notice(nurse, done)).toContainText(notYet)
      await expect(main(nurse).getByText(notYet, { exact: true })).toHaveCSS('font-weight', '700') // 撮影の環境の字体では太く見えないので、値で確かめる
      const full = `${done}　${notYet}`
      for (const to of ['top', 'end'] as const) {
        await scrollSurface(nurse, to)
        const at = `1366×${height}・${to === 'top' ? '一番上' : '一番下'}：`
        expect.soft(await unseen(notice(nurse, done), full), `${at}知らせの全文`).toBeNull()
        await expectSeen(at, [[`［${recordName}］`, button(nurse, recordName)]])
      }
      await expect(weight).toBeFocused()
      const after = (await button(nurse, recordName).boundingBox())!
      expect.soft(Math.abs(after.x - place.x) + Math.abs(after.y - place.y), `1366×${height}：文を足しても［予診を記録する］は動かない`).toBeLessThan(2)
      expect(await rowsOf(nurse, v), 'まだ記録していない').toHaveLength(i + 1)
      await weight.fill('')
      await expect(main(nurse)).not.toContainText(notYet)
      await expect(notice(nurse, done)).toBeVisible()
    }
  })
})
