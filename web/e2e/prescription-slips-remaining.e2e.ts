// 処方箋の画面の通し試験の残り（#1086。docs/specs/prescription-slips.md 17.16）。本物のブラウザと手元で起動したアプリで確かめる。
// ここで確かめていないもの：前の日の受付は通し試験の API では作れず、通し試験のブラウザからは DB に届かないので、
//   前の日の受付の場面（PS-V16・PS-V11 (a)(c)・PS-V19・PS-V20 (a)(c)(d) の前の日の分）は自動の試験にない。
//   #1086 で、手元の DB の受付・確定・発行の日時を過去へずらして、本物のサーバーで一度だけ確かめた（PR の本文）。
//   自動の PS-V20 は、8.1 の応答の印だけを差し替えて、本物のブラウザでの見え方を見る。
// 版の番号の指定など、処方の保存・確定の口の細部には頼らない（support/prescriptionSlips.ts の saveAndFinalize）。
// 架空の患者・保険だけを使う（保険者番号・公費の番号は架空の形式の値）。部品は support/prescriptionSlips.ts。
import type { BrowserContext, Locator, Page, Route } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { loginByScreen } from './support/devApp.ts'
import {
  afterPrint, apiOk, correct, expectSlipsScreen, issuePath, lines, logout, masters, measureSheets, nav, openPrintDialog, openSlips, papers, prepareVisit,
  prescribe, printArea, printed, printFromScreen, recordPrints, saveAndFinalize, selectInsuranceByApi, startCorrection, uniqueKana, unknownOutcome,
  type Json, type Rx, type Visit,
} from './support/prescriptionSlips.ts'

test.use({ viewport: { width: 1366, height: 768 } })

const medical = (insuredNumber: string) => ({
  kind: 'medical', insurerNumber: '06000003', insuredSymbol: 'カクウ１', insuredNumber, insuredBranch: '00', insuredRelationship: 'insured',
  payerNumber: null, recipientNumber: null, validFrom: '2026-04-01', validTo: null,
})
const publicExpense = (n: number) => ({ kind: 'public_expense', payerNumber: `5400000${n}`, recipientNumber: `000000${n}`, validFrom: null, validTo: null })

type Candidate = { insuranceId: string; versionId: string }

/** 保険を1件記録して、その件の今の版を返す。 */
async function addInsurance(page: Page, visit: Visit, content: Json): Promise<Candidate> {
  const read = async () =>
    ((await apiOk(page, 'GET', `/api/patients/${visit.patientId}/insurances`)).insurances as { insuranceId: string; currentVersion: { versionId: string } }[])
      .map((i) => ({ insuranceId: i.insuranceId, versionId: i.currentVersion.versionId }))
  const before = (await read()).map((c) => c.insuranceId)
  await apiOk(page, 'POST', `/api/patients/${visit.patientId}/insurances`, { patientId: visit.patientId, requestId: crypto.randomUUID(), ...content })
  const added = (await read()).filter((c) => !before.includes(c.insuranceId))
  expect(added).toHaveLength(1)
  return added[0]
}

/** 保険の番号の書き間違いを直す（新しい版）。受付で選んだ版は古くなる。 */
async function correctInsurance(page: Page, visit: Visit, target: Candidate, insuredNumber: string): Promise<void> {
  const { kind: _kind, ...content } = medical(insuredNumber)
  await apiOk(page, 'POST', `/api/patients/${visit.patientId}/insurances/${target.insuranceId}/versions`, {
    patientId: visit.patientId, expectedVersionId: target.versionId, reason: '架空の理由：番号の書き間違い', ...content,
  })
}

type Desk = { page: Page; close: () => Promise<void> }

/** 作った別の席。試験の終わりに閉じる（開いたままだと、後の試験の間も自動の読み直しが続く）。 */
const desks: BrowserContext[] = []
test.afterEach(async () => {
  for (const context of desks.splice(0)) await context.close()
})

/** 同じブラウザの別の枠に、別の職員の席を作る（画面の職員のログインは変えない）。 */
async function desk(page: Page, userId: 'dev-doctor' | 'dev-clerk' | 'dev-admin'): Promise<Desk> {
  const context = await page.context().browser()!.newContext({ baseURL: process.env.ZERO_APP_URL, locale: 'ja-JP', timezoneId: 'Asia/Tokyo' })
  desks.push(context)
  const other = await context.newPage()
  await other.goto('/')
  // 処方の訂正・取消は確定した医師だけができるので、医師は予備の利用者に振り分けない
  await loginByScreen(other, userId, { exact: userId === 'dev-doctor' })
  return { page: other, close: () => context.close() }
}

/**
 * 準備：画面の職員は医事職員。医師は別の席で arrange を行い、そのまま席を残して返す（後の訂正・取消も同じ医師がする。
 * 同じ利用者で何度もログインすると、次の確認コードを30秒待つため）。
 */
async function prepare<T>(page: Page, visit: () => Promise<Visit>, arrange: (doctor: Page, v: Visit) => Promise<T>): Promise<[Visit, T, Page]> {
  await recordPrints(page)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const v = await visit()
  const doctor = await desk(page, 'dev-doctor')
  return [v, await arrange(doctor.page, v), doctor.page]
}

const squeeze = (s: string) => s.replace(/\s+/g, '')

type PreviewLine = { lineNo: number; drugName: string; quantityLabel: string; quantityText: string; directionsText: string; noteText: string | null }

/**
 * PS-V9：確かめの窓で見た行と、刷る形で見える紙の行を、行ごと・項目ごとに比べる。項目の値は、窓を開いた時点の 8.1 の preview から取り、
 * 窓の行と紙の行の両方にあることを見る。最後に行の文字の全体（空白を除く）が同じことを見る（紙だけ・窓だけに増えた文字がない）。
 */
