// 文書の一覧と窓口（DO）の通し試験（#550 の E2b。docs/specs/documents.md 20.6・20.8・20.9・20.13・20.17）。
// 画面の試験（web/src/documents/documents*.test.tsx）は偽のサーバーで動くので、ここでは、本物のサーバーで刷って交付を記録できること、紙（A4）、窓の大きさを確かめる。
// 印刷の画面は開かず、window.print を差し替えて回数だけ数える。紙は印刷用の表示（emulateMedia）と page.pdf() で見る。架空の患者・値だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e documents-counter（CI は ci.yml の e2e）。
import type { Browser, Locator, Page } from '@playwright/test'
import { snap } from './support/album.ts'
import { addTemplate, finalizedPlan, isoToday, sourceIds, type Template } from './support/documents.ts'
import { K_TARGETS } from './support/kTargets.ts'
import { apiOk, button, nav, openPatient, own, prepareLongPatient, prepareVisit, recordBody, sameDay, staffPage, startExamination, suffix, uniqueKana, type Json, type Visit } from './support/nutrition.ts'
import { expect, test } from './support/test.ts'
import { hiddenBecause } from './support/visibleInWindow.ts'

const SIZES = [{ width: 1366, height: 768 }, { width: 1366, height: 660 }] as const
const squeeze = (t: string | null) => (t ?? '').replace(/\s/g, '')
/** 項目ごとに、全部が送らずに見えること。 */
async function expectSeen(at: string, items: [string, Locator][]): Promise<void> {
  for (const [name, target] of items) {
    await expect(target.first(), `${at}${name} がない`).toBeVisible()
    expect.soft(await hiddenBecause(target.first()), `${at}${name} の全部が見えない`).toBeNull()
  }
}
const PRINT = '内容を確かめて印刷する'
const HANDOVER = '交付を記録する'

const place = (page: Page) => button(nav(page), /^文書/)
const list = (page: Page) => page.getByRole('region', { name: 'この患者の文書' })
const detail = (page: Page) => page.getByRole('region', { name: '選んだ文書' })
const printWindow = (page: Page) => page.getByRole('dialog', { name: /を印刷する$/ })
const handoverWindow = (page: Page) => page.getByRole('dialog', { name: /の交付を記録する$/ })

const countPrints = (page: Page) =>
  page.addInitScript(() => {
    const w = window as unknown as { zeroPrints: number }
    w.zeroPrints = 0
    window.print = () => {
      w.zeroPrints += 1
    }
  })
const prints = (page: Page) => page.evaluate(() => (window as unknown as { zeroPrints: number }).zeroPrints)
const closePrint = (page: Page) => page.evaluate(() => window.dispatchEvent(new Event('afterprint')))
/** 今の表示（画面・印刷）で見えている文字。 */
const seen = async (page: Page) => squeeze(await page.evaluate(() => document.body.innerText))

