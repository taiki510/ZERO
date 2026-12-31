// 検査結果への対応の画面（患者を開いた側。#1026）の通し試験のうち、PR #1090 のレビューの必須の指摘を直した分。実装者が書いた（受入テストは lab-followups-patient.e2e.ts）。
// 配置・フォーカス・時計のずれは jsdom では分からないので、本物のブラウザと手元で起動したアプリで確かめる。
//   臨床安全 S1・画面 U3：対応の指示のメモが長くても、検査の値と取り込めていない訂正の囲みが、スクロールで全部読める。
//   画面 U1：確認し直す窓を開いた直後に、「この報告への対応」があることと、患者に伝えた件数が見える。
//   コード M1・動作確認 M1：端末の時計がサーバーより進んでいても、「いま説明した」を記録できる。
//   画面 U4・動作確認 M3：診察中の受付でも、［受診時に説明したと記録する］が見える（開いた直後、または［採取 …］を1回押した後）。
//   画面 U2：連絡の試み・［見たと記録する］が失敗しても、フォーカスがページの外（body）に落ちず、続けて Enter で送り直せる。
//   画面 U5：連絡の試みを記録した後の読み直しが、次に押した［見たと記録する］の送信中に終わっても、フォーカスが前のボタンへ移らない（順番は試験が決める）。
// 患者・受付・報告・訂正・指示は、どれも API で作った実データ（応答は差し替えない）。架空の患者・架空の検査会社・架空の検査だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e lab-followups-reading
import type { Locator, Page } from '@playwright/test'
import { snap } from './support/album.ts'
import { waitBeforeDayChange } from './support/caseClock.ts'
import { apiHeaders, loginByScreen } from './support/devApp.ts'
import { expect, test } from './support/test.ts'

type Json = Record<string, unknown>
type Person = { patientId: string; number: string; versionId: string }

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
const memo500 = '食事の内容と運動の様子を聞き取り、次の受診の時期を相談する。'.repeat(20).slice(0, 500)
const memo51 = '食事の内容と運動の様子を聞き取り、次の受診の時期を相談する。'.repeat(2).slice(0, 51)

const nav = (page: Page) => page.getByRole('navigation', { name: '業務の行き先' })
const rowBand = (page: Page) => page.getByRole('region', { name: '選んだ行の操作' })
const main = (page: Page) => page.getByRole('main')
const slash = (iso: string) => iso.replaceAll('-', '/')
const report = (page: Page, collectedOn: string) => page.getByRole('article', { name: `検査結果 採取 ${slash(collectedOn)}` })
const dayBefore = (days: number) => new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Tokyo' }).format(new Date(Date.now() - days * 24 * 3600_000))
const pick = (from: string, n: number) => Array.from({ length: n }, () => from[Math.floor(Math.random() * from.length)]).join('')

async function api(page: Page, method: string, path: string, body?: unknown): Promise<{ status: number; json: Json }> {
  const response = await page.request.fetch(path, { method, headers: { ...(await apiHeaders(page)), 'Content-Type': 'application/json' }, data: body === undefined ? undefined : JSON.stringify(body) })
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

const NAME = '架空田 秋彦'
const BIRTH = '1959-05-21'

/** 流している途中で日付をまたぐと受付が「本日」でなくなる。case01.e2e.ts と同じ形でよける。 */
async function start(page: Page): Promise<void> {
  const dateHeader = (await page.request.get('/')).headers()['date']
  const wait = waitBeforeDayChange(new Date(String(dateHeader)))
  test.setTimeout(420_000 + wait)
  if (wait > 0) await page.waitForTimeout(wait)
  await page.goto('/')
}

/** 管理者と医事職員の準備：検査会社と、今日の受付のある患者1人。医事職員のログインのまま返す。 */
async function prepare(page: Page, name = NAME, given = 'アキヒコ'): Promise<{ source: string; p: Person; reviewer: string; kana: string }> {
  await start(page)
  await loginByScreen(page, 'dev-admin')
  const source = `G${pick('ABCDEFGHJKLMNPQRSTUVWXYZ23456789', 6)}`
  await apiOk(page, 'POST', '/api/admin/lab-result-sources', { code: source, name: `架空検査センター ${source}`, format: 'zero-fictional-v1', active: true })
  await logout(page)
  await loginByScreen(page, 'dev-clerk')
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const reviewer = options.physicians.find((x) => x.displayName === '架空 医師')!.staffId
  const kana = `カクウ${pick('アイウエオカキクケコサシスセソタチツテト', 4)} ${given}`
  const made = await apiOk(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), name, nameKana: kana, birthDate: BIRTH, sex: 'male', postalCode: null, address: null, phone: null })
  const patientId = String(made.patientId)
  await apiOk(page, 'POST', '/api/encounters', { requestId: crypto.randomUUID(), patientId, departmentId: options.departments.find((x) => x.name === '内科')!.id, attendingPhysician: reviewer, visitKind: 'first', identityLinkAcknowledged: false })
  const read = await apiOk(page, 'GET', `/api/patients/${patientId}`)
  return { source, kana, reviewer, p: { patientId, number: String(made.patientNumber).padStart(7, '0'), versionId: String((read.demographicsVersion as Json).versionId) } }
}

