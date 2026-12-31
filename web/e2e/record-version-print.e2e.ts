// 実装前の受入テスト（#550 の E1、リスクA。テスト担当）の通し試験：記録の版の印刷の紙と窓、取消の知らせの窓、訂正の理由の欄の注意。
// 正本：docs/specs/documents.md 20.11・20.13・20.17（DOC-V21・V26・V27・V29）、#550 の画面の設計。画面の試験（web/src/records/recordPrint*.acceptance.test.tsx）では
// 確かめられないこと、つまり、本物のサーバーの紙がすべてのページに題を持って A4 で出ること、画面が紙に写らないこと、窓・欄が画面に収まることを確かめる。
// 印刷の画面は開かず、window.print を差し替えて回数だけ数える。紙の見た目は印刷用の表示（emulateMedia）と page.pdf() で見る。印刷用の要素の場所・名前は決めない。
// DOC-V26 の「同じ検体かもしれない別の報告で取消」と DOC-V27 の版6件は、応答を差し替えて作る（形は画面の試験と同じ）。架空の患者だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e record-version-print（CI は ci.yml の e2e）。
import type { Locator, Page } from '@playwright/test'
import { expect, test } from './support/test.ts'
import {
  acceptedRequest, apiOk, button, card, field, finalizedRecord, main, nav, openByNav, openExam, openPatient, physicianDraft, prepareLongPatient, prepareVisit, sameDay, short, soap, staffPage, startExamination, uniqueKana, visibleLines,
  type Json, type Soap, type Visit,
} from './support/nutrition.ts'
import { hiddenBecause } from './support/visibleInWindow.ts'

const SIZES = [{ width: 1366, height: 768 }, { width: 1366, height: 660 }] as const
/** 項目ごとに、全部が送らずに見えること。 */
async function expectSeen(at: string, items: [string, Locator][]): Promise<void> {
  for (const [name, target] of items) {
    await expect(target.first(), `${at}${name} がない`).toBeVisible()
    expect.soft(await hiddenBecause(target.first()), `${at}${name} の全部が見えない`).toBeNull()
  }
}
const squeeze = (t: string) => t.replace(/\s/g, '')

/** inside を縦に送る、いちばん近い区画（本体の中の区画か、本体。#1415 で本体から中の区画へ移る）の、送った量。toEnd なら先に一番下まで送る。 */
const scrolled = (inside: Locator, toEnd = false) =>
  inside.evaluate((el, end) => {
    let n = el.parentElement!
    while (n.tagName !== 'MAIN' && !/(auto|scroll)/.test(getComputedStyle(n).overflowY)) n = n.parentElement!
    if (end) n.scrollTop = n.scrollHeight
    return n.scrollTop
  }, toEnd)

const countPrints = (page: Page) =>
  page.addInitScript(() => {
    const w = window as unknown as { zeroPrints: number }
    w.zeroPrints = 0
    window.print = () => {
      w.zeroPrints += 1
    }
  })
const prints = (page: Page) => page.evaluate(() => (window as unknown as { zeroPrints: number }).zeroPrints)
/** 今の表示（画面・印刷）で見えている文字。 */
const seen = async (page: Page) => squeeze(await page.evaluate(() => document.body.innerText))

/** 医師の記録を確定する。 */
async function finalizePhysician(doctor: Page, v: Visit, texts: Soap): Promise<{ recordId: string; versionId: string }> {
  const d = await physicianDraft(doctor, v, texts)
  const done = await apiOk(doctor, 'POST', `/api/records/${d.recordId}/finalize`, { requestId: crypto.randomUUID(), patientId: v.patientId, encounterId: v.encounterId, versionNumber: 1, attemptNumber: 1, expectedRevision: d.revision })
  return { recordId: d.recordId, versionId: String(done.versionId) }
}

