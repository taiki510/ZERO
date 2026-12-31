// #1415 の PR B（過去の記録 H を器に載せ替える。リスクA）の実装前の受入テスト（通し試験）。テスト担当が実装より先に、実装者とは独立に書いた。
// 画面の試験（jsdom。src/records/historyFrame.acceptance.test.tsx）では測れない、見える位置・送っても残るか・区画・札のすき間を、本物のブラウザで確かめる。
// 照らしたもの：#1415 の受入条件1・11〜13と【画面の設計】の3・5・6節、experience-design.md 7節（V-01）、ui-guidelines.md（UI-2-1・3-7・4-1・4-7・6-10）。
// 患者・受付・記録は、API で作った実データ（帯2が最も高くなる患者：氏名15字・カナ25字・同じ読み・薬のアレルギー・同一人物の疑い3人）。引用の件数だけ、本物の応答に足す。
// ヘッドレスの Chromium はスクロールバーを描かないので、その幅が効く崩れはここでは分からない（画面の確認で見る）。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e history-frame
import type { Locator, Page } from '@playwright/test'
import { layoutSettled, resizeAndSettle } from './support/layout.ts'
import { addAllergy, apiOk, button, daysAgo, finalizedRecord, main, nav, openPatient, own, physicianRecord, prepareVisit, sameDay, staffPage, startExamination, type Json, type Soap, type Visit } from './support/nutrition.ts'
import { expect, test } from './support/test.ts'
import { expectSeen, hiddenBecause } from './support/visible.ts'

type Items = [string, Locator][]

const SIZES = [
  { width: 1366, height: 660 },
  { width: 1366, height: 768 },
  { width: 1920, height: 1080 },
] as const
const low = SIZES[0]
const nameOf = (s: { width: number; height: number }) => `${s.width}×${s.height}`

const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワ'
const pick = (n: number) => Array.from({ length: n }, () => letters[Math.floor(Math.random() * letters.length)]).join('')
const day = (at: Date) => new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Tokyo' }).format(at).replaceAll('-', '/')

const BIRTH = '1958-03-14'
/** 載せ替えの前の、本体の上の端から一覧の始まりまで（画面の設計1節の実測。1366×660・知らせなし・条件なし）。これより下げない（6節）。 */
const LIST_START_BEFORE = 243
/** 取消の理由の上限（500字）。状態の札は折り返さないので、理由まで札に入れると横にはみ出す。 */
const LONG_REASON = '架空の取消の理由。'.repeat(60).slice(0, 500)

const lines = (what: string, n: number) => Array.from({ length: n }, (_, i) => `${what}の${i + 1}行目`).join('\n')
/** 長い記録（S・O 各25行）。最後の文字（P）で、一番下まで送れたかを見る。 */
const long = (who: string): Soap => ({ subjective: lines(`${who}の訴え`, 25), objective: lines(`${who}の所見`, 25), assessment: `${who}の評価`, plan: `${who}の最後の計画` })

// ---------------------------------------------------------------------------
// 画面の場所
// ---------------------------------------------------------------------------

const band2 = (page: Page) => page.getByRole('region', { name: '開いている患者' })
const heading = (page: Page, v: Visit) => main(page).getByRole('heading', { level: 1, name: `過去の記録：${v.name}（患者ID ${v.number}）`, exact: true })
const applied = (page: Page, text: string) => main(page).getByText(`一覧の絞り込み：${text}`, { exact: true })
const NONE = 'なし（すべての記録）'
const list = (page: Page) => main(page).getByRole('list', { name: /診療の日時の新しい順/ })
const cardOf = (page: Page, text: string) => list(page).getByRole('article').filter({ hasText: text })