/** 様式を1つ足し、医師が受付の診察を始め、療養計画書を1つ確定したところまで。 */
async function finalized(browser: Browser, make: (clerk: Page) => Promise<Visit>, goal: string, behavior = '架空の行動の目標'): Promise<{ v: Visit; doctor: Awaited<ReturnType<typeof staffPage>>; template: Template; documentId: string; versionId: string }> {
  const [admin, clerk, doctor] = [await staffPage(browser, 'dev-admin'), await staffPage(browser, 'dev-clerk'), await staffPage(browser, 'dev-doctor')]
  const code = `C${suffix()}`
  await apiOk(admin.page, 'POST', '/api/admin/lab-result-sources', { code, name: `架空検査センター ${code}`, format: 'zero-fictional-v1', active: true })
  const template = await addTemplate(admin.page, (await sourceIds(admin.page))[0]!)
  const v = await make(clerk.page)
  await admin.close()
  await clerk.close()
  await startExamination(doctor.page, v)
  return { v, doctor, template, ...(await finalizedPlan(doctor.page, v, template, goal, behavior)) }
}
async function openCounter(page: Page, v: Visit): Promise<void> {
  await openPatient(page, v)
  await place(page).click()
  await expect(list(page)).toBeVisible()
}
/** ［印刷する］を押し、応答の紙を返す。 */
async function runPrint(page: Page): Promise<{ pageCount: number; pages: (Json & { lines: { label: string; text: string }[] })[] }> {
  const [response] = await Promise.all([page.waitForResponse((r) => r.url().endsWith('/prints') && r.request().method() === 'POST'), button(printWindow(page), '印刷する').click()])
  expect(response.status()).toBe(201)
  return ((await response.json()) as { paper: { pageCount: number; pages: (Json & { lines: { label: string; text: string }[] })[] } }).paper
}
/** 医師が訂正の第2版を確定したところまで（API）。weight なら、予診の体重を候補から差し込む。 */
async function secondVersion(doctor: Page, v: Visit, documentId: string, baseVersionId: string, goal = '架空の直した目標', weight = false): Promise<string> {
  const started = await apiOk(doctor, 'POST', `/api/documents/${documentId}/corrections`, { ...own(v), requestId: crypto.randomUUID(), baseVersionId })
  const numbers = { ...own(v), versionNumber: started.versionNumber, attemptNumber: started.attemptNumber }
  const empty = (fieldKey: string) => ({ fieldKey, value: null, valueDate: null, source: null })
  const source = async () => {
    const { fields } = (await apiOk(doctor, 'GET', `/api/documents/${documentId}/source-candidates?patientId=${v.patientId}&encounterId=${v.encounterId}`)) as { fields: { fieldKey: string; candidates: Json[] }[] }
    const { sourceKind, sourceId, source2Id } = fields.find((f) => f.fieldKey === 'weight')!.candidates[0]!
    return { sourceKind, sourceId, source2Id }
  }
  const saved = await apiOk(doctor, 'PUT', `/api/documents/${documentId}/draft`, {
    ...numbers, expectedRevision: started.revision, entryDate: isoToday(), planRound: { kind: 'initial', number: null }, correctionReason: '架空の書き誤り',
    fields: [{ fieldKey: 'main_disease', selected: [] }, { ...empty('weight'), source: weight ? await source() : null }, empty('hba1c'), { fieldKey: 'goal', text: goal }, { fieldKey: 'behavior_goal', text: '' }, { fieldKey: 'achievement', text: '架空の最後の欄' }],
  })
  return String((await apiOk(doctor, 'POST', `/api/documents/${documentId}/finalize`, { ...numbers, requestId: crypto.randomUUID(), expectedRevision: saved.revision, acknowledged: [] })).versionId)
}
/** 窓の患者の枠の項目（V-47。氏名・患者ID・生年月日と年齢）。紙の中身にも同じ値が出るので、枠の中だけを見る。birth は「1958/03/14」の形。 */
const patientOf = (dialog: Locator, name: string, number: string, birth: string): [string, Locator][] => {
  const frame = dialog.locator('[data-part="dialog-patient"]')
  return [['患者の氏名', frame.getByText(name)], ['患者番号', frame.getByText(number)], ['生年月日と年齢', frame.getByText(new RegExp(`^${birth}（満\\d+歳）$`))]]
}
/** prepareLongPatient の患者の生年月日。 */
const LONG_BIRTH = '1958/03/14'
const buttonsOf = (dialog: Locator, cancel: RegExp, action: string): [string, Locator][] => [['やめる側のボタン', dialog.getByRole('button', { name: cancel })], [`［${action}］`, button(dialog, action)]]