/** 架空の検査会社のファイルを取り込む。同じ受付番号でもう一度送ると訂正になる（birthDate を変えると、患者の情報が違う訂正として拒まれる）。 */
async function send(page: Page, source: string, accession: string, kana: string, collectedOn: string, over: { hba1c?: string; birthDate?: string; name?: string } = {}): Promise<number> {
  const file = [
    `H,ZLR,1,${source},B-${crypto.randomUUID().slice(0, 8)},${collectedOn}T09:00:00+09:00`,
    ...ITEMS.map(([code, name, value, unit, low, high, flag]) =>
      ['R', accession, '', '', over.name ?? NAME, kana, over.birthDate ?? BIRTH, 'M', collectedOn, collectedOn, code, name, 'N', code === 'HBA1C' ? (over.hba1c ?? value) : value, unit, low, high, '', flag].join(','),
    ),
    `T,${ITEMS.length}`,
    '',
  ].join('\n')
  const imported = await page.request.fetch('/api/lab-result-imports', {
    method: 'POST',
    headers: await apiHeaders(page),
    multipart: { requestId: crypto.randomUUID(), file: { name: `${accession}.csv`, mimeType: 'text/csv', buffer: Buffer.from(file, 'utf8') } },
  })
  return imported.status()
}

async function importAndLink(page: Page, source: string, accession: string, kana: string, collectedOn: string, p: Person, reviewer: string, name = NAME): Promise<string> {
  expect(await send(page, source, accession, kana, collectedOn, { name }), '架空の検査結果の取り込み').toBeLessThan(400)
  const items = (await apiOk(page, 'GET', '/api/lab-reports/unmatched?limit=500')).items as { reportId: string; accessionNo: string }[]
  const reportId = items.find((x) => x.accessionNo === accession)?.reportId
  expect(reportId, `取り込んだ報告 ${accession} が結び付け待ちにない`).toBeDefined()
  await apiOk(page, 'POST', `/api/lab-reports/${reportId}/links`, { requestId: crypto.randomUUID(), patientId: p.patientId, expectedDemographicsVersionId: p.versionId, expectedLinkNo: 1, labOrderId: null, reviewerStaffId: reviewer, reason: null })
  return String(reportId)
}

/** 医師として：確認済みにし、種類ごとに1件ずつ、同じメモで指示する。指示の ID を返す。 */
async function reviewAndInstruct(page: Page, reportId: string, p: Person, codes: readonly string[], memo: string): Promise<string[]> {
  const resultIds = ((await apiOk(page, 'GET', `/api/lab-reports/${reportId}`)).items as { resultId: string }[]).map((x) => x.resultId)
  const review = await apiOk(page, 'POST', `/api/lab-reports/${reportId}/reviews`, { requestId: crypto.randomUUID(), patientId: p.patientId, linkNo: 1, resultIds })
  const kinds = (await apiOk(page, 'GET', '/api/lab-followup-kinds')).items as { kindId: string; code: string }[]
  const ids: string[] = []
  for (const code of codes) {
    const made = await apiOk(page, 'POST', `/api/lab-reports/${reportId}/follow-ups`, { requestId: crypto.randomUUID(), patientId: p.patientId, linkNo: 1, reviewId: review.reviewId, resultIds, kindId: kinds.find((k) => k.code === code)!.kindId, memo, encounterId: null, completeAtVisit: false, occurredAt: null, note: null })
    ids.push(String(made.followUpId))
  }
  return ids
}