async function sameLines(page: Page, dialogRows: string[], previewLines: PreviewLine[]): Promise<void> {
  expect(dialogRows).toHaveLength(previewLines.length)
  for (const [i, line] of previewLines.entries()) {
    const part = page.locator(`#slip-print [data-slip-part="処方の行${line.lineNo}"]`)
    await expect(part).toBeVisible()
    const paper = squeeze((await part.textContent()) ?? '')
    const items = { 薬名: line.drugName, 分量の名前: line.quantityLabel, 分量: line.quantityText, 用法及び用量: line.directionsText, 留意事項: line.noteText ?? '' }
    for (const [name, value] of Object.entries(items)) {
      expect(dialogRows[i], `窓の行${line.lineNo}の${name}`).toContain(squeeze(value))
      expect(paper, `紙の行${line.lineNo}の${name}`).toContain(squeeze(value))
    }
    expect(paper, `行${line.lineNo}の文字の全体`).toBe(dialogRows[i])
  }
}

test('PS-V9・PS-V3 (4)・HZ-563：成分量・時点ごと・頓用・投与総量・補足の行（主保険と公費2つ、2枚）で、確かめの窓の文字と刷る紙の文字が項目ごとに同じで（第1回と再発行）、分量が2段以上の行も紙の枠の中にある', async ({ page }) => {
  test.setTimeout(300000)
  await recordPrints(page)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const visit = await prepareVisit(page, uniqueKana(), '1975-04-05', '架空 太郎', [], 'later')
  const main = await addInsurance(page, visit, medical('1234'))
  const first = await addInsurance(page, visit, publicExpense(1))
  const second = await addInsurance(page, visit, publicExpense(2))
  await selectInsuranceByApi(page, visit, null, main.versionId, [first.versionId, second.versionId])
  await logout(page)
  await loginByScreen(page, 'dev-doctor', { exact: true })
  const m = await masters(page)
  const note = `架空の補足。${'食後に多めの水で服用してください。'.repeat(8)}`
  const at = (morning: string, noon: string, evening: string) => [{ timing: 'morning', amount: morning }, { timing: 'noon', amount: noon }, { timing: 'evening', amount: evening }]
  const body: Omit<Json, 'lineNo'>[] = [
    { ...m.drug('ZX0002'), dose: { mode: 'uniform', amount: '150', unit: 'mg', per: 'daily', substance: 'ingredient' }, ...m.usage('ZU0103'), duration: { kind: 'days', value: '28' } },
    { ...m.drug('ZX0001'), dose: { mode: 'per_timing', unit: 'tablet', substance: 'product', doses: at('2', '1', '1.5') }, ...m.usage('ZU0103'), duration: { kind: 'days', value: '28' } },
    { ...m.drug('ZX0003'), dose: { mode: 'per_timing', unit: 'mg', substance: 'ingredient', doses: at('12.5', '10', '7.5') }, ...m.usage('ZU0103'), duration: { kind: 'days', value: '28' } },
    { ...m.drug('ZX0005'), dose: { mode: 'uniform', amount: '1', unit: 'tablet', per: 'once', substance: 'product' }, ...m.usage('ZU0900'), duration: { kind: 'times', value: '10' } },
    { ...m.drug('ZX0101'), dose: { mode: 'uniform', amount: '8', unit: 'unit', per: 'once', substance: 'product' }, ...m.usage('ZU0103'), duration: { kind: 'days', value: '28' }, total: { amount: '99999', unit: 'kit' } },
    { ...m.drug('ZX0201'), dose: { mode: 'uniform', amount: '0.5', unit: 'g', per: 'once', substance: 'product' }, ...m.usage('ZU0301'), duration: { kind: 'days', value: '14' }, total: { amount: '9999.5', unit: 'g' } },
    { ...m.drug('ZX0006'), dose: { mode: 'uniform', amount: '1', unit: 'capsule', per: 'once', substance: 'product' }, ...m.usage('ZU0101'), duration: { kind: 'days', value: '28' }, note },
    ...((await lines(page, '1', 3)) as Json[]).map(({ lineNo: _lineNo, note: _note, ...rest }) => rest),
  ]
  await prescribe(page, visit, 1, { lines: body.map((l, i) => ({ note: '', ...l, lineNo: i + 1 })) })
  await logout(page)
  await loginByScreen(page, 'dev-clerk')
  await openSlips(page, visit)

  const insurance = ['06000003', 'カクウ１', '1234', '54000001', '0000001', '54000002', '0000002']
  for (const nth of [1, 2]) {
    const preview = ((await apiOk(page, 'GET', `/api/encounters/${visit.encounterId}/prescription-slips`)).prescriptions as {
      preview: { slipDateText: string; facility: { name: string; address: string }; prescriber: { name: string }; patient: { birthDateText: string }; reissue: { remark: string } | null; pages: { lines: PreviewLine[] }[] }
    }[])[0].preview
    const previewLines = preview.pages.flatMap((p) => p.lines)
    // 準備した形の行が、本当に揃っている（揃っていなければ、下の比べは形を確かめたことにならない）
    expect(preview.pages.length).toBe(2)
    expect(previewLines[0].quantityText).toContain('【原薬量】')
    expect(previewLines[1].quantityText).toContain('時点ごと')
    expect(previewLines[3].quantityLabel).toBe('1回分量')
    expect([previewLines[4].quantityLabel, previewLines[5].quantityLabel]).toEqual(['投与総量', '投与総量'])
    expect(previewLines[6].noteText).toBe(note)

    const dialog = nth === 1 ? await openPrintDialog(page) : await openPrintDialog(page, '再発行する', '処方箋を再発行する')
    if (nth === 2) await dialog.getByRole('radio', { name: /紙が出なかった/ }).check()
    const rows = (await dialog.getByRole('row').filter({ has: page.getByRole('cell') }).evaluateAll((trs) => trs.map((tr) => tr.textContent ?? ''))).map(squeeze)
    const shown = squeeze((await dialog.textContent()) ?? '')
    await dialog.getByRole('button', { name: nth === 1 ? '印刷する' : '再発行する' }).click()
    await expect.poll(async () => (await printed(page)).length).toBe(nth)
    await page.emulateMedia({ media: 'print' })
    const paper = page.locator('#slip-print')
    await expect(paper).toBeVisible()
    await sameLines(page, rows, previewLines)
    const onPaper = squeeze((await paper.textContent()) ?? '')
    const head = {
      氏名: visit.name, 医療機関の名称: preview.facility.name, 医療機関の所在地: preview.facility.address, 医師: preview.prescriber.name, 交付年月日: preview.slipDateText,
      ...Object.fromEntries(insurance.map((v) => [`保険の値 ${v}`, v])),
      ...(preview.reissue === null ? {} : { 再発行の備考: preview.reissue.remark }),
    }
    expect(preview.reissue === null).toBe(nth === 1)
    for (const [name, value] of Object.entries(head)) {
      expect(shown, `窓の${name}`).toContain(squeeze(value))
      expect(onPaper, `紙の${name}`).toContain(squeeze(value))
    }
    // 生年月日は、窓は西暦、紙は和暦の形で出る
    expect(shown).toContain('1975/04/05')
    expect(onPaper).toContain(squeeze(preview.patient.birthDateText))
    expect(shown).toContain('A5で2枚に分かれます')

    // PS-V3 (4)：分量が2段以上に折り返した行があり、どのページの要素も枠の中にある
    const quantityRows = await paper.locator('[data-slip-part^="処方の行"] > div:first-child > span:last-child').evaluateAll((spans) =>
      spans.map((span) => {
        const range = document.createRange()
        range.selectNodeContents(span)
        return new Set(Array.from(range.getClientRects()).map((r) => Math.round(r.top))).size
      }),
    )
    expect(Math.max(...quantityRows), '分量が2段以上の行').toBeGreaterThanOrEqual(2)
    const sheets = await measureSheets(page)
    expect(sheets).toHaveLength(2)
    for (const [n, sheet] of sheets.entries()) {
      for (const part of sheet.parts) {
        expect(part.belowSheet, `${n + 1}枚目の「${part.name}」が紙の下にはみ出す（mm）`).toBeLessThanOrEqual(0.1)
        if (part.inArea) expect(part.belowArea, `${n + 1}枚目の「${part.name}」が処方の欄からはみ出す（mm）`).toBeLessThanOrEqual(0.1)
      }
      expect(sheet.areaOverflow, `${n + 1}枚目の処方の欄のあふれ（mm）`).toBeLessThanOrEqual(0.1)
      expect(sheet.sheetOverflow, `${n + 1}枚目の紙のあふれ（mm）`).toBeLessThanOrEqual(0.1)
      expect(sheet.wideTexts, `${n + 1}枚目の欄の右か左にはみ出した文字`).toEqual([])
    }
    const pdf = (await page.pdf({ format: 'A5', preferCSSPageSize: true })).toString('latin1')
    expect(pdf.match(/\/Type\s*\/Page[^s]/g)).toHaveLength(2)
    await page.emulateMedia({ media: null })
    await afterPrint(page)
    await page.getByRole('dialog', { name: '処方箋を印刷しました' }).getByRole('button', { name: /後で渡す/ }).click()
    await expect.poll(() => printArea(page)).toBe('')
  }
})