test('DOC-V8・V11・V14・K-33（HZ-588・HZ-590・HZ-592 のうち、この流れだけ）：医事職員が左の列の件数から文書を開き、内容を確かめて A4 で刷り、渡し方を選んで交付を記録すると、未交付の件数が消える。画面は紙に写らず、刷った中身は残らない', async ({ browser, page }) => {
  await sameDay(page, 180_000)
  const { v, doctor } = await finalized(browser, (clerk) => prepareVisit(clerk, '架空 交付花子', '1959-08-07', uniqueKana()), '架空の目標の文')
  await doctor.close()
  const clerk = await staffPage(browser, 'dev-clerk')
  const m = clerk.page
  await countPrints(m)
  await m.reload()
  await expect(nav(m)).toBeVisible()
  await openPatient(m, v)
  await expect(place(m)).toContainText('未交付 1')

  let operations = 0
  const act = async (target: Locator) => {
    operations += 1
    await target.click()
  }
  await act(place(m))
  await expect(list(m)).toContainText('未交付')
  await expect(detail(m)).toContainText('架空の目標の文') // 本日の未交付が1件だけなので、選んだ状態で開く（20.6）
  await snap(m, 'documents-counter')
  await act(button(m, PRINT))
  await expect(printWindow(m)).toContainText(v.name)
  await expect(printWindow(m)).toContainText('A4 で1枚')

  // 刷る中身がないとき（Ctrl+P）：窓を開いたままでも、画面を紙に写さない
  await m.emulateMedia({ media: 'print' })
  expect(await seen(m), '刷る中身がないのに、患者の氏名が紙に写る').not.toContain(squeeze(v.name))
  await m.emulateMedia({ media: null })
  await snap(m, 'document-print-window')

  operations += 1
  const paper = await runPrint(m)
  await expect.poll(() => prints(m), { message: '印刷の画面を1回開く' }).toBe(1)
  await m.emulateMedia({ media: 'print' })
  const text = await seen(m)
  for (const p of paper.pages) for (const words of [p.pageText, p.issuedText, p.referenceText, ...p.lines.map((l) => l.text)]) expect(text, `紙に「${String(words)}」がない`).toContain(squeeze(String(words)))
  expect(text).toContain(squeeze(v.name))
  await expect(m.locator('#root')).toBeHidden()
  expect(text, 'アプリの画面が紙に写る').not.toMatch(/ログアウト|内容を確かめて印刷する|この画面は、渡すための紙ではありません/)
  const pdf = (await m.pdf({ preferCSSPageSize: true })).toString('latin1')
  expect(pdf.match(/\/Type\s*\/Page[^s]/g), '紙の枚数').toHaveLength(paper.pageCount)
  const [, width, height] = /\/MediaBox\s*\[\s*0\s+0\s+([\d.]+)\s+([\d.]+)\s*\]/.exec(pdf)!
  expect([Math.round(Number(width)), Math.round(Number(height))], 'A4 縦').toEqual([595, 842])
  await m.emulateMedia({ media: null })

  // 印刷の画面を閉じると、交付の記録の窓へ進む。刷った中身は残らない
  operations += 1
  await closePrint(m)
  const dialog = handoverWindow(m)
  await expect(dialog).toBeVisible()
  await expect(m.locator('#document-print')).toBeEmpty()
  await expect(dialog.getByRole('radio', { checked: true })).toHaveCount(0)
  await expect(button(dialog, HANDOVER)).toBeDisabled()
  await snap(m, 'document-handover-window')
  await act(dialog.getByRole('radio', { name: '窓口で手渡し' }))
  await act(button(dialog, HANDOVER))
  await expect(m.locator('[data-focus="notice"]')).toContainText('交付を記録しました')
  await expect(m.locator('[data-focus="notice"]')).toBeFocused()
  expect(operations, '操作の数').toBeLessThanOrEqual(K_TARGETS.find((k) => k.id === 'K-33')!.operations)
  await expect(list(m)).toContainText('交付済み')
  await expect(place(m)).not.toContainText('未交付')
  expect(await prints(m)).toBe(1)
  await clerk.close()
})

