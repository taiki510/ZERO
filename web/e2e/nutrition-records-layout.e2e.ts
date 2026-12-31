// #1126（M3-09b 栄養指導の記録の画面。リスクA）の通し試験のうち、送らずに見えるもの（docs/specs/nutrition-records.md 15.14 の V-40〜V-45）。
// 実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。1366×660 と 1366×768 で、領域でなく項目ごとに確かめる。
// 「見える」は、文字の全部の行が、画面とスクロールする区画の中にあり、上に何も重なっていないこと。ヘッドレスの Chromium はスクロールバーを描かないので、
// 縦のスクロールバーが幅を取る場合はここでは確かめない（画面の確認で見る）。
// 開発用の職員の氏名は5字なので、職員の氏名が全角10字の場面は、本物の応答の氏名だけを置き換える（renameStaff）。10件の未読は、本物の1件の応答を写して増やす（V-43）。
// 架空の患者・架空の検査会社だけを使う。動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e nutrition-records-layout
import type { Locator, Page, Route } from '@playwright/test'
import { expect, test } from './support/test.ts'
import {
  acceptedRequest, addAllergy, addEncounter, addTemplate, apiOk, applyTemplate, band, button, card, correctedRecord, correctionDraft, draftRecord, expectSeen, field, finalizedRecord, finishAndRevert, formRadio,
  hhmm, hiddenBecause, importLab, main, minutesField, mmdd, nHeading, nvHeading, openByNav, openFromUnread, openRequest, openUnread, orders, physicianDraft, prepareLongPatient, readRecord, recordBody, recordsOf, referencePanel, referenceTab,
  rowOf, sameDay, soap, staffPage, startExamination, suffix, timeField, visibleLines, voidRecord, wordsSeen, type Json, type Soap, type Texts, type Visit, type Written,
} from './support/nutrition.ts'

test.use({ viewport: { width: 1366, height: 768 } })

const sizes = [
  { width: 1366, height: 660, lines: 3 },
  { width: 1366, height: 768, lines: 4 },
] as const
const BIRTH = '1958-03-14'
const LONG_STAFF = '架空 長名前栄養士花子'
const fit = (head: string, n: number) => `${head}${'あいうえおかきくけこ'.repeat(Math.ceil(n / 10))}`.slice(0, n)
const sixty: Texts = { purpose: fit('目的の文', 60), requestedGuidance: fit('指導の文', 60), cautions: fit('注意の文', 60) }
/** 4欄が n 字ずつ。先頭と末尾に、欄ごとの目印を置く。 */
const longSoap = (n: number): Soap => {
  const one = (l: string) => `${fit(`${l}の先頭の文`, n - 6)}${l}の終わり。`
  return { subjective: one('Ｓ'), objective: one('Ｏ'), assessment: one('Ａ'), plan: one('Ｐ') }
}
const band2 = (page: Page) => page.getByRole('region', { name: '開いている患者' })
const identity = (page: Page, v: Visit): [string, Locator][] => [
  ['帯2の患者ID', band2(page).getByText(v.number)],
  ['帯2の氏名', band2(page).getByText(v.name)],
  ['帯2のカナ', band2(page).getByText(v.kana)],
  ['帯2の生年月日', band2(page).getByText('1958/03/14')],
]
/** 依頼・値・前回を出す、記録の画面の左の面（見本の section「参照」）。 */
const reference = (page: Page) => main(page).getByRole('region', { name: '参照', exact: true })
/** 値と日付が一緒に入っている、いちばん小さい表のます。 */
const valueCell = (page: Page, value: string, date: string) => reference(page).getByRole('cell').filter({ hasText: value }).filter({ hasText: date })