async function openLabTab(page: Page, p: Person): Promise<void> {
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  await page.getByRole('row').filter({ hasText: p.number }).click()
  await rowBand(page).getByRole('button', { name: '診察画面を開く' }).click()
  await expect(page.getByRole('heading', { name: new RegExp(`診察\\s*対象：患者ID ${p.number}`) })).toBeVisible()
  // 押すと、先に読んであった内容が一瞬出てから読み直しに替わる。消えた瞬間に測って落ちないよう、押した後の表の読みに続く報告の読みの応答を待つ
  // （受入テスト lab-followups-patient.e2e.ts の openLabTab と同じ。PR #1090 の動作確認 M2）
  const tab = page.getByRole('tab', { name: /^検査結果/ })
  await expect(tab).toHaveText(/未確認 \d+/)
  let reread = false
  const asked = page.waitForRequest((r) => {
    const path = new URL(r.url()).pathname
    if (path === `/api/patients/${p.patientId}/lab-results`) reread = true
    return reread && r.method() === 'GET' && /^\/api\/lab-reports\/[^/]+$/.test(path)
  })
  await tab.click()
  const response = await (await asked).response()
  expect(response?.status(), '読み直した報告の応答').toBe(200)
  await expect(page.getByRole('article', { name: /^検査結果 採取/ })).toBeVisible()
}

/**
 * 報告を含むスクロールの区画を上から下まで 10px ずつ送り、値の行と取り込めていない訂正の囲みのうち、文字の1行ずつがどこかで見えなかったものの名前を返す。
 * 見えた＝その行の左・真ん中・右の点を指すと、その要素自身が当たる（留めた見出しに覆われていない・区画の外に切れていない）。
 */
async function neverSeen(article: Locator): Promise<{ missing: string[]; items: number; scrolled: boolean }> {
  return article.evaluate((root) => {
    let box: Element | null = root.parentElement
    while (box !== null && !(/auto|scroll/.test(getComputedStyle(box).overflowY) && box.scrollHeight > box.clientHeight + 1)) box = box.parentElement
    const scroller = box ?? document.scrollingElement!
    const items = Array.from(root.querySelectorAll('li'))
    const boxed = Array.from(root.querySelectorAll('strong')).find((s) => s.textContent?.startsWith('取り込めていない訂正：') === true)?.parentElement
    const targets: { name: string; el: Element; lines: Set<number>; count: number }[] = [
      ...items.map((el) => ({ name: el.textContent ?? '', el, lines: new Set<number>(), count: 0 })),
      ...(boxed == null ? [] : [{ name: '取り込めていない訂正の囲み', el: boxed, lines: new Set<number>(), count: 0 }]),
    ]
    const max = scroller.scrollHeight - scroller.clientHeight
    for (let top = 0; ; top += 10) {
      scroller.scrollTop = Math.min(top, max)
      for (const t of targets) {
        const range = document.createRange()
        range.selectNodeContents(t.el)
        const rects = Array.from(range.getClientRects()).filter((r) => r.width > 2 && r.height > 2)
        t.count = rects.length
        rects.forEach((r, i) => {
          const seen = [r.left + 1, r.left + r.width / 2, r.right - 1].every((x) =>
            [r.top + 1, r.bottom - 1].every((y) => {
              const hit = document.elementFromPoint(x, y)
              return hit !== null && t.el.contains(hit)
            }),
          )
          if (seen) t.lines.add(i)
        })
      }
      if (top >= max) break
    }
    scroller.scrollTop = 0
    return { missing: targets.filter((t) => t.count === 0 || t.lines.size < t.count).map((t) => t.name), items: items.length, scrolled: max > 0 }
  })
}

/** 要素の文字の全体が、スクロールせずに見えている（切れていない・覆われていない）。 */
async function expectWhole(l: Locator, label: string): Promise<void> {
  await expect(l, `${label} が1つに決まらない`).toHaveCount(1)
  const whole = await l.evaluate((el) => {
    const range = document.createRange()
    range.selectNodeContents(el)
    const rects = Array.from(range.getClientRects()).filter((r) => r.width > 2 && r.height > 2)
    return (
      rects.length > 0 &&
      rects.every((r) =>
        [r.left + 1, r.left + r.width / 2, r.right - 1].every((x) =>
          [r.top + 1, r.bottom - 1].every((y) => {
            const hit = document.elementFromPoint(x, y)
            return hit !== null && (el.contains(hit) || hit.contains(el))
          }),
        ),
      )
    )
  })
  expect(whole, `${label} がスクロールせずに全部見えない`).toBe(true)
}

