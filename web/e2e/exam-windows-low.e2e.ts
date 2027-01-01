// #821 の (3)：診察画面の中の確かめの窓のうち、V-07 の表の外の4つを、低い画面で測る（PR #1593 のコードの M1、臨床安全の M1〜M3、動作確認の M2）。開発担当が書いた。
//   検査の指示の確定・取消、病名の訂正の確定：どの時点でも、患者と2つのボタンが窓の中に見え、窓の全体は送れない（HZ-125・HZ-503・HZ-508）。
//   記録の取消：開いた直後に、取消す記録の中身の先頭（S の文）・「元に戻せません」・残る処方と検査の指示と依頼の件数・「正しい患者への書き直しではありません」の4つが見える（HZ-118・HZ-503・HZ-508。短い記録でも長い記録でも。臨床安全の M3、動作確認の M2）。
//   理由を書いて下書きを破棄する窓：中身の区画を持たないので、最も長い氏名と注意でも、全部が送らずに入る。
// どれも、氏名が最も長い患者（「同じ読みの患者あり」）で測る。架空の患者だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e exam-windows-low
import type { Locator, Page } from '@playwright/test'
import { layoutSettled } from './support/layout.ts'
import { apiOk, button, finalizeRequest, openExam, orders, own, physicianDraft, physicianRecord, prepareLongPatient, sameDay, short, staffPage, startExamination, type Json, type Soap, type Visit } from './support/nutrition.ts'
import { prescribe } from './support/prescriptionSlips.ts'
import { expect, test } from './support/test.ts'
import { hiddenBecause, unseen } from './support/visible.ts'

const sizes = [{ width: 1366, height: 660 }, { width: 1366, height: 768 }]
const pane = (page: Page) => orders(page).getByRole('tabpanel')

/** 検査12件の指示（当日・外注）。finalize なら確定まで進める。 */
async function labOrder(page: Page, v: Visit, finalize: boolean): Promise<void> {
  const tests = (await apiOk(page, 'GET', '/api/order-masters/lab-tests?q=&limit=50')).items as { code: string; releaseId: string }[]
  expect(tests.length, '架空の検査マスタの件数').toBeGreaterThanOrEqual(12)
  const made = await apiOk(page, 'POST', `/api/encounters/${v.encounterId}/lab-orders`, { requestId: crypto.randomUUID(), patientId: v.patientId })
  const path = `/api/lab-orders/${String(made.labOrderId)}`
  const items = tests.slice(0, 12).map((t, i) => ({ itemNo: i + 1, testReleaseId: t.releaseId, testCode: t.code }))
  const drafted = await apiOk(page, 'PUT', `${path}/draft`, { ...own(v), expectedRevision: made.revision, timing: 'same_day', destination: 'outside', items })
  if (finalize) await apiOk(page, 'POST', `${path}/finalize`, { requestId: crypto.randomUUID(), ...own(v), expectedRevision: drafted.revision })
}

/** 患者・2つのボタンと also の文の全部が窓の中に見え、窓の全体は送れず、中身の区画が least 以上ある。 */
async function expectFits(page: Page, dialog: Locator, v: Visit, when: string, action: string, also: readonly string[] = [], region: Locator | null = null, least = 0): Promise<void> {
  await layoutSettled(page)
  for (const words of [v.name, v.number, '1958/03/14', ...also]) expect.soft(await unseen(dialog, words), `${when}：「${words}」`).toBeNull()
  for (const name of ['やめる', action]) expect.soft(await hiddenBecause(button(dialog, name)), `${when}：［${name}］`).toBeNull()
  expect.soft(await dialog.evaluate((el) => el.scrollHeight - el.clientHeight), `${when}：窓の全体のはみ出し`).toBeLessThanOrEqual(1)
  if (region !== null) expect.soft(await region.evaluate((el) => el.clientHeight), `${when}：内容の区画の高さ`).toBeGreaterThanOrEqual(least)
}