/** 応答の中の職員の氏名「架空 栄養士」を、全角10字の氏名に置き換える（ほかの項目は本物のまま）。 */
async function renameStaff(page: Page): Promise<void> {
  await page.route(/\/api\/(nutrition-|encounters\/|patients\/|record)/, async (route: Route) => {
    if (route.request().method() !== 'GET') return route.fallback()
    const response = await route.fetch()
    if (!(response.headers()['content-type'] ?? '').includes('json')) return route.fulfill({ response })
    const body: unknown = JSON.parse(await response.text(), (_key, value: unknown) => (value === '架空 栄養士' ? LONG_STAFF : value))
    return route.fulfill({ response, json: body })
  })
}
/** 1行に並んでいる（中心の高さの差が 8px まで）。 */
async function expectOneLine(what: string, items: Locator[]): Promise<void> {
  const centers: number[] = []
  for (const i of items) {
    await expect(i.first(), what).toBeVisible()
    const b = (await i.first().boundingBox())!
    centers.push(b.y + b.height / 2)
  }
  expect.soft(Math.max(...centers) - Math.min(...centers), `${what}が1段に入っていない（中心の高さ ${centers.map((c) => Math.round(c)).join('、')}）`).toBeLessThanOrEqual(8)
}
const places = async (items: Locator[]) => {
  const at: number[][] = []
  for (const i of items) {
    const b = (await i.first().boundingBox())!
    at.push([Math.round(b.x), Math.round(b.y)])
  }
  return at
}
async function expectFourFields(page: Page, at: string, minimum: number): Promise<void> {
  for (const letter of ['S', 'O', 'A', 'P'] as const) {
    const lines = await visibleLines(field(page, letter))
    expect.soft(lines, `${at}${letter}の欄の見えている行数`).toBeGreaterThanOrEqual(minimum - 0.05)
  }
}
/** 欄の名前（S（患者の訴え）…）の文字。 */
const fieldNames = (page: Page): [string, Locator][] => ['S（患者の訴え）', 'O（食事・体重・検査で分かったこと）', 'A（評価）', 'P（計画）'].map((n) => [`欄の名前 ${n}`, main(page).getByText(n)])