/** 過去の記録で、その記録の第1版を開く。 */
async function openVersion(page: Page, v: Visit, recordId: string): Promise<void> {
  await openPatient(page, v)
  await button(nav(page), /^過去の記録/).click()
  const row = page.locator(`article[data-record-id="${recordId}"]`)
  await expect(row).toBeVisible()
  // 版を開くボタンの名前は設計にない（今は［古い版を見る］［引用した値を見る］だけで、訂正も引用もない第1版にはない）
  await row.getByRole('button', { name: /版|引用した値を見る/ }).first().click()
  const versions = page.getByRole('region', { name: /^版の一覧/ })
  await versions.getByRole('row').filter({ hasText: '第1版' }).getByRole('button', { name: 'この版を開く' }).click()
}
async function openWindow(page: Page): Promise<Locator> {
  await button(page, 'この版を印刷する').click()
  const dialog = page.getByRole('dialog').filter({ has: page.getByRole('button', { name: '印刷する', exact: true }) })
  await expect(dialog).toBeVisible()
  return dialog
}
async function choose(dialog: Locator, purpose: string): Promise<void> {
  // ラジオボタンでも選択の欄でもよい（設計は形を決めていない）。版を読み終えてから出ることもあるので、どちらかが出るまで待つ
  const radio = dialog.getByRole('radio', { name: new RegExp(`^${purpose}`) })
  const select = dialog.getByRole('combobox')
  await expect(radio.or(select).first()).toBeVisible()
  if ((await radio.count()) > 0) await radio.check()
  else await select.selectOption({ label: purpose })
}