/** 1日量1錠を1日3回：1回量が割り切れず、確定はできるが処方箋は刷れない（once-not-convertible）。 */
const notDivisible = async (page: Page) =>
  (await lines(page, '1', 2)).map((l) => ({ ...l, dose: { mode: 'uniform', amount: '1', unit: 'tablet', per: 'daily', substance: 'product' } }))

test('PS-V5：1366×660 で、刷れない理由3つ・紙3枚の受付の、見出しの行（氏名・患者ID・受付）・最初の理由・操作の帯がスクロールせずに見える', async ({ page }) => {
  test.setTimeout(300000)
  await recordPrints(page)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const visit = await prepareVisit(page, uniqueKana(), '1975-04-05', '架空 太郎', [], 'later')
  const insurance = await addInsurance(page, visit, medical('1234'))
  await selectInsuranceByApi(page, visit, null, insurance.versionId, [])
  await logout(page)
  await loginByScreen(page, 'dev-doctor', { exact: true })
  const rx = await prescribe(page, visit)
  await openSlips(page, visit)
  await printFromScreen(page, visit, '内容を確かめて印刷する', '処方箋を印刷する', '印刷する')
  for (let i = 0; i < 2; i++) await printFromScreen(page, visit, '再発行する', '処方箋を再発行する', '再発行する', /紙が出なかった/)
  await correct(page, visit, rx, { lines: await notDivisible(page) })
  await logout(page)
  await loginByScreen(page, 'dev-clerk')
  await correctInsurance(page, visit, insurance, '5678')
  await page.setViewportSize({ width: 1366, height: 660 })
  await openSlips(page, visit)

  expect(await papers(page, visit)).toHaveLength(3)
  const reasons = page.getByText('刷れない理由：', { exact: true }).locator('xpath=following-sibling::ul[1]').getByRole('listitem')
  await expect(reasons).toHaveCount(3)
  const header = page.getByRole('heading', { name: '処方箋', exact: true }).locator('..')
  for (const text of [visit.name, visit.number, /本日.*受付|受付.*内科/]) await expect(header.getByText(text).first()).toBeInViewport({ ratio: 1 })
  await expect(reasons.first()).toBeInViewport({ ratio: 1 })
  const band = page.getByRole('region', { name: '処方箋の操作' })
  await expect(band.getByText(/^対象：/)).toBeInViewport({ ratio: 1 })
  // 刷れない間は、ボタンは残して押せない（17.2）
  const print = band.getByRole('button', { name: '内容を確かめて印刷する' })
  await expect(print).toBeInViewport({ ratio: 1 })
  await expect(print).toBeDisabled()
  expect(await page.evaluate(() => document.documentElement.scrollHeight <= document.documentElement.clientHeight)).toBe(true)
})