test('HZ-573・HZ-579（PR #1090 の臨床安全 S1・画面 U1・U3・コード M1）：医師・1366×768 と 1366×660・8項目の報告で、メモ500字の指示3件と取り込めていない訂正があっても全項目の値と囲みがスクロールで読める（診察画面と検査結果の画面）。確認し直す窓を開いた直後に、対応の件数と患者に伝えた件数が見える。端末の時計が90秒進んでいても「いま説明した」を記録できる', async ({ page }) => {
  const { source, p, reviewer, kana } = await prepare(page)
  const [long, short, corrected, fresh] = [dayBefore(1), dayBefore(8), dayBefore(15), dayBefore(22)] as [string, string, string, string]
  const ids: string[] = []
  for (const [i, day] of [long, short, corrected, fresh].entries()) ids.push(await importAndLink(page, source, `${source}-${i + 1}`, kana, day, p, reviewer))
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  await reviewAndInstruct(page, ids[0]!, p, ['explain_at_visit', 'phone', 'visit_guidance'], memo500)
  await reviewAndInstruct(page, ids[1]!, p, ['phone', 'visit_guidance'], memo51)
  const [told] = await reviewAndInstruct(page, ids[2]!, p, ['phone'], '架空の相談')
  await apiOk(page, 'POST', `/api/lab-followups/${told}/actions`, { requestId: crypto.randomUUID(), patientId: p.patientId, entryKind: 'attempt', occurredAt: new Date().toISOString(), method: 'phone', result: 'reached', note: null, encounterId: null, retractsActionId: null })
  await logout(page)
  // 検査会社の訂正：1つ目は患者の情報が違うので拒まれ、報告に「取り込めていない訂正」が付く。3つ目は HbA1c が変わり、未確認に戻る
  await loginByScreen(page, 'dev-clerk')
  expect(await send(page, source, `${source}-1`, kana, long, { birthDate: '1959-05-22' }), '患者の情報が違う訂正が拒まれていない').toBeGreaterThanOrEqual(400)
  expect(await send(page, source, `${source}-3`, kana, corrected, { hba1c: '8.80' }), '架空の訂正の取り込み').toBeLessThan(400)
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  const checkReadable = async (at: string, day: string) => {
    await expect(report(page, day).getByRole('listitem')).toHaveCount(ITEMS.length)
    const seen = await neverSeen(report(page, day))
    expect(seen, `${at}：スクロールしても読めないものがある`).toEqual({ missing: [], items: ITEMS.length, scrolled: true })
  }
  for (const size of SIZES) {
    const at = `${size.width}×${size.height}`
    await page.setViewportSize(size)
    await openLabTab(page, p)
    const list = page.getByRole('list', { name: '報告の並び' })
    for (const [day, what] of [[long, 'メモ500字の指示3件・取り込めていない訂正'], [short, 'メモ51字の指示2件']] as const) {
      await list.getByRole('button', { name: new RegExp(slash(day)) }).click()
      await checkReadable(`${at} 診察画面 ${what}`, day)
    }
    await expect(report(page, short)).toContainText(memo51)

    // 確認し直す窓：開いた直後（スクロールする前）
    await list.getByRole('button', { name: new RegExp(slash(corrected)) }).click()
    await report(page, corrected).getByRole('button', { name: '確認済みにする' }).click()
    const again = page.getByRole('dialog', { name: '検査結果を確認済みにする' })
    await expectWhole(again.getByText('この報告への対応：1件（患者に伝えた 1件）。値の表の下にあります。'), `${at} 確認し直す窓の対応の1行`)
    await expectWhole(again.getByRole('button', { name: '確認済みにする', exact: true }), `${at} 確認し直す窓の［確認済みにする］`)
    await expectWhole(again.getByRole('button', { name: 'やめる', exact: true }), `${at} 確認し直す窓の［やめる］`)
    await snap(page, `reconfirm-${size.height}`)
    await again.getByRole('button', { name: 'やめる', exact: true }).click()

    // 検査結果の画面（LR）
    await nav(page).getByRole('button', { name: '検査結果', exact: true }).click()
    for (const [day, what] of [[long, 'メモ500字の指示3件・取り込めていない訂正'], [short, 'メモ51字の指示2件']] as const) {
      await page.getByRole('table', { name: '検査結果の時系列' }).getByRole('button', { name: slash(day) }).click()
      await checkReadable(`${at} 検査結果の画面 ${what}`, day)
    }
  }

  // 端末の時計を90秒進めて、確認の続きの段で「いま説明した」を送る
  await page.clock.setSystemTime(new Date(Date.now() + 90_000))
  await openLabTab(page, p)
  await page.getByRole('list', { name: '報告の並び' }).getByRole('button', { name: new RegExp(slash(fresh)) }).click()
  await report(page, fresh).getByRole('button', { name: '確認済みにする' }).click()
  await page.getByRole('dialog').getByRole('button', { name: '確認済みにする', exact: true }).click()
  const next = page.getByRole('dialog', { name: '検査結果を確認済みにしました' })
  await next.getByRole('combobox', { name: /対応の種類/ }).selectOption({ label: '受診時に説明' })
  await next.getByRole('checkbox', { name: /いま説明した/ }).check()
  await next.getByRole('button', { name: '説明したと記録する', exact: true }).click()
  await expect(next).toHaveCount(0)
  await expect(report(page, fresh)).toContainText(/受診時に説明.*対応済み/)
  // 記録した後のフォーカスは対応の欄で、上に留まる見出しの中の知らせも見える
  await expect(report(page, fresh).locator(':focus')).toContainText('対応済み')
  await expectWhole(page.getByText(/説明したと記録しました（\d\d:\d\d）。/), '説明したと記録した知らせ')
  await snap(page, 'explained')
  const saved = ((await apiOk(page, 'GET', `/api/patients/${p.patientId}/lab-followups`)).reports as { reportId: string; followUps: { state: string; completion: { occurredAt: string } | null }[] }[]).find((r) => r.reportId === ids[3])!.followUps
  expect(saved.map((f) => f.state)).toEqual(['completed'])
  expect(Date.parse(saved[0]!.completion!.occurredAt), '説明した日時が、進んだ端末の時計になっている').toBeLessThanOrEqual(Date.now() + 5_000)
})