test('DOC-V21（紙。診察の記録と栄養指導の記録の第1版だけ）・DOC-V13・V14（記録の版だけ）：どの職種の、どの種類の記録かが、すべてのページの頭に出る。A4 で、ページの数が応答と同じで、アプリの画面は紙に写らない。遅れて届いた応答では、別の患者を開いた画面から刷らない', async ({ browser, page }) => {
  await sameDay(page, 180_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const dietitian = await staffPage(browser, 'dev-dietitian')
  const doctor = await staffPage(browser, 'dev-doctor')
  const m = doctor.page
  await countPrints(m)
  await m.reload()
  const v = await prepareVisit(clerk.page, '架空 印刷太郎', '1960-04-05', uniqueKana())
  const other = await prepareVisit(clerk.page, '架空 別人花子', '1971-08-09', uniqueKana())
  await clerk.close()
  await startExamination(m, v)
  const lines = (what: string) => Array.from({ length: 30 }, (_, i) => `${what}の${i + 1}行目`).join('\n')
  const long: Soap = { subjective: lines('訴え'), objective: lines('所見'), assessment: lines('評価'), plan: lines('計画') }
  const nutrition = await finalizedRecord(dietitian.page, v, null, long)
  await dietitian.close()
  const physician = await finalizePhysician(m, v, soap('医師'))

  // 刷る中身がないとき（Ctrl+P）：画面を紙に写さない。印刷の窓を開いたままでも同じ
  await openVersion(m, v, physician.recordId)
  let dialog = await openWindow(m)
  await m.emulateMedia({ media: 'print' })
  expect(await seen(m), '刷る中身がないのに、患者の氏名が紙に写る').not.toContain(squeeze(v.name))
  await expect(m.locator('#root')).toBeHidden()
  await m.emulateMedia({ media: null })

  for (const [recordId, title] of [[physician.recordId, '診察の記録（医師）'], [nutrition.recordId, '栄養指導の記録（管理栄養士）']] as const) {
    if (recordId !== physician.recordId) {
      await openVersion(m, v, recordId)
      dialog = await openWindow(m)
    }
    await choose(dialog, '紹介・情報提供')
    const before = await prints(m)
    const [response] = await Promise.all([m.waitForResponse((r) => r.url().endsWith('/prints') && r.request().method() === 'POST'), button(dialog, '印刷する').click()])
    expect(response.status()).toBe(201)
    const paper = ((await response.json()) as { paper: { pageCount: number; pages: (Json & { lines: { text: string }[] })[] } }).paper
    if (recordId === nutrition.recordId) expect(paper.pageCount, '場面が2枚以上になっていない').toBeGreaterThan(1)
    await expect.poll(() => prints(m), { message: '印刷の画面を1回開く' }).toBe(before + 1)

    await m.emulateMedia({ media: 'print' })
    await expect.poll(async () => (await seen(m)).split(squeeze(title)).length - 1, { message: `${title}：題が全部のページに出る` }).toBe(paper.pageCount)
    const text = await seen(m)
    for (const p of paper.pages) for (const words of [p.pageText, p.issuedText, p.referenceText, p.copyText, ...p.lines.map((l) => l.text)]) expect(text, `${title}：紙に「${String(words)}」がない`).toContain(squeeze(String(words)))
    expect(text).toContain(squeeze(v.name))
    await expect(m.locator('#root')).toBeHidden()
    expect(text, 'アプリの画面が紙に写る').not.toMatch(/ログアウト|この版を印刷する|この画面は、渡すための紙ではありません/)
    const pdf = (await m.pdf({ preferCSSPageSize: true })).toString('latin1')
    expect(pdf.match(/\/Type\s*\/Page[^s]/g), `${title}：紙の枚数`).toHaveLength(paper.pageCount)
    const [, width, height] = /\/MediaBox\s*\[\s*0\s+0\s+([\d.]+)\s+([\d.]+)\s*\]/.exec(pdf)!
    expect([Math.round(Number(width)), Math.round(Number(height))], `${title}：A4 縦`).toEqual([595, 842])
    await m.emulateMedia({ media: null })
    await m.evaluate(() => window.dispatchEvent(new Event('afterprint')))
    if (await dialog.isVisible()) await dialog.getByRole('button', { name: /^(やめる|閉じる)$/ }).click()
    await expect(m.getByRole('dialog')).toHaveCount(0)
  }

  // 遅れて届いた応答（本物のサーバーは記録を残している）
  await openVersion(m, v, physician.recordId)
  dialog = await openWindow(m)
  await choose(dialog, '紹介・情報提供')
  let release: () => void = () => undefined
  const gate = new Promise<void>((resolve) => (release = resolve))
  await m.route(/\/prints$/, async (route) => {
    const response = await route.fetch()
    await gate
    await route.fulfill({ response })
  })
  const before = await prints(m)
  const late = m.waitForResponse((r) => r.url().endsWith('/prints'))
  await button(dialog, '印刷する').click()
  await dialog.getByRole('button', { name: /^(やめる|閉じる)$/ }).click()
  await expect(m.getByRole('dialog')).toHaveCount(0)
  await openPatient(m, other)
  release()
  await late
  await expect(m.getByText(/画面に出しませんでした/)).toBeVisible()
  expect(await prints(m), '別の患者を開いた後に刷った').toBe(before)
  await expect(m.getByRole('region', { name: '開いている患者' })).toContainText(other.number)
  expect(await seen(m)).not.toContain(squeeze(v.name))
  await m.emulateMedia({ media: 'print' })
  expect(await seen(m)).not.toMatch(new RegExp(`${squeeze(v.name)}|${squeeze(other.name)}`))
  await doctor.close()
})

test('DOC-V26：4欄が長く、同じ検体かもしれない別の報告で取消があった引用が O 欄の最後にあり、氏名とカナが長い患者でも、印刷の窓を開いた直後に、知らせの1行・患者・［やめる］・［印刷する］が送らずに見える（1366×768 と 1366×660）', async ({ browser, page }) => {
  await sameDay(page, 120_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const doctor = await staffPage(browser, 'dev-doctor')
  const m = doctor.page
  const v = await prepareLongPatient(clerk.page)
  await clerk.close()
  await startExamination(m, v)
  const many = (what: string) => `${what}の長い文。`.repeat(80)
  const r = await finalizePhysician(m, v, { subjective: many('訴え'), objective: many('所見'), assessment: many('評価'), plan: many('計画') })
  const quote = (n: number, itemName: string, same: boolean) => ({
    quotationId: crypto.randomUUID(), section: 'objective', position: n, sourceKind: 'lab_result', sourceId: crypto.randomUUID(), itemName, value: '7.4', unit: '%', measuredAt: null, collectedOn: '2026-11-20', recordedBy: null, sourceName: '架空検査センター',
    reportId: crypto.randomUUID(), linkNo: 1, preinterviewId: null, preinterviewVersionId: null, preinterviewEncounterId: null, standardKind: null, sameEncounter: null, quotedAt: '2026-12-10T01:00:00Z', sourceState: 'current', blockedCorrection: false, currentSourceId: null,
    sameSpecimenUnlinkExists: same,
  })
  await m.route(new RegExp(`/api/records/${r.recordId}/versions/${r.versionId}(\\?|$)`), async (route) => {
    const response = await route.fetch()
    await route.fulfill({ response, json: { ...((await response.json()) as Json), quotations: [...['LDL', '中性脂肪', '空腹時血糖', 'AST', 'ALT'].map((x, i) => quote(i + 1, x, false)), quote(6, 'HbA1c', true)] } })
  })
  for (const size of SIZES) {
    await m.setViewportSize(size)
    await openVersion(m, v, r.recordId)
    const dialog = await openWindow(m)
    const notice = dialog.getByText(/印刷の前に読む知らせが1件あります（HbA1c\s*採取 2026\/11\/20）。/)
    await expect(notice).toHaveCount(1)
    const items: [string, Locator][] = [
      ['患者の氏名', dialog.getByText(v.name).first()], ['患者番号', dialog.getByText(v.number).first()], ['知らせの1行', notice],
      ['［やめる］', button(dialog, 'やめる')], ['［印刷する］', button(dialog, '印刷する')],
    ]
    await expectSeen(`${size.width}×${size.height} 開いた直後 `, items)
    // 結果が分からない知らせが出ても、患者とボタンが残る
    await m.route(/\/prints$/, (route) => route.abort('connectionfailed'))
    await choose(dialog, '紹介・情報提供')
    await button(dialog, '印刷する').click()
    const unknown = dialog.getByText(/印刷の記録ができたか分かりません。/)
    await expect(unknown).toBeVisible()
    await expectSeen(`${size.width}×${size.height} 結果が分からない間 `, [...items.slice(0, 2), ['分からないという知らせ', unknown], ['［もう一度試す］', button(dialog, 'もう一度試す')], ['閉じるボタン', dialog.getByRole('button', { name: /^(やめる|閉じる)$/ })]])
    await m.unroute(/\/prints$/)
    await dialog.getByRole('button', { name: /^(やめる|閉じる)$/ }).click()
    await expect(m.getByRole('dialog')).toHaveCount(0)
  }
  await doctor.close()
})

test('DOC-V27・LI-V22（確かめの窓。一覧の応答は差し替え）：理由500字・載せた版6件・残っている報告2件でも、開いた直後と送信に失敗した後に、患者・「元に戻せません」・渡した紙と写しの文・［やめる］・［記録する］が見え、版の並びは区画の中を送って読める（1366×768 と 1366×660）', async ({ browser }) => {
  const doctor = await staffPage(browser, 'dev-doctor')
  const m = doctor.page
  const by = { staffId: crypto.randomUUID(), displayName: '架空 一郎' }
  const doc = (kind: string, n: number, over: Json): Json => ({ documentId: crypto.randomUUID(), kind, versionNumber: n, finalizedBy: by, isCurrent: true, cancelled: false, draft: false, handoutPrinted: true, handedOver: false, lastHandedOverOn: null, copies: [], ...over })
  const rec = (day: string, printed: string): Json => ({ recordId: crypto.randomUUID(), versionId: crypto.randomUUID(), versionNumber: 1, recordType: 'physician_soap', serviceDate: day, finalizedBy: by, isCurrent: true, voided: false, copies: [{ purpose: 'referral', lastPrintedOn: printed, myLastPrintedOn: printed }] })
  const remaining = (accessionNo: string): Json => ({
    reportId: crypto.randomUUID(), linkNo: 1, sourceName: '架空検査センター', accessionNo, collectedOn: '2026-12-09', sameCollectedOn: true, sameOrder: false, method: 'auto', linkedAt: '2026-12-11T05:00:00Z', reviewState: 'reviewed', reviewedByMe: true, concernsMe: true, toldPatient: true,
    documentVersions: [doc('referral', 1, { copies: [{ purpose: 'referral', lastPrintedOn: '2026-12-18' }] })], recordVersions: [rec('2026-12-05', '2026-12-14')],
  })
  const notice: Json = {
    patientId: crypto.randomUUID(), patientNumber: '9999901', name: '架空 長名前春子左衛門尉子', nameKana: 'カクウ ナガナマエハルコザエモンノジョウコ', birthDate: '1958-03-14', age: 68, sex: 'female', hasSameKana: true, hasActiveIdentityLink: false,
    reportId: crypto.randomUUID(), linkNo: 1, collectedOn: '2026-12-09', itemNames: ['HbA1c', 'LDLコレステロール'], reviewedAt: null, unlinkedAt: '2026-12-21T06:30:00Z', unlinkedBy: { staffId: crypto.randomUUID(), displayName: '架空 美咲' }, unlinkReason: '架空の取消の理由。'.repeat(60).slice(0, 500),
    basis: 'this-report', myInvolvement: ['reviewed-or-instructed', 'record-printed'], nowLinkedToThisPatient: true, remaining: [remaining('SPC-4102'), remaining('SPC-4103')], followUps: [],
    documentVersions: [
      doc('care_plan', 1, { handedOver: true, lastHandedOverOn: '2026-12-17' }), doc('care_plan', 2, {}), doc('referral', 1, { isCurrent: false, copies: [{ purpose: 'referral', lastPrintedOn: '2026-12-18' }] }),
      doc('referral', 2, { handedOver: true, lastHandedOverOn: '2026-12-15', copies: [{ purpose: 'other', lastPrintedOn: '2026-12-19' }] }),
    ],
    recordVersions: [rec('2026-12-10', '2026-12-18'), rec('2026-12-03', '2026-12-16')],
  }
  await m.route(/\/api\/lab-reviews\/pending\/count/, (route) => route.fulfill({ json: { mine: 0, all: 0, reviewerInactive: 0, unlinkNotices: 1, blockedCorrectionNotices: 0 } }))
  await m.route(/\/api\/lab-reviews\/pending(\?|$)/, (route) => route.fulfill({ json: { totalCount: 0, urgentCount: 0, highlightAfterDays: null, highlightAfterDaysSource: 'default', items: [], unlinkNotices: [notice], blockedCorrectionNotices: [] } }))
  await m.route(/\/unlink-notices\/ack$/, (route) => route.abort('connectionfailed'))
  await m.reload()
  for (const size of SIZES) {
    const at = `${size.width}×${size.height} `
    await m.setViewportSize(size)
    await button(nav(m), /^知らせ/).first().click()
    await button(main(m), '確かめたと記録する').click()
    const d = m.getByRole('dialog', { name: '結び付けの取消の知らせを確かめたと記録する' })
    const items: [string, Locator][] = [
      ['患者の氏名', d.getByText('架空 長名前春子左衛門尉子').first()], ['「元に戻せません」の文', d.getByText(/記録すると、この知らせは消え、元に戻せません。/)],
      ['渡した紙・写しの文', d.getByText(/渡した紙・写しがあれば、訂正の連絡が要るかを判断してから記録してください。/)], ['［やめる］', button(d, 'やめる')], ['［記録する］', button(d, '記録する')],
    ]
    await expectSeen(`${at}開いた直後 `, items)
    const region = d.getByRole('region', { name: '確かめる知らせ' })
    for (const words of [/患者に渡した（最後 2026\/12\/17）/, /写しを刷った（紹介・情報提供\s*最後 2026\/12\/18、あなたは 2026\/12\/18）/]) {
      const line = region.getByText(words).first()
      await line.scrollIntoViewIfNeeded()
      await expectSeen(`${at}版の行 `, [[String(words), line]])
    }
    await button(d, '記録する').click()
    const failed = d.getByText(/記録できたか分かりません/)
    await expect(failed).toBeVisible()
    await expectSeen(`${at}失敗の後 `, [...items, ['失敗の知らせ', failed]])
    await button(d, 'やめる').click()
    await expect(d).toHaveCount(0)
  }
  await doctor.close()
})

const HINT = '500文字まで。ほかの患者の氏名・患者IDは書かないでください'

/**
 * 訂正の理由の欄：名前の行に注意が出て、折り返さず全部見え、読み上げの名前にも入る。
 * 4欄が、高さ 768 と 660 で、それぞれ least 行以上見える（注意を足す前の画面で測った値。小数の揺れの分だけ下げた）。
 */
async function expectHint(at: string, page: Page, reason: Locator, four: Locator[], least: { 768: number; 660: number }, required = false): Promise<void> {
  await expect(reason).toBeVisible()
  // 先に、開いた直後（面を送らずに）見える行数を2つの大きさで測る
  for (const height of [660, 768] as const) {
    await page.setViewportSize({ width: 1366, height })
    const seenLines = await Promise.all(four.map(visibleLines))
    console.log(`計測 DOC-V29 ${at}1366×${height} 4欄の見える行数 ${seenLines.map((n) => n.toFixed(1)).join('・')}`)
    for (const [i, n] of seenLines.entries()) expect.soft(n, `${at}1366×${height} ${'SOAP'[i]}欄の見える行数`).toBeGreaterThanOrEqual(least[height])
  }
  for (const height of [660, 768] as const) {
    await page.setViewportSize({ width: 1366, height })
    await expectHintAt(`${at}1366×${height} `, page, reason, required)
  }
}
async function expectHintAt(at: string, page: Page, reason: Locator, required: boolean): Promise<void> {
  await expect.soft(reason, `${at}欄の名前に注意がない`).toHaveAccessibleName(new RegExp(`^訂正の理由.*${HINT}`))
  if (required) await expect(reason).toHaveAccessibleName(/必須/)
  const hint = page.getByText(new RegExp(HINT)).first()
  await expect.soft(hint, `${at}注意の文がない`).toBeVisible()
  if ((await hint.count()) === 0) return
  // 欄は面を送った先にあることがある（今と同じ）。欄を見ているときに、注意の全部が見えればよい
  await reason.scrollIntoViewIfNeeded()
  await hint.scrollIntoViewIfNeeded()
  await expectSeen(at, [['注意の文', hint], ['理由の欄', reason]])
  const rows = await hint.evaluate((el) => {
    const range = document.createRange()
    range.selectNodeContents(el)
    // 欄（input・textarea）が名前の要素の中にあるときに数えないよう、文字の行だけを見る
    const walker = document.createTreeWalker(el, NodeFilter.SHOW_TEXT)
    const tops: number[] = []
    for (let n = walker.nextNode(); n !== null; n = walker.nextNode()) {
      range.selectNodeContents(n)
      tops.push(...[...range.getClientRects()].map((r) => r.bottom))
    }
    return Math.max(...tops) - Math.min(...tops)
  })
  expect.soft(rows, `${at}欄の名前が折り返している（行の下端のずれ、px）`).toBeLessThan(10)
}

test('DOC-V29：記録の訂正の理由の欄（診察の記録・追記・栄養指導の記録）の名前の行に、ほかの患者の氏名・患者IDを書かない注意が1行で見え、4欄が注意を足す前と同じだけ見える。取消の窓の文は変わらない（1366×768 と 1366×660。追記は注意の文だけ）', async ({ browser, page }) => {
  await sameDay(page, 180_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const doctor = await staffPage(browser, 'dev-doctor')
  const dietitian = await staffPage(browser, 'dev-dietitian')
  const m = doctor.page
  const d = dietitian.page
  const v = await prepareVisit(clerk.page, '架空 訂正太郎', '1962-05-06', uniqueKana())
  const w = await prepareVisit(clerk.page, '架空 追記花子', '1963-06-07', uniqueKana())
  await clerk.close()
  for (const x of [v, w]) await startExamination(m, x)
  const request = await acceptedRequest(m, d, v, short('架空'))
  await finalizedRecord(d, v, request.id, soap('栄養'))
  await finalizePhysician(m, v, soap('医師'))
  const base = await finalizePhysician(m, w, soap('元'))
  const own = { patientId: w.patientId, encounterId: w.encounterId }
  const added = await apiOk(m, 'POST', `/api/records/${base.recordId}/addenda`, { requestId: crypto.randomUUID(), ...own, baseVersionId: base.versionId })
  const saved = await apiOk(m, 'PUT', `/api/records/${String(added.recordId)}/draft`, { ...own, versionNumber: 1, attemptNumber: 1, expectedRevision: added.revision, ...soap('追記') })
  await apiOk(m, 'POST', `/api/records/${String(added.recordId)}/finalize`, { requestId: crypto.randomUUID(), ...own, versionNumber: 1, attemptNumber: 1, expectedRevision: saved.revision })

  await test.step('取消の窓（診察の記録）：理由の欄の文は変わらない', async () => {
    await openExam(m, v)
    await button(main(m), '取消にする').first().click()
    const dialog = m.getByRole('dialog', { name: '記録を取消にする' })
    await expect(dialog.getByRole('textbox').first()).toBeVisible()
    await expect(dialog).not.toContainText('ほかの患者の氏名')
    await button(dialog, 'やめる').click()
  })
  await test.step('診察の記録', async () => {
    const pane = m.getByRole('region', { name: '記録（SOAP）' })
    await button(pane, '訂正する').click()
    await expectHint('診察の記録：', m, pane.getByLabel(/^訂正の理由/), (['S', 'O', 'A', 'P'] as const).map((x) => field(m, x)), { 768: 3.9, 660: 2.9 })
  })
  await test.step('栄養指導の記録', async () => {
    await openByNav(d, v)
    await button(card(d, '栄養の計画'), '訂正する').click()
    await expectHint('栄養指導の記録：', d, d.getByRole('textbox', { name: /訂正の理由/ }), (['S', 'O', 'A', 'P'] as const).map((x) => field(d, x)), { 768: 4.6, 660: 1.8 }, true)
  })
  await test.step('追記', async () => {
    await openExam(m, w)
    await m.locator('article.addendum').getByRole('button', { name: 'この追記を訂正する' }).click()
    const draft = m.locator('article.addendum-draft')
    await expectHint('追記：', m, draft.getByLabel(/^訂正の理由/), [], { 768: 0, 660: 0 })
  })
  await doctor.close()
  await dietitian.close()
})

// ここから下は、PR #1282 の画面の確認（U1・U3）と動作確認（R2）の直しに、実装者が足した試験。
test('DOC-V21・V26：刷る前の知らせの1行が注意の形（破線の枠と地の色）で出る。窓を閉じた後に届いた印刷の結果の知らせが、同じ患者の過去の記録を下へ送った所から見え、フォーカスを奪わない。マウスで閉じても面が動かず、［この版を印刷する］が見えたまま（1366×768 と 1366×660）', async ({ browser, page }) => {
  await sameDay(page, 120_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const doctor = await staffPage(browser, 'dev-doctor')
  const m = doctor.page
  const v = await prepareLongPatient(clerk.page)
  await clerk.close()
  await startExamination(m, v)
  const many = (what: string) => `${what}の長い文。`.repeat(80)
  const r = await finalizePhysician(m, v, { subjective: many('訴え'), objective: many('所見'), assessment: many('評価'), plan: many('計画') })
  await m.route(new RegExp(`/api/records/${r.recordId}/versions/${r.versionId}(\\?|$)`), async (route) => {
    const response = await route.fetch()
    const quotation = {
      quotationId: crypto.randomUUID(), section: 'objective', position: 1, sourceKind: 'lab_result', sourceId: crypto.randomUUID(), itemName: 'HbA1c', value: '7.4', unit: '%', measuredAt: null, collectedOn: '2026-11-20', recordedBy: null, sourceName: '架空検査センター',
      reportId: crypto.randomUUID(), linkNo: 1, preinterviewId: null, preinterviewVersionId: null, preinterviewEncounterId: null, standardKind: null, sameEncounter: null, quotedAt: '2026-12-10T01:00:00Z', sourceState: 'current', blockedCorrection: false, currentSourceId: null, sameSpecimenUnlinkExists: true,
    }
    await route.fulfill({ response, json: { ...((await response.json()) as Json), quotations: [quotation] } })
  })
  for (const size of SIZES) {
    const at = `${size.width}×${size.height} `
    await m.setViewportSize(size)
    await openVersion(m, v, r.recordId)
    const dialog = await openWindow(m)
    const line = dialog.getByText(/印刷の前に読む知らせが1件あります/)
    await expect(line).toBeVisible()
    const look = await line.evaluate((el) => {
      const s = getComputedStyle(el)
      return { border: [s.borderTopStyle, s.borderRightStyle, s.borderBottomStyle, s.borderLeftStyle], width: parseFloat(s.borderTopWidth), ground: s.backgroundColor, around: getComputedStyle(el.closest('[role="dialog"]')!).backgroundColor }
    })
    expect(look.border, `${at}知らせの1行に破線の枠がない`).toEqual(['dashed', 'dashed', 'dashed', 'dashed'])
    expect(look.width).toBeGreaterThan(0)
    expect(look.ground, `${at}知らせの1行に地の色がない`).not.toBe(look.around)
    expect(look.ground).not.toBe('rgba(0, 0, 0, 0)')

    // 応答（本物のサーバーの 201）を止めたまま窓を閉じ、同じ患者の過去の記録のまま受け取る
    await choose(dialog, '紹介・情報提供')
    let release: () => void = () => undefined
    const gate = new Promise<void>((resolve) => (release = resolve))
    await m.route(/\/prints$/, async (route) => {
      const response = await route.fetch()
      await gate
      await route.fulfill({ response })
    })
    const before = await prints(m)
    const late = m.waitForResponse((x) => x.url().endsWith('/prints'))
    await button(dialog, '印刷する').click()
    await dialog.getByRole('button', { name: '閉じる', exact: true }).click()
    await expect(m.getByRole('dialog')).toHaveCount(0)
    const entry = button(main(m), 'この版を印刷する')
    await expect(entry).toBeFocused()
    expect(await scrolled(entry), `${at}場面：入口のボタンが、面を下へ送った先にない`).toBeGreaterThan(size.height)
    release()
    await late
    const notice = m.getByText(/印刷の窓を閉じたため、記録の版の印刷の結果を画面に出しませんでした。/)
    await expect(notice).toBeVisible()
    await expectSeen(`${at}遅れた結果 `, [['知らせ', notice], ['［この知らせを閉じる］', button(main(m), 'この知らせを閉じる')], ['［この版を印刷する］', entry]])
    await expect(entry).toBeFocused()
    expect(await prints(m)).toBe(before)
    // 面をさらに送っても見えたままで、閉じると消える
    await scrolled(entry, true)
    await expectSeen(`${at}一番下まで送った後 `, [['知らせ', notice]])
    // 刷り直すボタンが見える所へ戻して閉じる。面が一番上へ戻ると、ボタンは画面の外に出る
    await entry.evaluate((el) => el.scrollIntoView({ block: 'center' }))
    await expectSeen(`${at}閉じる前 `, [['知らせ', notice], ['［この版を印刷する］', entry]])
    // click() は、押す前に、留めたボタンの元の位置へ面を送ろうとする。人が押したときの動きを測るため、見えている所をマウスで押す
    const close = (await button(main(m), 'この知らせを閉じる').boundingBox())!
    const y = (await entry.boundingBox())!.y
    await m.mouse.click(close.x + close.width / 2, close.y + close.height / 2)
    await expect(notice).toHaveCount(0)
    await expectSeen(`${at}閉じた後 `, [['［この版を印刷する］', entry]])
    expect(Math.abs((await entry.boundingBox())!.y - y), `${at}閉じた後に、［この版を印刷する］の位置がずれた（px）`).toBeLessThan(5)
    await expect(main(m).getByRole('heading').first(), `${at}閉じた後のフォーカス`).toBeFocused()
    await m.unroute(/\/prints$/)
  }
  await doctor.close()
})