test('DOC-V6・V10・V11（HZ-104・HZ-588・HZ-590 のうち、この流れだけ）：氏名とカナが長い患者で刷った後に氏名が訂正されると、交付の窓に2つの氏名が出て、確かめるまで記録できない。窓の患者と2つのボタンは送らずに見える。医師が訂正を始めると、交付は断られ「渡さないでください」が出る', async ({ browser, page }) => {
  await sameDay(page, 180_000)
  const { v, doctor, documentId, versionId } = await finalized(browser, prepareLongPatient, '架空の長い目標の文。'.repeat(40), '架空の長い行動の文。'.repeat(40))
  const clerk = await staffPage(browser, 'dev-clerk')
  const m = clerk.page
  await countPrints(m)
  await m.reload()
  await expect(nav(m)).toBeVisible()
  await openCounter(m, v)
  await expect(detail(m)).toContainText('架空の長い目標の文')
  for (const size of SIZES) {
    await m.setViewportSize(size)
    await expectSeen(`文書の一覧 ${size.height}：`, [['見出しの患者', m.getByRole('heading', { level: 1 })], [`［${PRINT}］`, button(m, PRINT)], [`［${HANDOVER}］`, button(m, HANDOVER)]])
  }
  await button(m, PRINT).click()
  for (const size of SIZES) {
    await m.setViewportSize(size)
    await expectSeen(`印刷の窓 ${size.height}：`, [...patientOf(printWindow(m), v.name, v.number, LONG_BIRTH), ...buttonsOf(printWindow(m), /^やめる$/, '印刷する')])
  }
  const paper = await runPrint(m)

  // V15（この場面だけ）：紙のすべてのページの中身が、紙の右の端と下の端の中に収まる
  await m.emulateMedia({ media: 'print' })
  const outside = await m.locator('#document-print').evaluate((root) =>
    [...root.children].flatMap((sheet) => {
      const s = sheet.getBoundingClientRect()
      return [...sheet.querySelectorAll<HTMLElement>('*')].filter((e) => {
        const r = e.getBoundingClientRect()
        return r.width > 0 && (r.right > s.right + 1 || r.bottom > s.bottom + 1 || e.scrollWidth > e.clientWidth + 1 && getComputedStyle(e).overflowX === 'hidden')
      }).map((e) => (e.textContent ?? '').slice(0, 30))
    }),
  )
  expect(outside, '紙からはみ出した・切れた中身').toEqual([])
  const pdf = (await m.pdf({ preferCSSPageSize: true })).toString('latin1')
  expect(pdf.match(/\/Type\s*\/Page[^s]/g), '紙の枚数').toHaveLength(paper.pageCount)
  await m.emulateMedia({ media: null })
  await closePrint(m)
  await expect(handoverWindow(m)).toBeVisible()
  // V-07：印刷から続けて開いた窓（紙が出たかを確かめる段と、もう一度印刷するボタンがある）。帯から開く窓とは段の数が違う
  for (const size of [...SIZES, { width: 1920, height: 1080 }]) {
    await m.setViewportSize(size)
    const d = handoverWindow(m)
    await expectSeen(`刷った直後の交付の窓 ${size.width}×${size.height}：`, [...patientOf(d, v.name, v.number, LONG_BIRTH), ['［紙が出なかった（もう一度印刷する）］', button(d, '紙が出なかった（もう一度印刷する）')], ...buttonsOf(d, /^まだ渡さない（閉じる）$/, HANDOVER)])
  }
  await m.setViewportSize(SIZES[0])
  await snap(m, 'document-handover-after-print')
  await button(handoverWindow(m), 'まだ渡さない（閉じる）').click()

  // 見出しの［読み直す］をキーボードで押しても、フォーカスが body に落ちない（UI-7-6）
  const reread = button(m, '読み直す').first()
  await reread.focus()
  const [again] = await Promise.all([m.waitForResponse((r) => new RegExp(`/patients/${v.patientId}/documents(\\?|$)`).test(r.url())), m.keyboard.press('Enter')])
  expect(again.status()).toBe(200)
  await expect(reread).toBeFocused()

  // 「未交付」は太い実線、枠の強さがほかの印と違う（UI-4-2・VD-1-3）
  const border = (text: string) => list(m).getByText(text, { exact: true }).first().evaluate((e) => `${getComputedStyle(e).borderTopWidth} ${getComputedStyle(e).borderTopStyle}`)
  expect(await border('未交付')).toBe('2px solid')

  // 刷った後に氏名が訂正された（DOC-V10 の (b)）
  const now = await apiOk(m, 'GET', `/api/patients/${v.patientId}`)
  const renamed = '架空 改姓春子左衛門尉子'
  await apiOk(m, 'POST', `/api/patients/${v.patientId}/demographics-versions`, {
    expectedVersionId: (now.demographicsVersion as Json).versionId, reason: '架空の改姓', name: renamed, nameKana: now.nameKana, birthDate: now.birthDate, sex: now.sex, postalCode: now.postalCode, address: now.address, phone: now.phone,
  })
  await openCounter(m, v)
  await button(m, HANDOVER).click()
  const dialog = handoverWindow(m)
  const change = dialog.getByRole('checkbox', { name: /^紙の氏名が前のものであること/ })
  await expect(change).not.toBeChecked()
  await expect(dialog.getByRole('table')).toContainText(squeeze(renamed).slice(2))
  await dialog.getByRole('radio', { name: '窓口で手渡し' }).check()
  await expect(button(dialog, HANDOVER)).toBeDisabled()
  for (const size of SIZES) {
    await m.setViewportSize(size)
    await expectSeen(`交付の窓 ${size.height}：`, [...patientOf(dialog, renamed, v.number, LONG_BIRTH), ['記録できない理由', dialog.getByText(/^記録できない理由：/)], ...buttonsOf(dialog, /^まだ渡さない（閉じる）$/, HANDOVER)])
  }
  await snap(m, 'document-handover-renamed')
  await change.check()

  // 窓を開いた後に、医師が訂正を始めた：断られ、この紙を渡さないよう書く（HZ-590）
  await apiOk(doctor.page, 'POST', `/api/documents/${documentId}/corrections`, { ...own(v), requestId: crypto.randomUUID(), baseVersionId: versionId })
  await button(dialog, HANDOVER).click()
  await expect(dialog).toContainText('渡さないでください')
  await expect(button(dialog, HANDOVER)).toHaveCount(0)
  await expect(dialog.getByRole('button')).toHaveCount(1)
  await snap(m, 'document-handover-stopped')
  await button(dialog, '閉じる').click()
  await expect(button(m, PRINT)).toHaveAttribute('aria-disabled', 'true')
  await expect.poll(() => m.evaluate(() => document.activeElement === document.body), { message: '窓を閉じた後のフォーカスが body にある' }).toBe(false)
  await expect(list(m)).toContainText('渡せない：訂正中')
  expect(await border('渡せない：訂正中'), '「未交付」と同じ枠で並ぶ').toBe('2px dashed')
  await expect(place(m)).toHaveText('文書（未交付 1）') // 未交付の版の訂正中は、書いている途中に数えない（6.10）
  await doctor.close()
  await clerk.close()
})