test('PS-V19（今日の受付だけ）・HZ-564：刷った後に保険が直されたら、理由の行の［保険と資格確認］で選び直して閉じると理由が消え、再発行の窓と紙が新しい番号になる', async ({ page }) => {
  test.setTimeout(300000)
  await recordPrints(page)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const visit = await prepareVisit(page, uniqueKana(), '1975-04-05', '架空 太郎', [], 'later')
  const insurance = await addInsurance(page, visit, medical('1234'))
  await selectInsuranceByApi(page, visit, null, insurance.versionId, [])
  await logout(page)
  await loginByScreen(page, 'dev-doctor', { exact: true })
  await prescribe(page, visit)
  await logout(page)
  await loginByScreen(page, 'dev-clerk')
  await openSlips(page, visit)
  await printFromScreen(page, visit, '内容を確かめて印刷する', '処方箋を印刷する', '印刷する')
  expect((await printed(page))[0]).toContain('1234')
  await correctInsurance(page, visit, insurance, '5678')
  await page.getByRole('button', { name: '読み直す' }).click()

  const reason = page.getByRole('listitem').filter({ hasText: /選んだ保険が、後で直されたか/ })
  await expect(reason).toHaveCount(1)
  await expect(page.getByRole('region', { name: '処方箋の操作' }).getByRole('button', { name: '再発行する' })).toBeDisabled()
  await reason.getByRole('button', { name: '保険と資格確認' }).click()
  const insuranceDialog = page.getByRole('dialog', { name: '保険と資格確認' })
  await expect(insuranceDialog).toContainText(visit.number)
  await insuranceDialog.getByRole('region', { name: '保険を選ぶ' }).getByRole('radio', { name: /5678/ }).check()
  await insuranceDialog.getByRole('button', { name: 'この保険で受け付ける' }).click()
  await expect(insuranceDialog.getByText('保険を選びました。')).toBeVisible()
  await page.keyboard.press('Escape')
  await expect(page.getByRole('dialog')).toHaveCount(0)
  await expect(reason).toHaveCount(0)

  const dialog = await openPrintDialog(page, '再発行する', '処方箋を再発行する')
  await expect(dialog).toContainText('5678')
  await expect(dialog).not.toContainText('1234')
  await dialog.getByRole('radio', { name: /紙が出なかった/ }).check()
  await dialog.getByRole('button', { name: '再発行する' }).click()
  await expect.poll(async () => (await printed(page)).length).toBe(2)
  expect((await printed(page))[1]).toContain('5678')
  expect((await printed(page))[1]).not.toContain('1234')
})

test('PS-V19（今日の受付で、保険を一度も選んでいない場合だけ）・PS-V20 (b)・PS-V11 (a)（交付の当日だけ）：理由の行の［保険と資格確認］で［保険なしで受け付ける］を押すと理由が消えて刷れ、今日の受付の初回には前の日の注意とチェックが出ず、同じ日の再発行には使用期間を過ぎた注意が出ず最後の日が出る', async ({ page }) => {
  test.setTimeout(300000)
  await recordPrints(page)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const visit = await prepareVisit(page, uniqueKana(), '1975-04-05', '架空 太郎', [], 'later')
  await logout(page)
  await loginByScreen(page, 'dev-doctor', { exact: true })
  await prescribe(page, visit)
  await logout(page)
  await loginByScreen(page, 'dev-clerk')
  await openSlips(page, visit)

  const print = page.getByRole('region', { name: '処方箋の操作' }).getByRole('button', { name: '内容を確かめて印刷する' })
  await expect(print).toBeDisabled()
  const open = page.getByRole('listitem').getByRole('button', { name: '保険と資格確認' })
  await expect(open).toHaveCount(1)
  await open.click()
  const insuranceDialog = page.getByRole('dialog', { name: '保険と資格確認' })
  await expect(insuranceDialog).toContainText(visit.number)
  await insuranceDialog.getByRole('button', { name: '保険なしで受け付ける' }).click()
  await expect(insuranceDialog).toContainText('保険なし（この受付では保険を使いません）')
  await page.keyboard.press('Escape')
  await expect(page.getByRole('dialog')).toHaveCount(0)
  await expect(open).toHaveCount(0)
  await expect(print).toBeEnabled()

  await expect(page.getByRole('main')).not.toContainText('まだ一度も発行していません')
  const first = await openPrintDialog(page)
  await expect(first).not.toContainText('まだ一度も発行していません')
  await expect(first.getByRole('checkbox')).toHaveCount(0)
  await first.getByRole('button', { name: 'やめる' }).click()
  await printFromScreen(page, visit, '内容を確かめて印刷する', '処方箋を印刷する', '印刷する')

  const listed = (await apiOk(page, 'GET', `/api/encounters/${visit.encounterId}/prescription-slips`)).prescriptions as { usePeriodLastDate: string }[]
  const lastDate = listed[0].usePeriodLastDate.replaceAll('-', '/')
  const again = await openPrintDialog(page, '再発行する', '処方箋を再発行する')
  await expect(again).toContainText(`薬局に出せるのは ${lastDate}`)
  await expect(again).not.toContainText('使用期間を過ぎています')
})