function identity(page: Page, v: Visit): Items {
  const b = band2(page)
  return [
    ['帯2の患者ID', b.getByText(v.number, { exact: true })],
    ['帯2の氏名', b.getByText(v.name, { exact: true })],
    ['帯2のカナ', b.getByText(v.kana, { exact: true })],
    ['帯2の生年月日と年齢', b.getByText(new RegExp(`^${BIRTH.replaceAll('-', '/')}（満\\d+歳）$`))],
    ['帯2の同じ読みの印', b.getByText('同じ読みの患者あり', { exact: true })],
    ['帯2の薬のアレルギー', b.getByText(/^アレルギー[：:]/).first()],
  ]
}
/** V-01 と受入条件11：帯1（利用者の氏名・職種・［ロック］）、帯2（患者を見分ける項目ごと）、列の現在の項目、見出しの行、今の条件の行。 */
async function alwaysSeen(page: Page, v: Visit, condition: string): Promise<Items> {
  const user = (await apiOk(page, 'GET', '/api/auth/session')).displayName
  const top = page.getByRole('banner')
  return [
    ['帯1の利用者の氏名', top.getByText(`利用者：${String(user)}`, { exact: true })],
    ['帯1の職種', top.getByText('職種：医師', { exact: true })],
    ['帯1の［ロック］', button(top, 'ロック')],
    ...identity(page, v),
    ['列の現在の項目', nav(page).locator('[aria-current="page"]').filter({ hasText: '過去の記録' })],
    ['見出し（画面の名前・氏名・患者ID）', heading(page, v)],
    ['今の条件の行', applied(page, condition)],
  ]
}
const at = (when: string, items: Items): Items => items.map(([name, l]) => [`${when}：${name}`, l])

async function boxOf(l: Locator, name: string): Promise<{ x: number; y: number; width: number; height: number }> {
  const b = await l.boundingBox()
  expect(b, `${name}が画面にない`).not.toBeNull()
  return b!
}

/** V-01：帯2の項目が帯2の中にあり、帯2の下端が、本体・左の列・見出しより下に出ていない。 */
async function expectBandClear(page: Page, v: Visit, when: string): Promise<void> {
  const band = await boxOf(band2(page), '帯2')
  for (const [name, l] of identity(page, v)) {
    const b = await boxOf(l, name)
    expect.soft(b.y >= band.y - 1 && b.y + b.height <= band.y + band.height + 1, `${when}：${name} が帯2の外に出ている`).toBe(true)
  }
  for (const [name, l] of [['本体', main(page)], ['左の列', nav(page)], ['見出し', heading(page, v)]] as const) expect.soft(band.y + band.height, `${when}：帯2が${name}を覆っている`).toBeLessThanOrEqual((await boxOf(l, name)).y + 1)
}

/** 受入条件1：ページも本体（main）も縦に送れない。横にもはみ出さない。 */
async function expectOnlyPaneScrolls(page: Page, when: string): Promise<void> {
  const m = await main(page).evaluate((el) => {
    el.scrollTop = 10_000
    window.scrollTo(0, 10_000)
    return { moved: el.scrollTop + window.scrollY, over: el.scrollHeight - el.clientHeight, wide: Math.max(el.scrollWidth - el.clientWidth, document.documentElement.scrollWidth - window.innerWidth) }
  })
  expect.soft(m.moved, `${when}：本体かページの全体が縦に送れる`).toBe(0)
  expect.soft(m.over, `${when}：本体の中身が、本体の高さを超えている（区画で送る器になっていない）`).toBeLessThanOrEqual(1)
  expect.soft(m.wide, `${when}：本体かページの全体が横に送れる`).toBeLessThanOrEqual(1)
}

type Pane = { found: boolean; moved: number; bottom: number; wide: number }
/** inside を含む、縦に送れるいちばん近い区画（本体 main より内側だけ）を、一番下（end）か一番上へ送る。 */
async function send(page: Page, inside: Locator, to: 'end' | 'top'): Promise<Pane> {
  const pane = await inside.evaluate((el, where) => {
    let n = el.parentElement
    while (n !== null && n.tagName !== 'MAIN' && !/(auto|scroll)/.test(getComputedStyle(n).overflowY)) n = n.parentElement
    if (n === null || n.tagName === 'MAIN') return { found: false, moved: 0, bottom: 0, wide: 0 }
    n.scrollTop = where === 'end' ? n.scrollHeight : 0
    return { found: true, moved: n.scrollTop, bottom: n.getBoundingClientRect().bottom, wide: n.scrollWidth - n.clientWidth }
  }, to)
  await layoutSettled(page)
  return pane
}