/** 試験が open を呼ぶまで、応答を止めておく。 */
const gate = () => {
  let open!: () => void
  const opened = new Promise<void>((done) => {
    open = done
  })
  return { opened, open }
}

test('FS-7・UI-7-6（PR #1090 の画面 U2・U5）：看護師・キーボード。連絡の試みと［見たと記録する］が通信で切れても、日時で断られても、前の記録の後の読み直しが［見たと記録する］の送信中に終わっても、フォーカスは押したボタンに残り、続けて Enter で送り直せる', async ({ page }) => {
  const { source, p, reviewer, kana } = await prepare(page)
  const day = dayBefore(1)
  const reportId = await importAndLink(page, source, `${source}-1`, kana, day, p, reviewer)
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  const [id] = await reviewAndInstruct(page, reportId, p, ['phone'], '架空の相談')
  await logout(page)
  await loginByScreen(page, 'dev-clerk')
  expect(await send(page, source, `${source}-1`, kana, day, { birthDate: '1959-05-22' })).toBeGreaterThanOrEqual(400)
  await logout(page)

  await loginByScreen(page, 'dev-nurse')
  await nav(page).getByRole('button', { name: /^対応待ち/ }).click()
  await page.getByRole('row').filter({ hasText: p.number }).click()
  await rowBand(page).getByRole('button', { name: '患者を開いて対応する' }).click()
  const m = main(page)
  const attempt = m.getByRole('button', { name: '連絡の試みを記録する' })
  await expect(attempt).toBeVisible()
  const url = /\/api\/lab-followups\/[^/]+\/(actions|blocked-acks|blocked-correction-acks)$/
  const cut = () => page.route(url, (route) => route.abort('connectionreset'))

  // 今より後の日時で断られる（400）
  await m.getByLabel('結果', { exact: true }).selectOption('not_reached')
  const at = m.getByLabel('連絡した日', { exact: true })
  const now = await at.inputValue()
  // 欄に入っている日本時間の今日から、次の年の 1月1日を作る。試験を動かす機械の時間帯の年を使うと、日本時間の 1月1日 0〜9時に今年と同じになる（#1583）。
  // 1月1日なので、2月29日に流しても実在する日になる
  const separator = now.slice(4, 5)
  await at.fill([String(Number(now.slice(0, 4)) + 1), '01', '01'].join(separator))
  await attempt.press('Enter')
  await expect(m.getByText(/今より後になっています/)).toBeVisible()
  await expect(attempt).toBeFocused()

  // 通信が切れる → 続けて Enter で送り直して記録できる
  await at.fill(now)
  await cut()
  await attempt.press('Enter')
  await expect(m.getByText(/記録できたか分かりません/)).toBeVisible()
  await expect(attempt).toBeFocused()
  await page.unroute(url)
  // 記録の後の読み直しを止めておく（U5）
  const detailUrl = new RegExp(`/api/patients/${p.patientId}/lab-followups/${id}(\\?.*)?$`)
  const reread = gate()
  await page.route(detailUrl, async (route) => {
    await reread.opened
    await route.continue()
  })
  await page.keyboard.press('Enter')
  await expect(m.getByText(/^記録しました（\d\d:\d\d）。/)).toBeVisible()
  await expect(attempt).toBeFocused()

  // 取り込めていない訂正の［見たと記録する］：送信中に、前の記録の読み直しが終わる → その後に通信が切れる
  const seen = m.getByRole('button', { name: '見たと記録する', exact: true })
  const answer = gate()
  await page.route(url, async (route) => {
    await answer.opened
    await route.abort('connectionreset')
  })
  await seen.press('Enter')
  await expect(m.getByRole('button', { name: '記録しています…' })).toBeDisabled()
  await expect(m.getByText('対応の記録はありません。')).toBeVisible()
  reread.open()
  await expect(m.getByText('対応の記録はありません。')).toHaveCount(0)
  await expect(attempt, '送信中に、前に押したボタンへフォーカスを移した').not.toBeFocused()
  answer.open()
  await expect(m.getByText(/記録できたか分かりません/)).toBeVisible()
  await expect(seen).toBeFocused()
  await page.unroute(url)
  await page.keyboard.press('Enter')
  await expect(m.getByText(/見たと記録しました（\d\d:\d\d）/)).toBeVisible()
  await expect(seen).toHaveCount(0)
  await expect(m.getByRole('button', { name: '対応待ちの一覧に戻る' })).toBeFocused()

  const detail = await apiOk(page, 'GET', `/api/patients/${p.patientId}/lab-followups/${id}`)
  expect(detail.attemptCount, '連絡の試みは1件だけ残る').toBe(1)
})