test('PS-V10・HZ-560・HZ-561：院内へ訂正した処方は、左の列・受付一覧・対応待ちのどの入口から開いても院外と出ず、理由は1行、古い紙は1枚ずつ交付で文が分かれ、印刷のボタンと見本がなく、始末を記録できる。取消した処方も同じ形', async ({ page }) => {
  test.setTimeout(300000)
  await recordPrints(page)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const visit = await prepareVisit(page, uniqueKana(), '1975-04-05', '架空 太郎', [], 'later')
  const insurance = await addInsurance(page, visit, medical('1234'))
  await selectInsuranceByApi(page, visit, null, insurance.versionId, [])
  const cancelVisit = await prepareVisit(page, uniqueKana(), '1975-04-06', '架空 次郎')
  const doctor = (await desk(page, 'dev-doctor')).page
  const rx = await prescribe(doctor, visit)
  const cancelled = await prescribe(doctor, cancelVisit)

  await openSlips(page, visit)
  await printFromScreen(page, visit, '内容を確かめて印刷する', '処方箋を印刷する', '印刷する')
  await page.getByRole('button', { name: '渡したと記録する' }).click()
  await expect(page.getByText('渡したと記録しました。')).toBeVisible()
  await printFromScreen(page, visit, '再発行する', '処方箋を再発行する', '再発行する', /患者が紛失した/)
  await openSlips(page, cancelVisit)
  await printFromScreen(page, cancelVisit, '内容を確かめて印刷する', '処方箋を印刷する', '印刷する')
  await correct(doctor, visit, rx, { dispensing: 'inside' })
  await apiOk(doctor, 'POST', `/api/prescriptions/${cancelled.prescriptionId}/cancel`, {
    requestId: crypto.randomUUID(), patientId: cancelVisit.patientId, encounterId: cancelVisit.encounterId, versionId: cancelled.versionId, cause: 'other', reason: '架空の理由：処方が要らなくなった',
  })
  await correctInsurance(page, visit, insurance, '5678')

  const screen = page.locator('main')
  const check = async (entrance: string) => {
    await expectSlipsScreen(page, visit)
    await expect(screen.getByRole('heading', { name: /処方 第2版（院内）/ }), entrance).toBeVisible()
    await expect(screen, entrance).not.toContainText('（院外）')
    const reasons = screen.getByText('刷れない理由：', { exact: true }).locator('xpath=following-sibling::ul[1]').getByRole('listitem')
    await expect(reasons, entrance).toHaveText(['院内処方に訂正されています。処方箋は刷れません。'])
    await expect(screen, entrance).not.toContainText(/保険が|保険の有効期間|紙の保険/)
    await expect(screen.getByRole('listitem').filter({ hasText: '第1回（発行の番号' }).filter({ hasText: '患者が持ち帰りました' }), entrance).toContainText('薬局に連絡してください。')
    await expect(screen.getByRole('listitem').filter({ hasText: '第2回（発行の番号' }).filter({ hasText: '交付の記録がありません' }), entrance).toHaveCount(1)
    await expect(screen.getByText('印刷の前の見本（なし）'), entrance).toBeVisible()
    const band = screen.getByRole('region', { name: '処方箋の操作' })
    await expect(band, entrance).toContainText('刷る処方箋はありません')
    await expect(band.getByRole('button'), entrance).toHaveCount(0)
  }
  await openSlips(page, visit)
  await check('受付一覧から')
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  await nav(page).getByRole('button', { name: '処方箋', exact: true }).click()
  await check('左の列の「処方箋」から')
  await nav(page).getByRole('button', { name: /処方箋の対応待ち/ }).click()
  await page.getByRole('row').filter({ hasText: visit.number }).click()
  await page.getByRole('button', { name: '処方箋の画面を開く' }).click()
  await check('対応待ちから')

  // 第1回を始末すると、残りの知らせは第2回だけ
  const row = screen.locator('li[data-slip-id]').filter({ hasText: (await papers(page, visit)).find((p) => p.issueNumber === 1)!.slipLabel })
  await row.getByRole('button', { name: '始末を記録する' }).click()
  const settle = page.getByRole('dialog', { name: '古い処方箋の始末を記録する' })
  await settle.getByRole('radio', { name: /薬局に連絡した/ }).check()
  await settle.getByRole('button', { name: '始末を記録する' }).click()
  await expect(page.getByRole('dialog')).toHaveCount(0)
  await expect(screen.getByRole('listitem').filter({ hasText: '第1回（発行の番号' })).toHaveCount(0)
  await expect(screen.getByRole('listitem').filter({ hasText: '第2回（発行の番号' })).toHaveCount(1)
  expect((await papers(page, visit)).map((p) => [p.issueNumber, p.status]).sort()).toEqual([[1, 'settled'], [2, 'outdated']])

  await openSlips(page, cancelVisit)
  await expect(screen.getByRole('heading', { name: /処方 第1版/ })).toBeVisible()
  await expect(screen).not.toContainText('（院外）')
  await expect(screen).toContainText('この処方は取消されています。処方箋は刷れません。')
  await expect(screen.getByRole('region', { name: '処方箋の操作' }).getByRole('button')).toHaveCount(0)
  await expect(screen.getByText('印刷の前の見本（なし）')).toBeVisible()
  await expect(screen.getByRole('button', { name: '始末を記録する' })).toBeVisible()
})

/** 医事職員の画面で、最初の発行を「サーバーには届いたが 503」にして、［発行されたか確かめる］が出たところで止める。 */
async function issueWithUnknownOutcome(page: Page, visit: Visit, reachServer: boolean): Promise<Locator> {
  await openSlips(page, visit)
  const dialog = await openPrintDialog(page)
  await page.route(issuePath, async (route: Route) => {
    if (reachServer) expect((await route.fetch()).status()).toBe(201)
    return route.fulfill(unknownOutcome)
  })
  await dialog.getByRole('button', { name: '印刷する' }).click()
  await expect(dialog.getByRole('button', { name: '発行されたか確かめる' })).toBeVisible()
  await page.unroute(issuePath)
  return dialog
}