/** 欄に条件を4つとも入れて絞り込む（条件の文が最も長い形）。当てた条件の文を返す。 */
async function filterByAll(page: Page): Promise<string> {
  const form = main(page).getByRole('form', { name: '記録の絞り込み' })
  const [from, to] = [day(daysAgo(365)), day(new Date())]
  await form.getByLabel('職種').selectOption({ label: '医師' })
  await form.getByLabel('記録の種類').selectOption({ label: '医師の記録（SOAP）' })
  await form.getByLabel('診療の日（から）').fill(from)
  await form.getByLabel('診療の日（まで）').fill(to)
  await form.getByRole('checkbox', { name: '取消を表示' }).check()
  await button(form, '絞り込む').click()
  const text = `職種 医師、記録の種類 医師の記録（SOAP）、診療の日 ${from}〜${to}、取消を含む`
  await expect(applied(page, text)).toHaveCount(1)
  await expect(list(page)).toBeVisible()
  // 今と同じく、押したボタンにフォーカスが残る（画面の設計5節）
  await expect(button(form, '絞り込む')).toBeFocused()
  return text
}

/** 帯2が最も高くなる患者と、今日の受付。取消した栄養指導の記録・確定した栄養指導の記録・確定した長い医師の記録が1件ずつある。 */
async function prepare(browser: Parameters<typeof staffPage>[0]): Promise<{ page: Page; v: Visit; close: () => Promise<void> }> {
  const clerk = await staffPage(browser, 'dev-clerk')
  const v = await prepareVisit(clerk.page, '試験　長い名前の太郎左衛門之助輔', BIRTH, `カクウ　${pick(5)}ナガイナマエノタロウザエモンノスケ`)
  await prepareVisit(clerk.page, v.name, '1961-07-02', v.kana)
  for (const [i, name] of ['試験　一郎', '試験　二郎', '試験　三郎'].entries()) {
    const other = await prepareVisit(clerk.page, name, `1960-01-0${i + 1}`, `カクウ　${pick(6)}`)
    await apiOk(clerk.page, 'POST', `/api/patients/${v.patientId}/identity-links`, { otherPatientId: other.patientId, reason: '架空の理由：同じ保険証の番号で別の番号に受付がある' })
  }
  await clerk.close()
  const doctor = await staffPage(browser, 'dev-doctor')
  await startExamination(doctor.page, v)
  await addAllergy(doctor.page, v)
  const dietitian = await staffPage(browser, 'dev-dietitian')
  const cancelled = await finalizedRecord(dietitian.page, v, null, long('取消した栄養指導'))
  await apiOk(dietitian.page, 'POST', `/api/nutrition-records/${cancelled.recordId}/void`, { requestId: crypto.randomUUID(), ...own(v), versionId: cancelled.versionId, reason: LONG_REASON })
  await finalizedRecord(dietitian.page, v, null, long('栄養指導'))
  await dietitian.close()
  await physicianRecord(doctor.page, v, long('診察'))
  return { page: doctor.page, v, close: doctor.close }
}
async function openHistory(page: Page, v: Visit): Promise<void> {
  await openPatient(page, v)
  await button(nav(page), /^過去の記録/).click()
  await expect(heading(page, v)).toBeVisible()
  await expect(list(page)).toBeVisible()
  await layoutSettled(page)
}

// ---------------------------------------------------------------------------