test('#777・VD-5-16（PR #1525 の画面 U1）：看護師・1366×660・768・1920×1080。連絡の試みの日付と時刻に誤りの文が出ても出なくても、「方法」「結果」「メモ」と［連絡の試みを記録する］［対応済みにする］が動かず、「方法」の右端は「メモ」にそろう', async ({ page }) => {
  const { source, p, reviewer, kana } = await prepare(page)
  const reportId = await importAndLink(page, source, `${source}-1`, kana, dayBefore(1), p, reviewer)
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  await reviewAndInstruct(page, reportId, p, ['phone'], '架空の相談')
  await logout(page)
  await loginByScreen(page, 'dev-nurse')
  await nav(page).getByRole('button', { name: /^対応待ち/ }).click()
  await page.getByRole('row').filter({ hasText: p.number }).click()
  await rowBand(page).getByRole('button', { name: '患者を開いて対応する' }).click()
  const m = main(page)
  const date = m.getByLabel('連絡した日', { exact: true })
  const time = m.getByLabel('時刻', { exact: true })
  const targets = [
    ['方法', m.getByLabel('方法', { exact: true })],
    ['結果', m.getByLabel('結果', { exact: true })],
    ['メモ', m.getByLabel('メモ', { exact: true })],
    ['［連絡の試みを記録する］', m.getByRole('button', { name: '連絡の試みを記録する' })],
    ['［対応済みにする］', m.getByRole('button', { name: '対応済みにする', exact: true })],
  ] as const
  await expect(targets[3][1]).toBeVisible()
  const day = await date.inputValue()
  const now = await time.inputValue()
  const boxes = async () => Promise.all(targets.map(async ([name, l]) => ({ name, box: (await l.boundingBox())! })))
  for (const size of [...SIZES, { width: 1920, height: 1080 }]) {
    await page.setViewportSize(size)
    await date.fill(day)
    await time.fill(now)
    await time.blur()
    const before = await boxes()
    const [method, , memo] = before
    expect(Math.abs(method.box.x + method.box.width - (memo.box.x + memo.box.width)), `${size.width}×${size.height}：「方法」の右端は「メモ」にそろう`).toBeLessThan(1)
    for (const [typedDate, typedTime, message] of [
      ['12/15', '955', '連絡した日は 2026/12/15、時刻は 09:55 の形で入れてください。'],
      [day, '955', '時刻は 24時間制の 09:55 の形で入れてください。'],
    ] as const) {
      await date.fill(typedDate)
      await time.fill(typedTime)
      await time.blur()
      await expect(m.getByText(message, { exact: true })).toBeVisible()
      expect(await boxes(), `${size.width}×${size.height}：「${message}」で押すものが動かない`).toEqual(before)
    }
  }
})

// 診察中の受付（V-12。PR #1090 の画面 U4・動作確認 M3）。下書きを保存する前は引用の案内が出て、氏名が長いと見出しの行が2行になり、受付済みの受付より対応の欄が下がる。
const consult = async (page: Page, p: Person) => {
  await openLabTab(page, p)
  await page.getByRole('button', { name: '診察を始める' }).first().click()
  await expect(page.getByRole('button', { name: '状態を戻す' })).toBeVisible()
}
const explainLine = (page: Page) => page.getByText(/受診時に説明する結果：\s*1件/).last()
const explainButton = (page: Page, day: string) => report(page, day).getByRole('button', { name: '受診時に説明したと記録する' })
const writeDraft = async (page: Page) => {
  await page.getByRole('textbox', { name: /^S（/ }).fill('架空の訴え')
  await expect(page.locator('.save-state')).toContainText('保存しました', { timeout: 15_000 })
}