for (const [id, then] of [['(a) 訂正を破棄', 'discard'], ['(b) 訂正を確定', 'finalize'], ['発行が残らなかった', 'none']] as const) {
  test(`PS-V13・HZ-561 ${id}：発行の結果が分からない間に医師が訂正を始めたら、確かめ直しで、発行が済んでいるかと刷れないことを分けて知らせ、紙を置かない`, async ({ page }) => {
    test.setTimeout(300000)
    const [visit, rx, doctor] = await prepare(page, async () => prepareVisit(page, uniqueKana(), '1975-04-05', '架空 太郎'), (d, v) => prescribe(d, v))
    const dialog = await issueWithUnknownOutcome(page, visit, then !== 'none')
    const started = await startCorrection(doctor, visit, rx)
    await dialog.getByRole('button', { name: '発行されたか確かめる' }).click()

    if (then === 'none') {
      await expect(dialog.getByText(/^発行していません。.*訂正中/)).toBeVisible()
      expect(await papers(page, visit)).toHaveLength(0)
      expect(await printed(page)).toEqual([])
      return
    }
    const [paper] = await papers(page, visit)
    const notice = dialog.getByText(/第1回の処方箋は発行済みです（.*架空.*）が、紙は刷れません。.*架空 医師.*訂正中/)
    await expect(notice).toBeVisible()
    expect(await notice.evaluate((el) => el.closest('[tabindex="-1"]')?.contains(document.activeElement))).toBe(true)
    await expect(dialog.getByRole('button', { name: '印刷する' })).toHaveCount(0)
    expect(await printArea(page)).toBe('')
    expect(await printed(page)).toEqual([])

    const ids = { patientId: visit.patientId, encounterId: visit.encounterId }
    if (then === 'discard') {
      const version = Object.fromEntries(['versionNumber', 'attemptNumber'].filter((k) => started[k] !== undefined).map((k) => [k, started[k]]))
      await apiOk(doctor, 'POST', `/api/prescriptions/${rx.prescriptionId}/discard`, { ...ids, ...version, expectedRevision: started.revision })
    } else await correctFromDraft(doctor, visit, rx, started)
    await dialog.getByRole('button', { name: '印刷できるか確かめる' }).click()
    if (then === 'discard') {
      await expect.poll(async () => (await printed(page)).length).toBe(1)
      expect((await printed(page))[0]).toContain(paper.slipLabel)
    } else {
      await expect(page.getByText(/発行は済んでいますが、その後に処方か紙の状態が変わったため、紙は刷れません。/)).toBeVisible()
      await expect(page.getByRole('dialog')).toHaveCount(0)
      expect(await printArea(page)).toBe('')
      expect(await printed(page)).toEqual([])
    }
    expect(await papers(page, visit)).toHaveLength(1)
  })
}

/** 始めた訂正の下書きを、院外の1回2錠で確定する。 */
async function correctFromDraft(page: Page, visit: Visit, rx: Rx, started: Json): Promise<void> {
  await saveAndFinalize(page, visit, rx.prescriptionId, started, { lines: await lines(page, '2', 1), correctionReason: '架空の理由：1回量の入力の誤り' })
}

test('PS-V11 (b)・HZ-564：確かめの窓を開いた後に別の端末で保険が選び直されたら、発行せず、窓を閉じて変わったことを知らせ、知らせにフォーカスを置く', async ({ page }) => {
  test.setTimeout(240000)
  await recordPrints(page)
  await page.goto('/')
  await loginByScreen(page, 'dev-clerk')
  const visit = await prepareVisit(page, uniqueKana(), '1975-04-05', '架空 太郎', [], 'later')
  const before = await addInsurance(page, visit, medical('1234'))
  const after = await addInsurance(page, visit, medical('5678'))
  const selection = await selectInsuranceByApi(page, visit, null, before.versionId, [])
  await logout(page)
  await loginByScreen(page, 'dev-doctor', { exact: true })
  await prescribe(page, visit)
  await logout(page)
  await loginByScreen(page, 'dev-clerk')
  await openSlips(page, visit)
  const dialog = await openPrintDialog(page)
  await expect(dialog).toContainText('1234')
  const other = await desk(page, 'dev-clerk')
  await selectInsuranceByApi(other.page, visit, selection, after.versionId, [])
  await other.close()
  await dialog.getByRole('button', { name: '印刷する' }).click()

  const notice = page.getByText(/窓を開いた後に、この処方箋に刷る内容.*が変わりました。何も発行していません。/)
  await expect(notice).toBeVisible()
  await expect(page.getByRole('dialog')).toHaveCount(0)
  expect(await notice.evaluate((el) => el.closest('[tabindex="-1"]')?.contains(document.activeElement))).toBe(true)
  expect(await papers(page, visit)).toHaveLength(0)
  expect(await printed(page)).toEqual([])
})

test('PS-V11 (d)・HZ-561：2つのタブで同じ処方の再発行の窓を開いて両方で押すと、増える発行は1つだけで、遅い方は紙を置かず、先に発行されたことを知らせる', async ({ page }) => {
  test.setTimeout(240000)
  const [visit] = await prepare(page, async () => prepareVisit(page, uniqueKana(), '1975-04-05', '架空 太郎'), (d, v) => prescribe(d, v))
  await openSlips(page, visit)
  await printFromScreen(page, visit, '内容を確かめて印刷する', '処方箋を印刷する', '印刷する')
  const tab2 = await page.context().newPage()
  await recordPrints(tab2)
  await tab2.goto('/')
  await openSlips(tab2, visit)
  const open = async (tab: Page) => {
    const dialog = await openPrintDialog(tab, '再発行する', '処方箋を再発行する')
    await dialog.getByRole('radio', { name: /紙が出なかった/ }).check()
    return dialog
  }
  const [first, second] = [await open(page), await open(tab2)]
  await first.getByRole('button', { name: '再発行する' }).click()
  await expect.poll(async () => (await printed(page)).length).toBe(2)
  await second.getByRole('button', { name: '再発行する' }).click()
  await expect(tab2.getByText(/第2回が .*に発行されています|すでに印刷されています（第2回/)).toBeVisible()
  expect((await papers(page, visit)).map((p) => p.issueNumber).sort()).toEqual([1, 2])
  expect(await printed(tab2)).toEqual([])
  expect(await printArea(tab2)).toBe('')
})