test('#1415 受入条件1・11・V-01（過去の記録。医師。帯2が最も高くなる患者）：1366×660・1366×768・1920×1080 で、長い記録（S・O 各25行）の一覧を最後まで送っても、帯1・帯2・列の現在の項目・見出し（氏名・患者IDの全部）・今の条件の行（条件なしと、条件を4つとも入れた最も長い文）が全部見え、本体は送られない。1366×660 の一覧の始まりは、本体の上から243pxより下がらない', async ({ browser, page }) => {
  await sameDay(page, 240_000)
  const { page: m, v, close } = await prepare(browser)
  const form = main(m).getByRole('form', { name: '記録の絞り込み' })

  for (const size of SIZES) {
    await test.step(nameOf(size), async () => {
      await resizeAndSettle(m, size)
      await openHistory(m, v)
      for (const all of [false, true]) {
        const when = `${nameOf(size)} ${all ? '条件4つ' : '条件なし'}`
        const condition = all ? await filterByAll(m) : NONE
        await layoutSettled(m)
        const always = await alwaysSeen(m, v, condition)
        // 条件4つは、取消した栄養指導の記録を含まない（医師の記録だけ）
        await expect(list(m).getByRole('article').filter({ hasText: /最後の計画/ })).toHaveCount(all ? 1 : 2)
        await expectSeen(at(`${when} 送る前`, always))
        await expectBandClear(m, v, when)
        await expectOnlyPaneScrolls(m, when)
        const places = async () => [(await boxOf(heading(m, v), '見出し')).y, (await boxOf(applied(m, condition), '今の条件の行')).y]
        const before = await places()
        if (size === low && !all) {
          const start = (await boxOf(list(m), '一覧')).y - (await boxOf(main(m), '本体')).y
          expect.soft(start, `${when}：一覧の始まり（本体の上から）が、載せ替えの前より下がった`).toBeLessThanOrEqual(LIST_START_BEFORE)
        }

        const last = list(m).getByText(/の最後の計画$/).last()
        const pane = await send(m, last, 'end')
        expect(pane.found, `${when}：本体の中に、縦に送れる区画がない`).toBe(true)
        expect(pane.wide, `${when}：区画が横に送れる`).toBeLessThanOrEqual(1)
        // 1920×1080 では、条件4つ（記録1件）が送らずに入りうる
        if (size !== SIZES[2] || !all) {
          expect(pane.moved, `${when}：場面：一覧が短く、送れていない`).toBeGreaterThan(0)
          expect(await hiddenBecause(list(m).getByText(/の訴えの1行目/).first()), `${when}：場面：最初の記録の訴えが見えたままで、一覧を送れていない`).not.toBeNull()
        }
        await expectSeen(at(`${when} 最後まで送った後`, [...always, ['最後の記録の最後の行', last]]))
        for (const [i, y] of (await places()).entries()) expect.soft(Math.abs(y - before[i]!), `${when}：送ると${i === 0 ? '見出し' : '今の条件の行'}が動いた`).toBeLessThanOrEqual(1)
        const body = await boxOf(main(m), '本体')
        expect.soft(body.y + body.height - pane.bottom, `${when}：区画の下に使っていない高さが残っている`).toBeLessThanOrEqual(24)
        expect.soft(pane.bottom, `${when}：区画が本体の下へはみ出している`).toBeLessThanOrEqual(body.y + body.height + 1)

        // 絞り込みの欄は一覧の先頭にあり、上へ戻せば押せる（欄まで見えなくならない）
        await send(m, last, 'top')
        await expectSeen(at(`${when} 上へ戻した後`, [...always, ['［絞り込む］', button(form, '絞り込む')], ['［絞り込みをやめる］', button(form, '絞り込みをやめる')]]))
      }
    })
  }
  await close()
})