test('DOC-V6・V13(a)（HZ-006・HZ-105 のうち、この流れだけ）：医師の訂正・取消の窓で患者と2つのボタンが見え、訂正を確定すると第2版に替わる。印刷の応答が遅れている間に別の患者を開くと、前の患者の紙は出ない', async ({ browser, page }) => {
  await sameDay(page, 180_000)
  const kana = uniqueKana()
  const { v, doctor, documentId } = await finalized(browser, (clerk) => prepareVisit(clerk, '架空 訂正花子', '1955-06-07', kana), '架空の目標の文')
  const desk = await staffPage(browser, 'dev-clerk')
  const same = await prepareVisit(desk.page, '架空 訂正華子', '1966-07-08', kana)
  await desk.close()
  const m = doctor.page
  await countPrints(m)
  await m.reload()
  await expect(nav(m)).toBeVisible()
  await openCounter(m, v)
  await expect(detail(m)).toContainText('架空の目標の文')
  await snap(m, 'documents-physician')

  // 取消の窓（やめる）
  await button(m, '取消にする').click()
  const cancel = m.getByRole('dialog')
  for (const size of SIZES) {
    await m.setViewportSize(size)
    await expectSeen(`取消の窓 ${size.height}：`, [...patientOf(cancel, v.name, v.number, '1955/06/07'), ...buttonsOf(cancel, /^やめる$/, '取消にする')])
  }
  await snap(m, 'document-cancel-window')
  await button(cancel, 'やめる').click()

  // 訂正を始め、書く画面で理由と文を直して確定する
  await button(m, '訂正を始める').click()
  const correct = m.getByRole('dialog')
  await expect(correct).toContainText('今の版（第1版）を印刷・交付できません')
  for (const size of SIZES) {
    await m.setViewportSize(size)
    await expectSeen(`訂正の窓 ${size.height}：`, [...patientOf(correct, v.name, v.number, '1955/06/07'), ...buttonsOf(correct, /^やめる$/, '訂正を始める')])
  }
  await correct.getByRole('button', { name: /^訂正を始める$/ }).click()
  const sheet = m.getByRole('region', { name: '文書の欄' })
  await expect(sheet).toBeVisible()
  await sheet.getByLabel(/^訂正の理由/).fill('架空の書き誤り')
  await sheet.getByLabel('達成の目標').fill('架空の直した目標')
  await button(m, '内容を確かめて確定する').click()
  const finalize = m.getByRole('dialog')
  await expect(finalize).toContainText('架空の書き誤り')
  await expect(finalize).toContainText('架空の直した目標')
  for (const size of SIZES) {
    await m.setViewportSize(size)
    await expectSeen(`訂正の版の確定の窓 ${size.height}：`, [...patientOf(finalize, v.name, v.number, '1955/06/07'), ...buttonsOf(finalize, /^やめる$/, '確定する')])
  }
  await snap(m, 'document-correction-finalize')
  await button(finalize, '確定する').click()
  await expect(m.locator('[data-focus="notice"]')).toContainText('第2版を確定しました')
  await expect(detail(m)).toContainText('架空の直した目標')
  await expect(list(m)).toContainText('訂正済み（第2版に置き換え）')
  const read = await apiOk(m, 'GET', `/api/documents/${documentId}?patientId=${v.patientId}&encounterId=${v.encounterId}`)
  expect((read.version as Json).versionNumber).toBe(2)

  // 印刷の応答を待つ間に、同じ読みの別の患者を開く
  await button(m, PRINT).click()
  let release: () => void = () => undefined
  const gate = new Promise<void>((resolve) => (release = resolve))
  let held = 0
  await m.route(/\/prints$/, async (route) => {
    const response = await route.fetch()
    held += 1
    await gate
    await route.fulfill({ response }).catch(() => undefined)
  })
  await button(printWindow(m), '印刷する').click()
  await expect.poll(() => held, { message: '印刷の記録' }).toBe(1)
  await button(printWindow(m), '閉じる').click()
  await openPatient(m, same)
  release()
  await expect.poll(async () => await seen(m)).toContain(squeeze(same.name))
  await m.waitForTimeout(500) // 遅れた応答が当たるなら、この間に紙が出る
  expect(await prints(m), '別の患者を開いた画面から刷った').toBe(0)
  await expect(m.locator('#document-print')).toBeEmpty()
  await expect(m.getByRole('dialog')).toHaveCount(0)
  await doctor.close()
})