test('V-12・K-13（診察中・氏名が短い・緊急の印のある報告1件だけ）：医師・1366×768 と 1366×660・下書きなしと下書きあり。検査結果のタブを開いた直後に、件数の行と［受診時に説明したと記録する］の全体が見える', async ({ page }) => {
  const { source, p, reviewer, kana } = await prepare(page)
  const day = dayBefore(1)
  const id = await importAndLink(page, source, `${source}-1`, kana, day, p, reviewer)
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  await reviewAndInstruct(page, id, p, ['explain_at_visit'], memo51)
  await consult(page, p)
  for (const draft of ['下書きなし', '下書きあり']) {
    if (draft === '下書きあり') await writeDraft(page)
    else await expect(page.getByText(/［O欄に引用］は、記録を書き始めて下書きを保存すると使えます。/).filter({ visible: true }), '引用の案内が出ていない（最も押し下げる状態でない）').toHaveCount(1)
    for (const size of SIZES) {
      const at = `${size.width}×${size.height} 診察中・${draft}`
      await page.setViewportSize(size)
      await openLabTab(page, p)
      await expect(report(page, day).getByRole('listitem')).toHaveCount(ITEMS.length)
      await expectWhole(explainLine(page), `${at} 件数の行`)
      await expectWhole(explainButton(page, day), `${at} ［受診時に説明したと記録する］`)
      if (draft === '下書きなし' && size.height === 768) await snap(page, 'consult')
    }
  }
})

test('V-12・K-13（診察中・氏名が長い・報告5件（未確認4件）・メモ500字の指示3件・取り込めていない訂正の囲みだけ）：医師・1366×768 と 1366×660・下書きなしと下書きあり。件数の行が見え、［採取 …］を1回押すと、別の報告が開いていても、もう開いていて下へ送られていても、［受診時に説明したと記録する］の全体と、その種類・状態が見え、フォーカスが対応の欄に移る', async ({ page }) => {
  const long = '架空小路 秋左衛門之介'
  const { source, p, reviewer, kana } = await prepare(page, long, 'アキザエモンノスケ')
  const days = [1, 8, 15, 22, 29].map(dayBefore)
  const day = days[1]!
  const ids: string[] = []
  for (const [i, d] of days.entries()) ids.push(await importAndLink(page, source, `${source}-${i + 1}`, kana, d, p, reviewer, long))
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  // メモ500字の指示が3件あり、「受診時に説明」が最後に出された（出された順では、ボタンが2件のメモの下になる）
  await reviewAndInstruct(page, ids[1]!, p, ['phone', 'visit_guidance', 'explain_at_visit'], memo500)
  await logout(page)
  await loginByScreen(page, 'dev-clerk')
  expect(await send(page, source, `${source}-2`, kana, day, { birthDate: '1959-05-22', name: long }), '患者の情報が違う訂正が拒まれていない').toBeGreaterThanOrEqual(400)
  await logout(page)

  await loginByScreen(page, 'dev-doctor')
  await consult(page, p)
  for (const draft of ['下書きなし', '下書きあり']) {
    if (draft === '下書きあり') await writeDraft(page)
    for (const size of SIZES) {
      const at = `${size.width}×${size.height} 診察中・${draft}`
      await page.setViewportSize(size)
      await openLabTab(page, p)
      const go = page.getByRole('button', { name: `採取 ${slash(day).slice(5)}`, exact: true })
      await expectWhole(explainLine(page), `${at} 件数の行`)
      await expect(report(page, day), '指示のある報告が先に開いている（別の報告から開く確かめにならない）').toHaveCount(0)
      const check = async (when: string) => {
        await expect(report(page, day).locator(':focus')).toContainText('対応：')
        await expectWhole(explainButton(page, day), `${at} ${when}［受診時に説明したと記録する］`)
        await expectWhole(report(page, day).getByText('受診時に説明', { exact: true }), `${at} ${when}対応の種類`)
        await expectWhole(report(page, day).getByText('対応待ち', { exact: true }).first(), `${at} ${when}対応の状態`)
      }
      await expect(page.getByRole('article', { name: /^検査結果 採取/ })).toHaveCount(1)
      await go.click()
      await check('別の報告から［採取 …］を押した後の')
      if (draft === '下書きなし' && size.height === 768) await snap(page, 'consult-jump')
      // 同じ報告を読み進めた後に、もう一度押す（前は、報告がもう開いていると何も動かなかった）
      await report(page, day).getByRole('listitem').last().scrollIntoViewIfNeeded()
      await go.click()
      await check('もう開いている報告で［採取 …］を押した後の')
      // 説明の窓は、そのまま次の Tab と Enter で開ける
      await page.keyboard.press('Tab')
      await expect(explainButton(page, day)).toBeFocused()
      await page.keyboard.press('Enter')
      await page.getByRole('dialog', { name: '受診時に説明したと記録する' }).getByRole('button', { name: 'やめる' }).click()
    }
  }
})