test('#1415 受入条件12・UI-4-1（確定・取消・引用の札だけ。3つの大きさ）：状態の札が種類の文字と離れて出て、取消の理由が500字でも札も行も横にはみ出さない。引用の件数と「出所の確かめが要る引用あり」の札のすき間は刻み2。下書き・訂正あり・処方などの札は画面の試験で確かめる', async ({ browser, page }) => {
  await sameDay(page, 180_000)
  const { page: m, v, close } = await prepare(browser)
  // 引用は件数だけを、本物の応答の医師の記録に足す
  await m.route(new RegExp(`/api/record-history/${v.patientId}(\\?|$)`), async (route) => {
    const response = await route.fetch()
    const body = (await response.json()) as Json & { records: Json[] }
    await route.fulfill({ response, json: { ...body, records: body.records.map((r) => (r.recordType === 'physician_soap' ? { ...r, quotationCount: 2, quotationSourceChanged: true } : r)) } })
  })
  await openHistory(m, v)
  await main(m).getByRole('checkbox', { name: '取消を表示' }).check()
  await button(main(m), '絞り込む').click()
  await expect(applied(m, '取消を含む')).toBeVisible()
  const rows = [
    ['確定した医師の記録', cardOf(m, '診察の最後の計画'), '医師の記録（SOAP）', 'confirmed', /^確定/],
    ['取消した栄養指導の記録', cardOf(m, LONG_REASON), '栄養指導の記録', 'voided', /^取消/],
  ] as const

  for (const size of SIZES) {
    await test.step(nameOf(size), async () => {
      await resizeAndSettle(m, size)
      for (const [name, card, kind, state, text] of rows) {
        const when = `${nameOf(size)} ${name}`
        await expect(card, when).toHaveCount(1)
        const label = card.locator(`[data-state="${state}"]`).first()
        await expect(label, `${when}：状態の札がない`).toHaveText(text)
        await label.evaluate((el) => el.scrollIntoView({ block: 'center' }))
        await layoutSettled(m)
        await expectSeen([[`${when}の状態の札`, label]])
        // 同じ行にあれば右へ、折り返したなら下の行へ離れている
        const gap = await label.evaluate((el, words) => {
          const walker = document.createTreeWalker(el.closest('article')!, NodeFilter.SHOW_TEXT)
          for (let n = walker.nextNode(); n !== null; n = walker.nextNode()) {
            const from = n.textContent!.indexOf(words)
            if (from < 0) continue
            const range = document.createRange()
            range.setStart(n, from)
            range.setEnd(n, from + words.length)
            const a = range.getBoundingClientRect()
            const b = el.getBoundingClientRect()
            return b.top >= a.bottom - 1 ? 'next-line' : b.left - a.right
          }
          return null
        }, kind)
        expect(gap, `${when}：種類の文字「${kind}」がない`).not.toBeNull()
        if (gap !== 'next-line') expect.soft(gap, `${when}：種類の文字と状態の札のすき間（px）`).toBeGreaterThanOrEqual(4)
        const over = await card.evaluate((el) => {
          const right = el.getBoundingClientRect().right
          return Math.max(el.scrollWidth - el.clientWidth, ...Array.from(el.querySelectorAll('*'), (x) => x.getBoundingClientRect().right - right))
        })
        expect.soft(over, `${when}：行の中身が、記録の枠の右へはみ出している`).toBeLessThanOrEqual(1)
      }
      const card = rows[0][1]
      const mark = card.getByText('出所の確かめが要る引用あり', { exact: true })
      await mark.evaluate((el) => el.scrollIntoView({ block: 'center' }))
      const space = await mark.evaluate((el) => {
        const probe = document.createElement('span')
        probe.style.cssText = 'display:inline-block;width:var(--zero-space-2)'
        el.append(probe)
        const step = probe.getBoundingClientRect().width
        probe.remove()
        const walker = document.createTreeWalker(el.closest('article')!, NodeFilter.SHOW_TEXT)
        const range = document.createRange()
        let all = ''
        const places: [Node, number][] = []
        for (let n = walker.nextNode(); n !== null; n = walker.nextNode()) for (let i = 0; i < n.textContent!.length; i++) {
          all += n.textContent![i]
          places.push([n, i])
        }
        const found = /引用 2件/.exec(all)
        if (found === null) return null
        range.setStart(...places[found.index]!)
        const [node, offset] = places[found.index + found[0].length - 1]!
        range.setEnd(node, offset + 1)
        return { step, gap: el.getBoundingClientRect().left - range.getBoundingClientRect().right }
      })
      expect(space, `${nameOf(size)}：「引用 2件」がない`).not.toBeNull()
      expect(space!.step).toBeGreaterThan(0)
      expect.soft(Math.abs(space!.gap - space!.step), `${nameOf(size)}：引用の件数と札のすき間 ${space!.gap}px が、刻み2（${space!.step}px）でない`).toBeLessThanOrEqual(1)
    })
  }
  await close()
})