test('PS-V7・HZ-562・HZ-565：1つの受付の2つの処方は、選んだ方だけが刷られ、もう一方の発行は増えない。控えを開いた画面を印刷すると「この画面は、渡すための紙ではありません」だけになる', async ({ page }) => {
  test.setTimeout(240000)
  const [visit] = await prepare(page, async () => prepareVisit(page, uniqueKana(), '1975-04-05', '架空 太郎'), async (d, v) => {
    const m = await masters(d)
    const one = (code: string) => ({ lines: [{ lineNo: 1, ...m.drug(code), dose: { mode: 'uniform', amount: '1', unit: 'tablet', per: 'once', substance: 'product' }, ...m.usage('ZU0103'), duration: { kind: 'days', value: '28' }, note: '' }] })
    await prescribe(d, v, 1, one('ZX0004'))
    await prescribe(d, v, 1, one('ZX0005'))
  })
  await openSlips(page, visit)
  const names = ['架空降圧薬Z錠', '架空脂質低下薬W錠']
  const band = page.getByRole('region', { name: '処方箋の操作' })
  await expect(band).toContainText('2つのうち1つ目')
  await page.getByRole('button', { name: /処方 第1版（院外）/ }).nth(1).click()
  await expect(band).toContainText('2つのうち2つ目')

  const dialog = await openPrintDialog(page)
  const chosen = (await dialog.textContent())?.includes(names[1]) === true ? 1 : 0
  await expect(dialog).toContainText(names[chosen])
  await expect(dialog).not.toContainText(names[1 - chosen])
  await dialog.getByRole('button', { name: '印刷する' }).click()
  await expect.poll(async () => (await printed(page)).length).toBe(1)
  expect((await printed(page))[0]).toContain(names[chosen])
  expect((await printed(page))[0]).not.toContain(names[1 - chosen])
  await afterPrint(page)
  await page.getByRole('dialog', { name: '処方箋を印刷しました' }).getByRole('button', { name: /後で渡す/ }).click()
  const listed = (await apiOk(page, 'GET', `/api/encounters/${visit.encounterId}/prescription-slips`)).prescriptions as { slips: unknown[] }[]
  expect(listed.map((p) => p.slips.length)).toEqual([0, 1])

  await page.getByRole('button', { name: '控えを見る' }).click()
  await expect(page.getByText(/^控え（印刷用ではありません）/)).toBeVisible()
  await page.emulateMedia({ media: 'print' })
  await expect(page.getByText(/^この画面は、渡すための紙ではありません。/)).toBeVisible()
  await expect(page.locator('#root')).toBeHidden()
  expect(await printArea(page)).toBe('')
})

test('HZ-562・HZ-006：処方箋の画面の2つの読み（控えと一覧の読み直し）が重なって開く理由を求められても（403 は差し替え）、理由の窓は1つで、選ぶと両方が出る', async ({ page }) => {
  test.setTimeout(240000)
  const [visit] = await prepare(page, async () => prepareVisit(page, uniqueKana(), '1975-04-05', '架空 太郎'), (d, v) => prescribe(d, v))
  await openSlips(page, visit)
  await printFromScreen(page, visit, '内容を確かめて印刷する', '処方箋を印刷する', '印刷する')

  // 理由の付いていない読みは、試験が放してから 403 access-reason-required を返す。理由を付けた読みは本物のサーバーに通す
  const waiting: (() => Promise<void>)[] = []
  const reasoned: string[] = []
  const reads = /\/api\/(encounters\/[^/]+\/prescription-slips|prescription-slips\/[0-9a-f-]+)(\?|$)/
  await page.route(reads, async (route: Route) => {
    const url = new URL(route.request().url())
    if (url.searchParams.has('accessReason')) {
      reasoned.push(url.pathname)
      return route.fallback()
    }
    await new Promise<void>((resolve) => {
      waiting.push(async () => {
        await route.fulfill({ status: 403, contentType: 'application/problem+json', body: JSON.stringify({ type: 'urn:zero:problem:access-reason-required', title: 'x', status: 403 }) })
        resolve()
      })
    })
  })
  await page.getByRole('button', { name: '控えを見る' }).click()
  await page.getByRole('button', { name: '読み直す' }).click()
  await expect.poll(() => waiting.length).toBe(2)
  const reasonDialog = page.getByRole('dialog', { name: /この患者を開く理由を選んでください/ })
  await waiting[0]()
  await expect(reasonDialog).toContainText(visit.number)
  await waiting[1]()
  await page.waitForTimeout(500)
  await expect(page.getByRole('dialog')).toHaveCount(1)
  await reasonDialog.getByRole('radio').first().check()
  await reasonDialog.getByRole('button', { name: '開く' }).click()
  await expect(page.getByRole('dialog')).toHaveCount(0)
  await expect(page.getByText(/^控え（印刷用ではありません）/)).toBeVisible()
  await expect(page.getByText(/時点の内容/)).toBeVisible()
  await expect(page.getByRole('button', { name: '渡したと記録する' })).toBeVisible()
  expect(reasoned).toHaveLength(2)
})