// #1169：同じ検体かもしれない別の結果が取り消され、医師がまだ確かめていない間。ボタンは押せない形になり、理由の文が続く。取消の囲みも同じ報告に出るので、対応の欄が最も下がる。
test('V-12（診察中・同じ検体の取消を医師がまだ確かめていない。#1169・HZ-572）：医師・1366×768 と 1366×660・下書きなしと下書きあり。氏名が短い報告1件と、氏名が長い・報告5件・メモ500字の指示3件・取り込めていない訂正ありの両方で、［採取 …］を1回押すと、押せない［受診時に説明したと記録する］の全体と、理由の文の全部と、状態の印が見える', async ({ page }) => {
  // 数字は、患者を2人作り、それぞれ4通りの画面を開く分
  test.setTimeout(300_000)
  const REASON = /^医師が取消の知らせを確かめたと記録するまで、説明したと記録できません。「未確認の結果」の［知らせ］で記録してください。出ていなければ、「結果への対応」でこの指示を開いてください。$/
  for (const long of [false, true]) {
    const name = long ? '架空小路 秋左衛門之介' : NAME
    const { source, p, reviewer, kana } = await prepare(page, name, long ? 'アキザエモンノスケ' : 'アキヒコ')
    const days = (long ? [1, 8, 15, 22, 29] : [1]).map(dayBefore)
    const target = long ? 1 : 0
    const day = days[target]!
    const ids: string[] = []
    for (const [i, d] of days.entries()) ids.push(await importAndLink(page, source, `${source}-${i + 1}`, kana, d, p, reviewer, name))
    const wrong = await importAndLink(page, source, `${source}-X`, kana, day, p, reviewer, name)
    await logout(page)
    await loginByScreen(page, 'dev-doctor')
    await reviewAndInstruct(page, ids[target]!, p, long ? ['phone', 'visit_guidance', 'explain_at_visit'] : ['explain_at_visit'], long ? memo500 : memo51)
    await logout(page)
    await loginByScreen(page, 'dev-clerk')
    await apiOk(page, 'POST', `/api/lab-reports/${wrong}/links/1/unlink`, { requestId: crypto.randomUUID(), patientId: p.patientId, reason: '架空：別の患者の検体だった' })
    if (long) expect(await send(page, source, `${source}-2`, kana, day, { birthDate: '1959-05-22', name }), '患者の情報が違う訂正が拒まれていない').toBeGreaterThanOrEqual(400)
    await logout(page)

    await loginByScreen(page, 'dev-doctor')
    await consult(page, p)
    for (const draft of ['下書きなし', '下書きあり']) {
      if (draft === '下書きあり') await writeDraft(page)
      for (const size of SIZES) {
        const at = `${long ? '氏名が長い・5件' : '氏名が短い・1件'} ${size.width}×${size.height} 診察中・${draft}`
        await page.setViewportSize(size)
        await openLabTab(page, p)
        // 件数の行は照らさない：取消の囲みのある報告が自動で開くと、囲みと先頭の値を見せるために区画が送られ（LI-V19・V20）、行が上へ隠れることがある。件数はタブの名前で見える
        await expectWhole(page.getByRole('tab', { name: /^検査結果（.*受診時に説明 1）/ }), `${at} タブの名前の件数`)
        await page.getByRole('button', { name: `採取 ${slash(day).slice(5)}`, exact: true }).click()
        await expect(report(page, day).locator(':focus')).toContainText('対応：')
        await expect(explainButton(page, day), `${at} 医師が確かめるまで押せない`).toBeDisabled()
        await expectWhole(explainButton(page, day), `${at} 押せない［受診時に説明したと記録する］`)
        await expectWhole(report(page, day).getByText(REASON), `${at} 押せない理由の全文`)
        await expectWhole(report(page, day).getByText('検体の確かめ待ち（医師）', { exact: true }).first(), `${at} 状態の印`)
        if (draft === '下書きなし' && size.height === 768) await snap(page, long ? 'consult-doubt-long' : 'consult-doubt')
      }
    }
    await logout(page)
  }
})