test('V-40（スクロールバーが幅を取る場合は除く）：書き始めた直後と、テンプレートを入れた直後、タブがあるときに、患者・受付・依頼の全文・体重と検査の先頭の値と日付・時刻・時間・形・4欄・下の帯のボタンが、スクロールせずに見える', async ({ browser, page }) => {
  await sameDay(page, 420_000)
  const admin = await staffPage(browser, 'dev-admin')
  const clerk = await staffPage(browser, 'dev-clerk')
  const nurse = await staffPage(browser, 'dev-nurse')
  const doctor = await staffPage(browser, 'dev-doctor')
  const dietitian = await staffPage(browser, 'dev-dietitian')
  const d = dietitian.page
  const earlier = await prepareLongPatient(clerk.page)
  await startExamination(doctor.page, earlier)
  await addAllergy(doctor.page, earlier)
  await finalizedRecord(d, earlier, null, soap('前回の指導'))
  const v: Visit = { ...earlier, encounterId: await addEncounter(clerk.page, earlier.patientId, true) }
  await startExamination(doctor.page, v)
  await recordBody(nurse.page, v, { body_height: '155.5', body_weight: '58.4' })
  // 検査の採取日は、いつ流しても前の年の日付にする。日付が年つき（2025/12/29）で長くなる、幅にいちばん厳しい場面で確かめる（#1583）
  const collected = new Date('2025-12-29T09:00:00+09:00')
  const collectedText = '2025/12/29'
  await importLab(admin.page, clerk.page, v, BIRTH, collected)
  const r = await acceptedRequest(doctor.page, d, v, sixty)
  // 書き始めた直後の形：記録を作っただけで、何も入れていない
  const made = await apiOk(d, 'POST', `/api/encounters/${v.encounterId}/nutrition-records`, { requestId: crypto.randomUUID(), patientId: v.patientId, nutritionRequestId: r.id })
  const template = await addTemplate(d)
  for (const s of [admin, clerk, nurse]) await s.close()

  const look = async (at: string, size: (typeof sizes)[number], tabs: boolean) => {
    const at2 = `${size.width}×${size.height}・${at}：`
    await expectSeen(at2, [
      ...identity(d, v),
      ['見出しの患者ID', nHeading(d, v)],
      ['受付の診療科', main(d).getByText(/糖尿病内科/)],
      ['受付の状態', main(d).getByText(/受付の状態/)],
      ['「下書き」', main(d).getByText('下書き', { exact: true })],
      ['依頼した医師', reference(d).getByText(/架空 医師/)],
      ['体重の最新の値と日付', valueCell(d, '58.4', mmdd(new Date()))],
      ['検査の先頭の項目の値と日付', valueCell(d, '7.40', collectedText)],
      ['検査の先頭の項目の「未確認」', valueCell(d, '7.40', '未確認')],
      ['時刻の欄', timeField(d)],
      ['時間の欄', minutesField(d)],
      ['形（個別）', formRadio(d, '個別')],
      ['形（集団）', formRadio(d, '集団')],
      ...fieldNames(d),
      ['［下書きを保存する］', button(d, '下書きを保存する')],
      ['［下書きを破棄する］', button(d, '下書きを破棄する')],
      ['［内容を確かめて確定する］', button(d, '内容を確かめて確定する')],
    ])
    for (const [name, words] of Object.entries(sixty)) expect.soft(await wordsSeen(reference(d), words), `${at2}依頼の ${name} の全文`).toBe(true)
    if (size.height === 768 && !tabs) {
      const heading = reference(d).getByRole('heading', { name: /前回の栄養指導/ })
      await expectSeen(at2, [['「前回の栄養指導」の見出し', heading]])
      await expect.soft(heading, `${at2}前回の日付`).toContainText(mmdd(new Date()))
    }
    await expectFourFields(d, at2, tabs ? size.lines - 1 : size.lines)
  }
  for (const size of sizes) {
    await d.setViewportSize(size)
    await openRequest(d, v)
    await button(d, '書きかけの記録を開く').click()
    await expect(field(d, 'S')).toBeVisible()
    await expect(valueCell(d, '58.4', mmdd(new Date()))).toBeVisible()
    await expect(valueCell(d, '7.40', collectedText)).toBeVisible()
    if (size === sizes[0]) {
      await expectSeen(`${size.width}×${size.height}・`, [['「書き始めた時刻が入っています」', main(d).getByText('書き始めた時刻が入っています')]])
    }
    await look(size === sizes[0] ? '書き始めた直後' : '書きかけを開き直した直後', size, false)
    await applyTemplate(d, template)
    await expect(button(d, '入れる前に戻す')).toBeVisible()
    await look('テンプレートを入れた直後', size, false)
    await button(d, '入れる前に戻す').click()
  }
  // タブがあるとき（この受付に、確定した記録もある）：書きかけを破棄して1件確定し、もう1件を書き始める
  const now = await recordsOf(d, v.patientId, v.encounterId)
  const open = now.myDrafts.find((x) => x.recordId === String(made.recordId))! as unknown as { revision: number }
  await apiOk(d, 'POST', `/api/nutrition-records/${String(made.recordId)}/discard`, { patientId: v.patientId, encounterId: v.encounterId, versionNumber: 1, attemptNumber: 1, expectedRevision: open.revision, reason: '架空の確かめ' })
  await finalizedRecord(d, v, r.id, soap('確定した分'))
  await apiOk(d, 'POST', `/api/encounters/${v.encounterId}/nutrition-records`, { requestId: crypto.randomUUID(), patientId: v.patientId, nutritionRequestId: r.id })
  for (const size of sizes) {
    await d.setViewportSize(size)
    await openRequest(d, v)
    await button(d, '書きかけの記録を開く').click()
    await expect(main(d).getByRole('tab', { name: /^書きかけ（1件/ })).toBeVisible()
    await expect(valueCell(d, '7.40', collectedText)).toBeVisible()
    await look('タブがあるとき', size, true)
  }
  await dietitian.close()
  await doctor.close()
})