test('DOC-V12・V13（HZ-589・HZ-590・HZ-592 のうち、この流れだけ）：交付の応答が失われている間に、医師が訂正の第2版を確定した。確かめ直すと「記録済み」でも、手元の第1版の紙を渡さないよう書き、一覧から選び直させる。確かめを待つ間も「渡さないで」が見えたまま', async ({ browser, page }) => {
  await sameDay(page, 180_000)
  const { v, doctor, documentId, versionId } = await finalized(browser, prepareLongPatient, '架空の目標の文')
  const clerk = await staffPage(browser, 'dev-clerk')
  const m = clerk.page
  await countPrints(m)
  await m.reload()
  await expect(nav(m)).toBeVisible()
  await openCounter(m, v)
  await button(m, PRINT).click()
  await runPrint(m)
  await expect.poll(() => prints(m), { message: '印刷の画面を1回開く' }).toBe(1)
  await closePrint(m)
  const dialog = handoverWindow(m)
  await dialog.getByRole('radio', { name: '窓口で手渡し' }).check()

  // サーバーには記録され、応答だけが届かない
  await m.route(/\/handovers$/, async (route) => {
    await route.fetch()
    await route.abort()
  })
  await button(dialog, HANDOVER).click()
  await expect(dialog).toContainText('記録できたか分かりません。確かめるまで紙を渡さないでください。')
  await m.unroute(/\/handovers$/)

  // その間に、医師が訂正の第2版を確定した
  await secondVersion(doctor.page, v, documentId, versionId)
  await doctor.close()

  // 確かめ直す。文書の読み直しを待つ間も「渡さないで」を出したまま
  let release: () => void = () => undefined
  const gate = new Promise<void>((resolve) => (release = resolve))
  const detailUrl = new RegExp(`/api/documents/${documentId}\\?`)
  await m.route(detailUrl, async (route) => {
    await gate
    await route.continue()
  })
  await button(dialog, '記録されたか確かめる').click()
  const notice = m.locator('[data-focus="notice"]')
  await expect(notice).toContainText('今も渡してよいかを確かめています。確かめるまで紙を渡さないでください。')
  await expect(notice).toContainText('療養計画書')
  for (const size of SIZES) {
    await m.setViewportSize(size)
    await expectSeen(`確かめを待つ間 ${size.height}：`, [['知らせ', notice]])
  }
  await snap(m, 'documents-verify-waiting')
  release()
  await expect(notice).toContainText('第1版の交付は記録されていますが、紙を渡さないでください。新しい版（第2版）があります。一覧から選び直してください。')
  await expect(m.locator('main')).not.toContainText('紙を患者に渡してください')
  for (const size of SIZES) {
    await m.setViewportSize(size)
    await expectSeen(`版が替わっていた ${size.height}：`, [['知らせ', notice]])
  }
  await expect(detail(m)).toContainText('左の一覧から文書を選んでください。')
  for (const name of [PRINT, HANDOVER]) await expect(button(m, name)).toHaveAttribute('aria-disabled', 'true')
  await expect.poll(() => m.evaluate(() => document.activeElement === document.body), { message: 'フォーカスが body にある' }).toBe(false)
  await expect(list(m)).toContainText('交付後に訂正')
  await snap(m, 'documents-verify-replaced')
  await clerk.close()
})