test('PS-V6・HZ-560：受付一覧の「処方箋の対応：N件」は自動の読み直しで増え、読めなければそう出る。自動では件数の口だけを呼んで一覧の閲覧の記録（prescription.slip_attention_viewed）を積まず、画面の無操作のロックもかかる。対応待ちを人が開くとその記録が1行積まれる（サーバーの無操作の時刻と、ほかの操作の監査の行は見ていない）', async ({ page }) => {
  test.setTimeout(300000)
  const [visit, rx, doctor] = await prepare(page, async () => prepareVisit(page, uniqueKana(), '1975-04-05', '架空 太郎'), (d, v) => prescribe(d, v))
  await openSlips(page, visit)
  await printFromScreen(page, visit, '内容を確かめて印刷する', '処方箋を印刷する', '印刷する')
  await logout(page)
  const admin = (await desk(page, 'dev-admin')).page

  const tab = page
  await tab.clock.install()
  await tab.reload()
  await loginByScreen(tab, 'dev-clerk')
  await nav(tab).getByRole('button', { name: '受付一覧' }).click()
  const heading = tab.getByText(/処方箋の対応：\d+件（前の日を含む）/)
  await expect(heading).toBeVisible()
  const count = async () => Number(/処方箋の対応：(\d+)件/.exec((await heading.textContent()) ?? '')![1])
  const before = await count()

  const audited = async () => Number((await apiOk(admin, 'GET', '/api/admin/audit?action=prescription.slip_attention_viewed&limit=1')).total)
  const auditedBefore = await audited()
  const called: string[] = []
  tab.on('request', (r) => {
    const path = new URL(r.url()).pathname
    if (path.startsWith('/api/prescription-slips/attention')) called.push(path)
  })
  await correct(doctor, visit, rx)
  await expect
    .poll(async () => {
      await tab.clock.runFor(16_000)
      return count()
    }, { timeout: 30_000 })
    .toBe(before + 1)
  expect(called.length).toBeGreaterThan(0)
  expect(new Set(called)).toEqual(new Set(['/api/prescription-slips/attention/count']))
  expect(await audited()).toBe(auditedBefore)

  await tab.route('**/api/prescription-slips/attention/count', (route) => route.fulfill({ status: 500, body: '' }))
  await expect
    .poll(async () => {
      await tab.clock.runFor(16_000)
      return tab.getByText('処方箋の対応：（件数を読み込めません）').count()
    }, { timeout: 30_000 })
    .toBe(1)
  await expect(heading).toHaveCount(0)
  await tab.unroute('**/api/prescription-slips/attention/count')

  await nav(tab).getByRole('button', { name: /処方箋の対応待ち/ }).click()
  await expect(tab.getByRole('row').filter({ hasText: visit.number })).toHaveCount(1)
  expect(await audited()).toBe(auditedBefore + 1)

  // ここから後は人の操作をせず、時計だけを自動の読み直しの間隔（15秒）ずつ進める。
  // 読み直しを人の操作と数える不具合があると、そのたびに無操作の時間が数え直され、ロックがかからない。
  const idle = Number((await apiOk(tab, 'GET', '/api/auth/session')).idleTimeoutSeconds)
  expect(idle).toBeGreaterThan(30)
  let reread = 0
  tab.on('response', (r) => {
    if (new URL(r.url()).pathname === '/api/prescription-slips/attention/count') reread++
  })
  await nav(tab).getByRole('button', { name: '受付一覧' }).click()
  await expect(heading).toBeVisible()
  // 一覧の中身が出てから進める（読み終わる前は、次の自動の読み直しの予定がまだない）
  await expect(tab.getByRole('row').filter({ hasText: visit.number })).toHaveCount(1)
  const atLastOperation = reread
  const lock = tab.getByRole('dialog', { name: '画面ロック' })
  const steps = Math.ceil(idle / 15) + 2
  for (let step = 1; step <= steps && !(await lock.isVisible()); step++) {
    const seen = reread
    await tab.clock.runFor(15_000)
    // 読み直しの応答が画面に届くのを待ってから、次へ進める（ロックした後は読み直さなくてよい）。
    // 次の予定は前の読みの応答の後に置かれるので、まだ読んでいなければ1秒ずつ足す
    await expect
      .poll(async () => {
        if (reread > seen || (await lock.isVisible())) return true
        await tab.clock.runFor(1_000)
        return false
      })
      .toBe(true)
    if (step === Math.floor(steps / 2)) await expect(lock).toHaveCount(0)
  }
  await expect(lock).toBeVisible()
  expect(reread - atLastOperation).toBeGreaterThan(Math.floor(steps / 2))
})

test('PS-V20・HZ-561（前の日の受付は通し試験で作れないので、8.1 の応答の印と日付だけを差し替える）：1366×660 と 1366×768 で、初めて刷る注意とチェックが窓を開いた直後にスクロールせずに見え、チェックするまで刷れない', async ({ page }) => {
  test.setTimeout(240000)
  const [visit] = await prepare(page, async () => prepareVisit(page, uniqueKana(), '1975-04-05', '架空 太郎'), (d, v) => prescribe(d, v, 8))
  await page.route(/\/api\/encounters\/[^/]+\/prescription-slips/, async (route: Route) => {
    const response = await route.fetch()
    const json = (await response.json()) as { serviceDate: string; serviceDateIsToday: boolean; prescriptions: { firstSlipAfterServiceDate: boolean }[] }
    json.serviceDate = '2026-10-21'
    json.serviceDateIsToday = false
    for (const p of json.prescriptions) p.firstSlipAfterServiceDate = true
    return route.fulfill({ response, json })
  })
  await openSlips(page, visit)
  const warning = /この処方は 2026\/10\/21.*受付のもので、処方箋をまだ一度も発行していません。/
  await expect(page.getByText(warning)).toBeVisible()
  for (const height of [660, 768]) {
    await page.setViewportSize({ width: 1366, height })
    const dialog = await openPrintDialog(page)
    const check = dialog.getByRole('checkbox', { name: '医師に確かめ、刷ることにした' })
    await expect(dialog.getByText(warning), `${height}`).toBeInViewport({ ratio: 1 })
    await expect(check, `${height}`).toBeInViewport({ ratio: 1 })
    const print = dialog.getByRole('button', { name: '印刷する' })
    await expect(print).toBeDisabled()
    await expect(dialog.getByText('印刷できない理由：医師に確かめたことにチェックしていません').first()).toBeVisible()
    await check.check()
    await expect(print).toBeEnabled()
    await dialog.getByRole('button', { name: 'やめる' }).click()
    await expect(page.getByRole('dialog')).toHaveCount(0)
  }
  expect(await papers(page, visit)).toHaveLength(0)
})