test('V-41：訂正の下書き（第3版・理由が空）で、見出しの行と下の帯が1段に入り、［入れる前に戻す］が出入りしても、ほかのボタンの位置が変わらない。書いた人の氏名が全角10字の札の行と、件数の多いタブの段も1段に入る', async ({ browser, page }) => {
  await sameDay(page, 420_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const doctor = await staffPage(browser, 'dev-doctor')
  const dietitian = await staffPage(browser, 'dev-dietitian')
  const d = dietitian.page
  const v = await prepareLongPatient(clerk.page)
  const many = await prepareLongPatient(clerk.page)
  await clerk.close()
  for (const x of [v, many]) await startExamination(doctor.page, x)
  const r = await acceptedRequest(doctor.page, d, v, sixty)
  await correctedRecord(d, v, await finalizedRecord(d, v, r.id, soap('初め')), soap('第二版'))
  // 件数の多い受付：確定した記録12件と、ほかに取消した記録2件、訂正の書きかけ2件（タブの件数は、取消を除いた数と取消の数を分けて書く。15.2 の表の「確定した記録（0件・取消 1件）」）
  const written: Written[] = []
  for (let i = 0; i < 14; i++) written.push(await finalizedRecord(d, many, null, soap(`記録${i}`)))
  for (const w of written.slice(0, 2)) await voidRecord(d, many, w)
  for (const w of written.slice(2, 4)) await correctionDraft(d, many, w, soap('訂正'), '架空の理由')
  const template = await addTemplate(d)
  await doctor.close()
  await renameStaff(d)

  for (const size of sizes) {
    const at = `${size.width}×${size.height}：`
    await d.setViewportSize(size)
    await openByNav(d, v)
    const mine = card(d, '第二版の計画')
    await expect(mine).toContainText(LONG_STAFF)
    await expectOneLine(`${at}「訂正あり（第2版）」の札の行`, [mine.getByText('訂正あり（第2版）', { exact: true }), button(mine, '版を見る'), button(mine, '訂正する'), button(mine, '取消にする')])

    await button(mine, '訂正する').click()
    await expect(main(d).getByText(/訂正の下書き（第3版/)).toBeVisible()
    await expect(d.getByRole('textbox', { name: /訂正の理由/ })).toHaveValue('')
    const foot = [button(d, '下書きを保存する'), button(d, '訂正をやめる（下書きを破棄）'), button(d, '内容を確かめて訂正を確定する')]
    const stay = [button(main(d), 'テンプレート'), ...foot]
    const before = await places(stay)
    await expectOneLine(`${at}下の帯（理由が空）`, [...foot, main(d).getByText('訂正の理由を入れてください')])
    await applyTemplate(d, template)
    const undo = button(d, '入れる前に戻す')
    await expectOneLine(`${at}見出しの行（［入れる前に戻す］があるとき）`, [main(d).getByText(/訂正の下書き（第3版/), undo, button(main(d), 'テンプレート')])
    await expectOneLine(`${at}下の帯（テンプレートを入れた直後）`, foot)
    expect.soft(await places(stay), `${at}［入れる前に戻す］が出たとき、ほかのボタンが動いた`).toEqual(before)
    await undo.click()
    await expect(undo).toHaveCount(0)
    expect.soft(await places(stay), `${at}［入れる前に戻す］が消えたとき、ほかのボタンが動いた`).toEqual(before)
    await button(d, '訂正をやめる（下書きを破棄）').click()
    const dialog = d.getByRole('dialog')
    await dialog.getByRole('textbox').last().fill('架空の理由')
    await button(dialog, /破棄/).click()
    await expect(dialog).toHaveCount(0)
    await expect(mine).toBeVisible()

    // 件数の多いタブの段：書きかけの並びから1件を開き、保存していない入力を残して、確定した記録へ
    await openRequestOrPatient(d, many)
    await button(main(d), /^開く/).first().click()
    await expect(field(d, 'S')).toBeVisible()
    // 保存が通らない間にタブを移ると、保存していない入力が残る
    await d.route('**/api/nutrition-records/*/draft', (route) => route.abort())
    await field(d, 'S').fill(`直した文${suffix()}`)
    await main(d).getByRole('tab', { name: /^確定した記録/ }).click()
    const draftsTab = main(d).getByRole('tab', { name: '書きかけ（2件・保存していない入力あり）' })
    const doneTab = main(d).getByRole('tab', { name: '確定した記録（12件・取消 2件）' })
    await expect(draftsTab).toBeVisible()
    await draftsTab.click()
    await expectOneLine(`${at}タブの段`, [draftsTab, doneTab, button(main(d), '書きかけの並びに戻る')])
    await expectSeen(at, [['書きかけのタブ', draftsTab], ['確定した記録のタブ', doneTab], ['［書きかけの並びに戻る］', button(main(d), '書きかけの並びに戻る')]])
    await d.unroute('**/api/nutrition-records/*/draft')
    await button(d, '下書きを保存する').click()
    await expect(main(d).getByRole('tab', { name: '書きかけ（2件）' })).toBeVisible()
  }
  await dietitian.close()
})
/** 依頼のない患者は、患者の検索（F2）から開いて、左の列の［栄養指導］へ進む。 */
async function openRequestOrPatient(d: Page, v: Visit): Promise<void> {
  await d.keyboard.press('F2')
  await d.getByLabel('患者ID', { exact: true }).fill(v.number)
  await button(d, '探す').click()
  await d.getByRole('row').filter({ hasText: v.number }).press('Enter')
  await expect(band2(d)).toContainText(v.number)
  await button(d.getByRole('navigation', { name: '業務の行き先' }), '栄養指導').click()
  await expect(nHeading(d, v)).toBeVisible()
}

for (const size of sizes) {
  test(`V-42 ${size.width}×${size.height}：4欄が2000字ずつ・目的が1000字でも、確定・訂正・取消の窓で、開いた直後・最後まで送った後・送っている間・結果が分からない間のどれでも、患者・受付・時刻・時間・形と［やめる］・実行のボタンが見える`, async ({ browser, page }) => {
    await sameDay(page, 420_000)
    const clerk = await staffPage(browser, 'dev-clerk')
    const doctor = await staffPage(browser, 'dev-doctor')
    const dietitian = await staffPage(browser, 'dev-dietitian')
    const d = dietitian.page
    const texts: Texts = { purpose: fit('目的の文', 1000), requestedGuidance: fit('指導の文', 60), cautions: fit('注意の文', 60) }
    const cases: [string, Visit, (v: Visit) => Promise<void>][] = []
    const open = async (v: Visit) => {
      await startExamination(doctor.page, v)
      return acceptedRequest(doctor.page, d, v, texts)
    }
    const toFinalize = await prepareLongPatient(clerk.page)
    await draftRecord(d, toFinalize, (await open(toFinalize)).id, longSoap(2000))
    cases.push(['確定の窓', toFinalize, async () => button(d, '内容を確かめて確定する').click()])
    const toCorrect = await prepareLongPatient(clerk.page)
    const base = await finalizedRecord(d, toCorrect, (await open(toCorrect)).id, longSoap(2000))
    await correctionDraft(d, toCorrect, base, { ...longSoap(2000), plan: fit('直した計画の文', 2000) }, '架空の書き誤り')
    cases.push(['訂正の窓', toCorrect, async () => button(d, '内容を確かめて訂正を確定する').click()])
    const toVoid = await prepareLongPatient(clerk.page)
    await finalizedRecord(d, toVoid, (await open(toVoid)).id, longSoap(2000))
    cases.push(['取消の窓', toVoid, async () => button(main(d), '取消にする').click()])
    await clerk.close()
    await doctor.close()

    await d.setViewportSize(size)
    for (const [name, v, press] of cases) {
      const [rowNow] = (await recordsOf(d, v.patientId, v.encounterId)).myDrafts
      const clinicalAt = rowNow?.clinicalAt ?? (await recordsOf(d, v.patientId, v.encounterId)).finalizedVersions[0]!.clinicalAt
      await openByNav(d, v)
      const draftTab = main(d).getByRole('tab', { name: /^書きかけ/ })
      if (name === '訂正の窓' && (await draftTab.count()) > 0) await draftTab.click()
      let release: () => void = () => undefined
      const held = new Promise<void>((resolve) => { release = resolve })
      const action = /\/api\/nutrition-records\/[^/]+\/(finalize|void)$/
      await d.route(action, async (route) => {
        await held
        await route.abort()
      })
      await press(v)
      const dialog = d.getByRole('dialog')
      await expect(dialog).toHaveCount(1)
      const items = (runName: RegExp): [string, Locator][] => [
        ['患者ID', dialog.getByText(v.number)],
        ['氏名', dialog.getByText(v.name)],
        ['生年月日と年齢', dialog.getByText(/1958\/03\/14/)],
        ['受付', dialog.getByText(/糖尿病内科/)],
        ['指導を始めた時刻', dialog.getByText(new RegExp(hhmm(clinicalAt)))],
        ['時間', dialog.getByText(/30分/)],
        ['形', dialog.getByText('個別')],
        ['［やめる］', button(dialog, 'やめる')],
        ['実行のボタン', button(dialog, runName)],
      ]
      const at = `${size.width}×${size.height}・${name}・`
      const go = name === '取消の窓' ? /^取消にする$/ : /確定する$/
      await expectSeen(`${at}開いた直後：`, items(go))
      // 内容を最後まで送る（人が最後まで読んだ後）
      expect.soft(await wordsSeen(dialog, name === '訂正の窓' ? 'Ａの終わり。' : 'Ｐの終わり。', true), `${at}内容の終わりまで読める`).toBe(true)
      await expectSeen(`${at}最後まで送った後：`, items(go))
      if (name === '取消の窓') await dialog.getByRole('textbox').last().fill('架空の取消の理由')
      await button(dialog, go).click()
      await expect(dialog.getByText(/しています…/).first()).toBeVisible()
      await expectSeen(`${at}送っている間：`, items(/確定する$|確定しています|取消にする$|取消にしています|取消しています/))
      release()
      await expect(dialog.getByText(/確かめられませんでした/).first()).toBeVisible()
      await expectSeen(`${at}結果が分からない間：`, [...items(/か確かめる$/), ['分からないことの文', dialog.getByText(/確かめられませんでした/)]])
      await d.unroute(action)
      await button(dialog, 'やめる').click()
      await expect(dialog).toHaveCount(0)
    }
    await dietitian.close()
  })
}

test('V-43：未読の一覧で、10件・3つの状態・氏名と書いた管理栄養士の氏名が全角10字・日付と曜日・「確定（第2版）」の行があっても、見出しの件数、4行（1366×660 は3行）、選んだ行の患者の識別、［患者を開いて記録を読む］が見え、隣の列に重ならない', async ({ browser, page }) => {
  await sameDay(page, 240_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const doctor = await staffPage(browser, 'dev-doctor')
  const dietitian = await staffPage(browser, 'dev-dietitian')
  const v = await prepareLongPatient(clerk.page)
  await clerk.close()
  await startExamination(doctor.page, v)
  const r = await acceptedRequest(doctor.page, dietitian.page, v, sixty)
  await finalizedRecord(dietitian.page, v, r.id, soap('架空'))
  await dietitian.close()
  const m = doctor.page
  // 本物の応答の1件を写して10件にする（項目の名前と形は本物のまま。変えるのは、行ごとに違うはずの値だけ）
  // ID は、サーバーと同じく、読み直しても変わらない値にする。要求のたびに作ると、行を押した後に届いた読み直しの応答で、選択が外れて行も作り直される（#714）
  const ids = Array.from({ length: 10 }, () => ({ recordId: crypto.randomUUID(), versionId: crypto.randomUUID(), patientId: crypto.randomUUID() }))
  await m.route('**/api/nutrition-records/unread', async (route) => {
    const response = await route.fetch()
    const real = (await response.json()) as { items: (Json & { patient: Json; author: Json; finalizedAt: string })[] }
    const one = real.items.find((x) => x.patient.patientId === v.patientId)!
    const states = ['unread', 'unread_corrected', 'voided_unacknowledged']
    const items = Array.from({ length: 10 }, (_, i) => ({
      ...one,
      recordId: ids[i]!.recordId,
      versionId: ids[i]!.versionId,
      state: states[i % 3],
      versionNumber: i % 3 === 0 ? 1 : 2,
      voidedAt: i % 3 === 2 ? one.finalizedAt : null,
      author: { ...one.author, displayName: LONG_STAFF },
      patient: { ...one.patient, patientId: ids[i]!.patientId, patientNumber: String(900001 + i), name: '架空 長名前春子左衛門' },
    }))
    return route.fulfill({ response, json: { ...real, items } })
  })
  for (const size of sizes) {
    const at = `${size.width}×${size.height}：`
    await m.setViewportSize(size)
    await openUnread(m)
    await button(m, '一覧を読み直す').click()
    const rows = main(m).getByRole('row').filter({ hasText: /090000\d|0900010/ })
    await expect(rows).toHaveCount(10)
    // 取消（未確かめ）が先頭に集まる
    for (const i of [0, 1, 2]) await expect(rows.nth(i)).toContainText('取消（未確かめ）')
    await rows.first().click()
    await expect(rows.first()).toContainText(LONG_STAFF)
    let whole = 0
    for (const row of await rows.all()) {
      if ((await hiddenBecause(row)) !== null) break
      whole++
    }
    expect.soft(whole, `${at}送らずに全部が見える行の数`).toBeGreaterThanOrEqual(size.lines)
    const foot = band(m)
    await expectSeen(at, [
      ['見出しの件数（未読）', main(m).getByText(/未読 ?4件/)],
      ['見出しの件数（訂正あり）', main(m).getByText(/訂正あり（未読） ?3件/)],
      ['見出しの件数（取消）', main(m).getByText(/取消（未確かめ） ?3件/)],
      ['選んだ行の患者ID', foot.getByText(/0900\d\d\d/)],
      ['選んだ行の氏名', foot.getByText('架空 長名前春子左衛門')],
      ['選んだ行の生年月日', foot.getByText(/1958\/03\/14/)],
      ['［患者を開いて記録を読む］', button(m, '患者を開いて記録を読む')],
    ])
    // 日付・曜日・「確定（第2版）」の入った行で、ますの文字が次の列の始まりを越えない
    const corrected = rows.filter({ hasText: '訂正あり（未読）' }).first()
    await expect(corrected).toContainText('確定（第2版）')
    await expect(corrected).toContainText(/（[日月火水木金土]）/)
    const over = await main(m).getByRole('table').first().evaluate((table) =>
      [...table.querySelectorAll('tbody tr')].flatMap((tr, i) => {
        const cells = [...tr.querySelectorAll('td, th')]
        return cells.flatMap((cell, c) => {
          const range = document.createRange()
          range.selectNodeContents(cell)
          const right = Math.max(...[...range.getClientRects()].map((x) => x.right), 0)
          return right > cell.getBoundingClientRect().right + 1 ? [`${i + 1}行目の${c + 1}列目が ${Math.round(right - cell.getBoundingClientRect().right)}px はみ出す`] : []
        })
      }),
    )
    expect.soft(over, `${at}隣の列に重なる`).toEqual([])
  }
  await doctor.close()
})

test('V-44・V-45（「依頼のある未読」と前回の1件。看護師の画面は置かない）：4欄が長い「訂正あり（未読）」を、記録を読む画面と、診察画面の参照の面のどちらでも、状態・版・書いた人・本文の先頭が送らずに見え、最後まで送って［読んだ］に着ける', async ({ browser, page }) => {
  await sameDay(page, 420_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const doctor = await staffPage(browser, 'dev-doctor')
  const dietitian = await staffPage(browser, 'dev-dietitian')
  const m = doctor.page
  const d = dietitian.page
  const before = await prepareLongPatient(clerk.page)
  await addAllergy(m, before)
  await startExamination(m, before)
  const r = await acceptedRequest(m, d, before, sixty)
  const old = await finalizedRecord(d, before, r.id, soap('前の記録'))
  await readRecord(m, before, old)
  // V-44：2000字
  const long = await finalizedRecord(d, before, r.id, longSoap(2000))
  await readRecord(m, before, long)
  const latest = await correctedRecord(d, before, long, longSoap(2000))
  const [row] = (await recordsOf(d, before.patientId, before.encounterId)).finalizedVersions.filter((x) => x.recordId === long.recordId)
  for (const size of sizes) {
    const at = `V-44 ${size.width}×${size.height}：`
    await m.setViewportSize(size)
    await openFromUnread(m, before)
    const it = card(m, 'Ｓの先頭の文')
    await expectSeen(at, [
      ...identity(m, before),
      ['見出し', nvHeading(m, before)],
      ['状態', it.getByText('訂正あり（未読）', { exact: true })],
      ['版', it.getByText(/第2版/)],
      ['指導を始めた時刻', it.getByText(new RegExp(hhmm(row!.clinicalAt)))],
      ['時間', it.getByText(/30分/)],
      ['形', it.getByText('個別')],
      ['書いた人', it.getByText(/架空 栄養士/)],
      ['［読んだ］', button(main(m), '読んだ')],
    ])
    expect.soft(await wordsSeen(it, 'Ｓの先頭の文'), `${at}S の先頭`).toBe(true)
    for (const words of ['Ｓの終わり。', 'Ｏの終わり。', 'Ａの終わり。', 'Ｐの終わり。']) expect.soft(await wordsSeen(it, words, true), `${at}面を送って読める「${words}」`).toBe(true)
    await expectSeen(`${at}最後まで送った後の`, [['［読んだ］', button(main(m), '読んだ')], ...identity(m, before)])
  }

  // V-45：診察画面の参照の面。4欄が500字の未読（訂正あり）と、前の記録1件。受付の4つの状態
  // V-44 の長い記録は、読んだ後に取消された記録（取消（未確かめ））にする
  await voidRecord(d, before, latest)
  const half = await finalizedRecord(d, before, r.id, longSoap(500))
  await readRecord(m, before, half)
  await correctedRecord(d, before, half, longSoap(500))
  const reverted: Visit = { ...before, encounterId: await addEncounter(clerk.page, before.patientId, true) }
  await clerk.close()
  await dietitian.close()
  const states: [string, () => Promise<void>][] = [
    ['受付済み', async () => undefined],
    ['診察中（下書きなし）', async () => void (await startExamination(m, reverted))],
    ['「診察終了」から戻した受付', async () => finishAndRevert(m, reverted)],
    ['診察中（下書きあり）', async () => void (await physicianDraft(m, reverted, soap('書きかけ')))],
  ]
  for (const [state, enter] of states) {
    await enter()
    for (const size of sizes) {
      const at = `V-45 ${size.width}×${size.height}・${state}：`
      await m.setViewportSize(size)
      await openVisit(m, reverted)
      await referenceTab(m).click()
      const panel = referencePanel(m)
      await button(panel, /^開く/).first().waitFor()
      // はじめに開いているのは、取消（未確かめ）の記録がある間はそれ。訂正ありの記録は［開く］で開く
      if (!(await panel.innerText()).includes('Ｓの先頭の文')) await button(panel.locator('p, li, tr, article').filter({ hasText: '訂正あり（未読）' }).last(), /^開く/).click()
      await expect(panel).toContainText('Ｓの先頭の文')
      await expectSeen(at, [
        ['タブの名前（未読の数）', referenceTab(m)],
        ['「本日」の組の見出し', panel.getByText(/^本日/)],
        ['状態', panel.getByText('訂正あり（未読）', { exact: true })],
        ['書いた人', panel.getByText(/架空 栄養士/)],
      ])
      await expect.soft(referenceTab(m), `${at}未読の数（取消（未確かめ）も数える）`).toContainText('未読 2')
      expect.soft(await wordsSeen(panel, 'Ｓの先頭の文'), `${at}S の先頭`).toBe(true)
      expect.soft(await wordsSeen(panel, 'Ｐの終わり。', true), `${at}本文の終わりまで送れる`).toBe(true)
      const read = button(panel, '読んだ')
      await read.scrollIntoViewIfNeeded()
      expect.soft(await hiddenBecause(read), `${at}面を送って［読んだ］に着ける`).toBeNull()
      // SOAP の4欄の行数（V-02）が変わらない。受付済みでは、まだ書き始めていないので数えない
      if (state !== '受付済み') {
        const pane = m.getByRole('region', { name: '記録（SOAP）' })
        if (state === '「診察終了」から戻した受付') {
          // 確定した記録がある受付では、4欄の代わりに確定した記録が出る（前からの診察画面の形）。続けて書くときに出る4欄で数える
          await expect(m.getByText(/この受付は「診察終了」から戻されています/), `${at}戻した受付の知らせ`).toBeVisible()
          await expect(pane, `${at}前に確定した記録`).toContainText('医師の訴え')
          await expect(pane.getByLabel('S（患者の訴え）')).toHaveCount(0)
          await button(pane, 'この受付に新しい記録を書く').click()
          // ボタンは面の下にあるので、押した直後の面は下へ送られたまま。画面が S にフォーカスを移すと面が先頭に戻る。それを待ってから測る（試験の側では面を送らない）
          await expect(pane.getByLabel('S（患者の訴え）'), `${at}4欄が出た後、S にフォーカスが移る`).toBeFocused()
        }
        for (const name of ['S（患者の訴え）', 'O（診察・検査で分かったこと）', 'A（評価）', 'P（計画）']) {
          const lines = await visibleLines(pane.getByLabel(name))
          expect.soft(lines, `${at}SOAP の ${name} の行数`).toBeGreaterThanOrEqual(size.lines - 0.05)
        }
      }
      await expect(orders(m)).toBeVisible()
    }
  }
  await doctor.close()
})
/** 同じ患者の受付が2つあるとき、あとの受付（時刻の新しい行）の診察画面を開く。 */
async function openVisit(page: Page, v: Visit): Promise<void> {
  await button(page.getByRole('navigation', { name: '業務の行き先' }), '受付一覧').click()
  const rows = rowOf(page, v)
  await expect(rows).toHaveCount(2)
  const opened = page.waitForRequest((r) => r.method() === 'GET' && new URL(r.url()).pathname === `/api/encounters/${v.encounterId}`)
  // 一覧の並び（受付順）で、あとの受付は下の行
  await rows.last().click()
  await rows.last().press('Enter')
  await opened
  await expect(page.getByRole('heading', { name: new RegExp(`診察\\s+対象：患者ID ${v.number}`) })).toBeVisible()
}