test('DOC-V6・V-47（HZ-589 のうち、この窓だけ）：渡した第2版の取消の窓で、知らせがどの組で重なっても、開いた直後・取消にしている間・結果が分からない間に、患者（氏名・患者ID・生年月日と年齢）・渡した日・理由の欄・2つのボタンが送らずに見え、取り消す内容を最後まで読める', async ({ browser, page }) => {
  await sameDay(page, 240_000)
  const { v, doctor, documentId, versionId } = await finalized(browser, prepareLongPatient, '架空の目標の文')
  const nurse = await staffPage(browser, 'dev-nurse')
  await recordBody(nurse.page, v, { body_height: '158.0', body_weight: '64.2' })
  await nurse.close()
  const m = doctor.page
  const second = await secondVersion(m, v, documentId, versionId, '架空の長い目標の文。'.repeat(40), true)
  const { methods } = (await apiOk(m, 'GET', '/api/document-handover-methods')) as { methods: { methodId: string; active: boolean }[] }
  await apiOk(m, 'POST', `/api/documents/${documentId}/handovers`, { ...own(v), requestId: crypto.randomUUID(), versionId: second, methodId: methods.find((x) => x.active)!.methodId, handoverEncounterId: v.encounterId, notPrintedAcknowledged: true })
  await openCounter(m, v)
  await button(list(m), '療養計画書').click()
  await expect(detail(m)).toContainText('64.2')

  // 「別の患者の値だった」は、本物の応答の出所の状態だけを替えて作る。一覧の失敗と、取消の応答が届かないことも、ここで作る
  const [listUrl, detailUrl, cancelUrl] = [new RegExp(`/patients/${v.patientId}/documents(\\?|$)`), new RegExp(`/api/documents/${documentId}\\?`), /\/cancellation$/]
  const HANDED = /に渡しています。取消にしても、渡した紙は戻りません。/
  const OTHERS = '別の患者の値が載っていました。渡した相手への連絡が要るかを決めてください。'
  const UNREAD = '前の版を渡したかを確かめられません（文書の一覧を読み込めませんでした）。渡していれば、取消にしても、渡した紙は戻りません。'
  const UNKNOWN = '取消にできたか分かりません。もう一度押すと、同じ操作として確かめます。'
  const window = m.getByRole('dialog', { name: /を取消にする$/ })
  const content = window.getByRole('region', { name: '取消にする内容' })
  for (const [name, others, unread] of [['渡した＋一覧を読めない', false, true], ['渡した＋別の患者の値', true, false], ['渡した＋別の患者の値＋一覧を読めない', true, true]] as const) {
    if (others)
      await m.route(detailUrl, async (route) => {
        const response = await route.fetch()
        const json = (await response.json()) as { version: { fields: { fieldKey: string; source: Json | null }[] } }
        json.version.fields.find((f) => f.fieldKey === 'weight')!.source!.sourceState = 'unlinked'
        await route.fulfill({ response, json })
      })
    if (unread) await m.route(listUrl, (route) => route.fulfill({ status: 500, body: '' }))
    let release: () => void = () => undefined
    const gate = new Promise<void>((resolve) => (release = resolve))
    await m.route(cancelUrl, async (route) => {
      await gate
      await route.abort()
    })
    await button(m, '取消にする').click()
    const reason = window.getByRole('textbox', { name: /^取消の理由/ })
    const facts: [string, Locator][] = [['渡した日', window.getByText(HANDED)], ...(others ? [['別の患者の値の知らせ', window.getByText(OTHERS)] as [string, Locator]] : [])]
    const unreadFact: [string, Locator][] = unread ? [['一覧を読めない知らせ', window.getByText(UNREAD)]] : []
    // more：送らずに見えること
    const measure = async (time: string, action: string | RegExp, cancel: RegExp, more: [string, Locator][]) => {
      for (const size of SIZES) {
        await m.setViewportSize(size)
        const at = `取消の窓（${name}）${time} ${size.height}：`
        const height = await content.evaluate((e) => e.clientHeight)
        expect.soft(height, `${at}取り消す内容の高さ`).toBeGreaterThanOrEqual(48)
        await expectSeen(at, [...patientOf(window, v.name, v.number, LONG_BIRTH), ['理由の欄', reason], ['やめる側のボタン', window.getByRole('button', { name: cancel })], ['実行のボタン', button(window, action)], ...more])
        // 内容の区画を送ると、渡した事実の知らせも、最後の欄も読める
        for (const [, target] of [...facts, ...unreadFact, ['最後の欄', content.getByText('架空の最後の欄')] as [string, Locator]]) {
          await target.scrollIntoViewIfNeeded()
          await expectSeen(`${at}送った後 `, [[(await target.textContent())!.slice(0, 20), target]])
        }
        await content.evaluate((e) => e.scrollTo({ top: 0 }))
      }
    }
    await measure('開いた直後', '取消にする', /^やめる$/, [['取消にできない理由', window.getByText(/^取消にできない理由：/)], ...facts, ...unreadFact])
    await reason.fill('架空の理由')
    await button(window, '取消にする').click()
    await measure('取消にしている間', /取消にしています/, /^閉じる$/, [...facts, ...unreadFact])
    release()
    await expect(window).toContainText(UNKNOWN)
    await measure('結果が分からない間', 'もう一度、取消にする', /^閉じる$/, [['知らせ', window.getByText(UNKNOWN)], ...facts])
    if (others && unread) await snap(m, 'document-cancel-unknown')
    for (const url of [listUrl, detailUrl, cancelUrl]) await m.unroute(url)
    if (!(others && unread)) await button(window, '閉じる').click()
  }
  // 見えているボタンで、そのまま確かめ直せる
  await button(window, 'もう一度、取消にする').click()
  await expect(m.locator('[data-focus="notice"]')).toContainText('取消にしました')
  await expect(list(m)).toContainText('交付後に取消')
  await doctor.close()
})