for (const size of sizes) {
  const at = `${size.width}×${size.height}`
  /** 氏名が最も長い患者の受付で、医師が診察を始めたところ。 */
  const ready = async (browser: Parameters<typeof staffPage>[0], timer: Page) => {
    await sameDay(timer, 150_000)
    const clerk = await staffPage(browser, 'dev-clerk')
    const visit = await prepareLongPatient(clerk.page)
    await clerk.close()
    const doctor = await staffPage(browser, 'dev-doctor')
    await doctor.page.setViewportSize(size)
    await startExamination(doctor.page, visit)
    return { visit, ...doctor }
  }
  /** 送った要求を、答えの届かないまま切る（結果が分からない間にする）。 */
  const lose = (page: Page, path: string) => page.route(path, (route) => (route.request().method() === 'POST' ? route.abort('connectionreset') : route.continue()))

  test(`#821(3)・HZ-503・V-07 の物差しで（${at}。検査12件の指示、最も長い氏名）：検査の指示の確定の窓で、開いた直後・この受付の他の指示を開いて最後まで送った後・結果が分からない間のどれでも、患者と2つのボタンが見える`, async ({ browser, page: timer }) => {
    const { visit, page, close } = await ready(browser, timer)
    await labOrder(page, visit, true)
    await labOrder(page, visit, false)
    await openExam(page, visit)
    await orders(page).getByRole('tab', { name: /^検査（/ }).click()
    await button(pane(page), '内容を確かめて確定する').click()
    const dialog = page.getByRole('dialog', { name: '検査の指示を確定する' })
    const region = dialog.getByRole('region', { name: '確定する検査の指示の内容' })
    await expect(dialog).toBeVisible()
    await expectFits(page, dialog, visit, '開いた直後', '確定する', [], region, 96)
    await button(dialog, '開く').click()
    expect(await region.evaluate((el) => (el.scrollTop = el.scrollHeight) && el.scrollTop), '場面：内容の区画を送れる').toBeGreaterThan(0)
    await expectFits(page, dialog, visit, '最後まで送った後', '確定する', [], region, 96)
    await lose(page, '**/api/lab-orders/*/finalize')
    await button(dialog, '確定する').click()
    const unknown = '確定できたかどうか確かめられませんでした。［確定されたか確かめる］を押してください（同じ内容でもう一度送ります。二重には確定しません）。'
    await expect(button(dialog, '確定されたか確かめる')).toBeVisible()
    await expectFits(page, dialog, visit, '結果が分からない間', '確定されたか確かめる', [unknown], region, 96)
    await close()
  })

  test(`#821(3)・HZ-503・HZ-508・V-07 の物差しで（${at}。検査12件の指示、最も長い氏名）：検査の指示の取消の窓で、開いた直後・「取り違え」を選んだ後・理由を書いた後・結果が分からない間のどれでも、患者と2つのボタンが見える。「取り違え」を選んだ直後は、出し直しの文の全部も見える`, async ({ browser, page: timer }) => {
    const { visit, page, close } = await ready(browser, timer)
    await labOrder(page, visit, true)
    await openExam(page, visit)
    await orders(page).getByRole('tab', { name: /^検査（/ }).click()
    await button(pane(page), '取消にする').click()
    const dialog = page.getByRole('dialog', { name: '検査の指示を取消にする' })
    const region = dialog.getByRole('region', { name: '取消する検査の指示の内容' })
    await expect(dialog).toBeVisible()
    await expectFits(page, dialog, visit, '開いた直後', '取消にする', ['［取消にする］を押せない理由：区分を選んでいません／取消の理由を入れていません'], region, 96)
    await dialog.getByRole('radio', { name: /^取り違え/ }).check()
    await expectFits(
      page, dialog, visit, '取り違えを選んだ後', '取消にする',
      ['取消は、正しい患者への指示ではありません。正しい患者への検査の指示は、まだ出ていません。', 'ZERO の外で控え、次の受診のときに出してください。'], region, 96,
    )
    await dialog.getByRole('textbox', { name: /^取消の理由/ }).fill('架空の理由')
    await expectFits(page, dialog, visit, '理由を書いた後', '取消にする', [], region, 96)
    await lose(page, '**/api/lab-orders/*/cancel')
    await button(dialog, '取消にする').click()
    await expect(button(dialog, '取消されたか確かめる')).toBeVisible()
    await expectFits(page, dialog, visit, '結果が分からない間', '取消されたか確かめる', ['取消できたか確かめられませんでした。［取消されたか確かめる］を押してください（同じ内容でもう一度送ります。二重には取消しません）。'], region, 96)
    await close()
  })

  test(`#821(3)・HZ-125・V-07 の物差しで（${at}。理由500文字、最も長い氏名）：病名の訂正の確定の窓で、開いた直後・最後まで送った後・結果が分からない間のどれでも、患者と2つのボタンが見える`, async ({ browser, page: timer }) => {
    const { visit, page, close } = await ready(browser, timer)
    await apiOk(page, 'POST', `/api/encounters/${visit.encounterId}/diseases`, {
      requestId: crypto.randomUUID(), patientId: visit.patientId, disease: { name: { coded: false, text: '架空の長い名前の病名'.repeat(6) }, modifiers: [], startedOn: '2026-01-01', suspected: false, primary: false, outcome: { kind: 'none' } },
    })
    await openExam(page, visit)
    await orders(page).getByRole('tab', { name: /^病名/ }).click()
    await button(pane(page).getByRole('row').filter({ hasText: '架空の長い名前の病名' }), '訂正する').click()
    const form = pane(page).getByRole('region', { name: /^病名を訂正する/ })
    await form.getByRole('checkbox', { name: '主病' }).check()
    await form.getByRole('textbox', { name: '訂正の理由' }).fill('架空の理由の文。'.repeat(70).slice(0, 500))
    await button(form, '内容を確かめて確定する').click()
    const dialog = page.getByRole('dialog', { name: '病名を訂正する' })
    const region = dialog.getByRole('region', { name: '確定する病名の内容' })
    await expect(dialog).toBeVisible()
    await expectFits(page, dialog, visit, '開いた直後', '確定する', [], region, 96)
    expect(await region.evaluate((el) => (el.scrollTop = el.scrollHeight) && el.scrollTop), '場面：内容の区画を送れる').toBeGreaterThan(0)
    await expectFits(page, dialog, visit, '最後まで送った後', '確定する', [], region, 96)
    await lose(page, '**/api/diseases/*/versions')
    await button(dialog, '確定する').click()
    await expect(button(dialog, '確定されたか確かめる')).toBeVisible()
    await expectFits(page, dialog, visit, '結果が分からない間', '確定されたか確かめる', ['確定できたかどうか確かめられませんでした。［確定されたか確かめる］を押してください（同じ内容でもう一度送ります。二重には付きません）。'], region, 96)
    await close()
  })

  test(`#821(3)・HZ-118・V-07 の物差しで（${at}。同じ受付に長い記録と短い記録の2件、処方・検査・依頼が残る、最も長い氏名）：記録の取消の窓で、開いた直後に、取消す記録の中身の先頭（S の文）・「元に戻せません」・残る処方と検査の指示と依頼の件数（読めないときは、そのこと）・「正しい患者への書き直しではありません」の文の全部が、送らずに見える。理由を書いた後・取消している間も、患者と2つのボタンが見える`, async ({ browser, page: timer }) => {
    const { visit, page, close } = await ready(browser, timer)
    await prescribe(page, { ...visit, birthDate: '1958-03-14' }, 1)
    await labOrder(page, visit, true)
    await finalizeRequest(page, visit, short('架空'))
    // 記録1は長く、記録2は S・O・A・P が1行ずつ（短い記録でも、区画の中の版の後ろの文は送らないと見えない）
    const texts = (n: number): Soap => ({ subjective: n === 1 ? '架空の訴え1。'.padEnd(200, '長い訴えの文。') : '架空の訴え2。', objective: `所見${n}`, assessment: `評価${n}`, plan: `計画${n}` })
    await physicianRecord(page, visit, texts(1))
    const finished = await apiOk(page, 'GET', `/api/encounters/${visit.encounterId}`)
    await apiOk(page, 'POST', `/api/encounters/${visit.encounterId}/status-reverts`, { requestId: crypto.randomUUID(), patientId: visit.patientId, fromStatus: 'examination_finished', toStatus: 'in_examination', expectedSequence: finished.statusSequence, reason: '架空の理由' })
    await physicianRecord(page, visit, texts(2))
    await openExam(page, visit)
    /** 残る件数は3つの別々の読みから来る。読み終える前に窓を開くと、窓は設計どおり「確かめられませんでした」と書くので、タブに件数が出てから開く。 */
    const counted = async (...names: string[]) => {
      for (const name of names) await expect(orders(page).getByRole('tab', { name: new RegExp(`^${name}（下書き 0・確定 1[・）]`) }), `場面：${name}の件数を読めている`).toBeVisible()
    }
    await counted('処方', '検査', '依頼')
    const cancels = page.getByRole('region', { name: '記録（SOAP）' }).getByRole('button', { name: '取消にする', exact: true })
    await expect(cancels, '場面：取消せる記録が2件').toHaveCount(2)
    const dialog = page.getByRole('dialog', { name: '記録を取消にする' })
    const region = dialog.getByRole('region', { name: '取消する記録の内容' })
    const notRewrite = '取消は、正しい患者への書き直しではありません。別の患者の記録なら、取消の後に、正しい患者の同じ日の受付を開き、［取消した記録を写して書き直す］を押してください。'
    const left = ['取消は元に戻せません。', '処方 1件・検査の指示 1件・依頼 1件は、取消されずに残ります。']
    for (const n of [1, 2]) {
      await cancels.nth(n - 1).click()
      await expect(dialog).toBeVisible()
      await expectFits(page, dialog, visit, `記録${n}を開いた直後`, '取消にする', [`記録${n}　第1版`, `架空の訴え${n}。`, notRewrite, ...left], region, 96)
      for (const other of [1, 2].filter((x) => x !== n)) await expect(dialog, '押していないほうの記録の中身').not.toContainText(`架空の訴え${other}。`)
      if (n === 1) await button(dialog, 'やめる').click()
    }
    await dialog.getByRole('textbox', { name: /^取消の理由/ }).fill('架空の理由\n2行目')
    await expectFits(page, dialog, visit, '理由を書いた後', '取消にする', ['架空の訴え2。', notRewrite, ...left], region, 96)
    // 残る処方・検査・依頼の文は、中身の後ろ（区画の中）。送れば全部読める
    await region.evaluate((el) => (el.scrollTop = el.scrollHeight))
    await expectFits(page, dialog, visit, '最後まで送った後', '取消にする', ['取消さないと、管理栄養士の一覧に出たままです', '別の日の受付には書き直せません。', notRewrite, ...left], region, 96)
    for (const text of ['この受付の処方（確定 1件', 'この受付の検査の指示（確定 1 件）', 'この受付の栄養指導の依頼（確定 1 件）']) await expect(region).toContainText(text)
    let answer: () => void = () => undefined
    const held = new Promise<void>((resolve) => (answer = resolve))
    await page.route('**/api/records/*/void', async (route) => {
      await held
      await route.continue()
    })
    await button(dialog, '取消にする').click()
    await expect(dialog.getByText('取消しています…')).toBeVisible()
    await expectFits(page, dialog, visit, '取消している間', '取消にする', [notRewrite, ...left], region, 96)
    answer()
    await expect(dialog).toHaveCount(0)
    const versions = (await apiOk(page, 'GET', `/api/encounters/${visit.encounterId}/records`)).finalizedVersions as Json[]
    expect(versions.map((x) => [String(x.subjective).slice(0, 7), x.voiding != null]).sort(), '取消されたのは、窓で見た記録2だけ').toEqual([['架空の訴え1。', false], ['架空の訴え2。', true]])
    // 検査の指示を読めないとき：「残っていない」と読ませず、読めなかったことも送らずに見える（残る処方・依頼の件数と一緒に出る、いちばん長い形）
    await page.route('**/api/encounters/*/lab-orders', (route) => (route.request().method() === 'GET' ? route.fulfill({ status: 500, body: '' }) : route.continue()))
    await openExam(page, visit)
    await expect(orders(page).getByRole('tab', { name: /^検査（読み込めませんでした）/ }), '場面：検査の指示を読めない').toBeVisible()
    await counted('処方', '依頼')
    await cancels.first().click()
    await expect(dialog).toBeVisible()
    await expectFits(page, dialog, visit, '検査の指示を読めないとき', '取消にする', ['架空の訴え1。', '取消は元に戻せません。', '処方 1件・依頼 1件は、取消されずに残ります。', '検査の指示が残っているかは、確かめられませんでした。', notRewrite], region, 96)
    await close()
  })

  test(`#821(3)・V-07 の物差しで（${at}。最も長い氏名）：中身の区画を持たない、記録の下書きの破棄の窓で、開いた直後・理由を書いた後に、患者・取り返しのつかないことの文・2つのボタンが、送らずに見える`, async ({ browser, page: timer }) => {
    const { visit, page, close } = await ready(browser, timer)
    await physicianDraft(page, visit, { subjective: '架空の訴え', objective: '', assessment: '', plan: '' })
    await openExam(page, visit)
    await button(page.locator('footer'), '下書きを破棄する').click()
    const dialog = page.getByRole('dialog', { name: '下書きを破棄する' })
    await expect(dialog).toBeVisible()
    const text = '破棄した下書きは戻せません。破棄したことと理由は記録に残ります。保存していない変更も破棄されます。'
    await expectFits(page, dialog, visit, '開いた直後', '破棄する', [text])
    await dialog.getByRole('textbox', { name: /^破棄の理由/ }).fill('架空の理由')
    await expectFits(page, dialog, visit, '理由を書いた後', '破棄する', [text])
    await close()
  })
}