test('#1415 受入条件13・UI-4-7（記録の版の印刷の遅れた知らせだけ）：一覧を下へ送った所で遅れて届いた知らせが、見出し・今の条件の行と一緒に全部見え、さらに一番下まで送っても残る。押したボタンのフォーカスを奪わず、ボタンも隠れない（帯2が最も高くなる患者。3つの大きさ）', async ({ browser, page }) => {
  await sameDay(page, 180_000)
  const { page: m, v, close } = await prepare(browser)
  await m.evaluate(() => {
    window.print = () => undefined
  })
  for (const size of SIZES) {
    await test.step(nameOf(size), async () => {
      await resizeAndSettle(m, size)
      await openHistory(m, v)
      const card = cardOf(m, '診察の最後の計画')
      await card.getByRole('button', { name: '版を開く' }).click()
      await m.getByRole('region', { name: /^版の一覧/ }).getByRole('button', { name: 'この版を開く' }).click()
      const entry = button(main(m), 'この版を印刷する')
      await entry.click()
      const dialog = m.getByRole('dialog').filter({ has: button(m, '印刷する') })
      await dialog.getByRole('radio', { name: /^紹介・情報提供/ }).check()
      let release: () => void = () => undefined
      const gate = new Promise<void>((resolve) => (release = resolve))
      await m.route(/\/prints$/, async (route) => {
        const response = await route.fetch()
        await gate
        await route.fulfill({ response })
      })
      const late = m.waitForResponse((r) => r.url().endsWith('/prints'))
      await button(dialog, '印刷する').click()
      await button(dialog, '閉じる').click()
      await expect(m.getByRole('dialog')).toHaveCount(0)
      await expect(entry).toBeFocused()
      expect(await hiddenBecause(list(m).getByText(/の訴えの1行目/).first()), `${nameOf(size)}：場面：面を下へ送っていない`).not.toBeNull()

      release()
      await late
      const notice = main(m).getByText(/印刷の窓を閉じたため、記録の版の印刷の結果を画面に出しませんでした。/)
      await expect(notice).toBeVisible()
      await layoutSettled(m)
      const always: Items = [...(await alwaysSeen(m, v, NONE)), ['遅れた知らせ', notice], ['［この知らせを閉じる］', button(main(m), 'この知らせを閉じる')]]
      await expectSeen(at(`${nameOf(size)} 知らせが届いた後`, [...always, ['［この版を印刷する］', entry]]))
      await expect(entry, `${nameOf(size)}：知らせがフォーカスを奪った`).toBeFocused()
      await expectOnlyPaneScrolls(m, `${nameOf(size)} 知らせが出ている間`)
      const last = list(m).getByText(/の最後の計画$/).last()
      expect((await send(m, last, 'end')).found, `${nameOf(size)}：本体の中に、縦に送れる区画がない`).toBe(true)
      await expectSeen(at(`${nameOf(size)} 一番下まで送った後`, always))
      await button(main(m), 'この知らせを閉じる').click()
      await expect(notice).toHaveCount(0)
      await m.unroute(/\/prints$/)
    })
  }
  await close()
})
