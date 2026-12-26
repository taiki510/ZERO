// #1126（M3-09b 栄養指導の記録の画面。リスクA）の通し試験。実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。
// 設計は docs/specs/nutrition-records.md 15節。偽の API の画面の試験（web/src/nutritionRecords/*.acceptance.test.tsx）では見つからない、画面とサーバーの組み合わせだけを見る：
//   NG-U15（依頼から取消の確かめまで1本。手数の目標）、NG-U2 の1本、NG-U5（端末の時計）、NG-U6、NG-U13、NG-U14（実物の時系列）、NG-U16(1)、NG-U19、HZ-010・HZ-007（2つのタブ）。
// 前の日の受付は画面・API から作れないので、NG-U16(1) は同じ日の2つの受付で見る（日付の違う受付は画面の試験）。
// 開発用の管理栄養士は1人なので、同僚の記録・書きかけが混ざる場合は画面の試験とサーバーの試験で見る。
// 架空の患者だけを使う。動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e nutrition-records
import type { Page } from '@playwright/test'
import { caseMeter, type SceneCount } from './support/caseMeter.ts'
import { resizeAndSettle } from './support/layout.ts'
import { expect, test } from './support/test.ts'
import {
  acceptedRequest, addEncounter, api, apiOk, button, card, draftRecord, expectText, field, finalizedRecord, finalizeRequest, formRadio, hhmm, hiddenBecause, main, minutesField, nav, nHeading, nvHeading,
  openByNav, openExam, openFromUnread, openPatient, openRequest, openRequestTab, openUnread, physicianRecord, prepareVisit, recordsOf, referencePanel, referenceTab, requestHeading, rowOf, sameDay, short, soap, staffPage,
  startExamination, timeField, uniqueKana, type Request, type Staff, type Visit,
} from './support/nutrition.ts'

test.use({ viewport: { width: 1366, height: 768 } })

const startWriting = (page: Page) => button(main(page), '栄養指導の記録を書き始める')
const finalizeButton = (page: Page) => button(main(page), '内容を確かめて確定する')
/** 4欄・時間・形を入れる（時刻は直さない）。 */
async function fillAll(page: Page, name: string): Promise<void> {
  await field(page, 'S').fill(`${name}の訴え`)
  await field(page, 'O').fill(`${name}の所見`)
  await field(page, 'A').fill(`${name}の評価`)
  await field(page, 'P').fill(`${name}の計画`)
  await minutesField(page).fill('30')
  await formRadio(page, '個別').check()
}
/** 確定・取消・破棄などの窓で、理由があれば入れ、右端の実行のボタンを押す。 */
async function run(page: Page, name: string | RegExp, reason?: string): Promise<void> {
  const dialog = page.getByRole('dialog')
  await expect(dialog).toHaveCount(1)
  if (reason !== undefined) await dialog.getByRole('textbox').last().fill(reason)
  await button(dialog, name).click()
  await expect(dialog).toHaveCount(0)
}
/** 今フォーカスのある要素の文字（body なら空）。 */
const focusedText = (page: Page) => page.evaluate(() => (document.activeElement === null || document.activeElement === document.body ? '' : ((document.activeElement as HTMLElement).innerText ?? '').replace(/\s+/g, '')))
/** 完了の知らせにフォーカスがある（知らせが目に入り、body に落ちない）。 */
async function expectFocusOnNotice(page: Page, notice: string): Promise<void> {
  await expect.poll(() => focusedText(page), { message: `「${notice}」の知らせにフォーカスがない` }).toContain(notice)
}
const recordRowsOnServer = async (staff: Page, v: Visit, encounterId = v.encounterId) => {
  const r = await recordsOf(staff, v.patientId, encounterId)
  return { drafts: r.myDrafts.length, finalized: r.finalizedVersions.length }
}
/** 手数（入力の文字を除く。目標は 15.12 の表）。 */
const hands = (s: SceneCount) => s.operations - s.entries

async function people(browser: Parameters<typeof staffPage>[0], kana = uniqueKana()): Promise<{ v: Visit; doctor: Staff; dietitian: Staff }> {
  const clerk = await staffPage(browser, 'dev-clerk')
  const v = await prepareVisit(clerk.page, '架空 春子', '1958-03-14', kana)
  await clerk.close()
  const doctor = await staffPage(browser, 'dev-doctor')
  await startExamination(doctor.page, v)
  return { v, doctor, dietitian: await staffPage(browser, 'dev-dietitian') }
}

test('NG-U15・NG-U9（未読の一覧と診察画面の札・参照のタブの、4つの状態）・HZ-517：依頼を引き受けて書いて確定 → 医師の未読 → 読んだ → 訂正 → 訂正あり（未読）→ 読んだ → 取消 → 取消（未確かめ）→ 確かめる、が1本で通る。手数が目標（書き始め 2・確定 4・読む 4）に収まる', async ({ browser, page }) => {
  await sameDay(page, 420_000)
  const { v, doctor, dietitian } = await people(browser)
  const d = dietitian.page
  const m = doctor.page
  await finalizeRequest(m, v, short('架空の間食'))

  // 管理栄養士：引き受ける → 書き始める（目標 2）
  const writing = caseMeter(d)
  await openRequest(d, v)
  await button(d, '依頼を引き受ける').click()
  await expect(d.getByText(/依頼を引き受けました（\d\d:\d\d）。/).first()).toBeVisible()
  const write = button(d, '栄養指導の記録を書く')
  await expect(write).toBeEnabled()
  await writing.scene('栄養指導の記録を書き始める', '管理栄養士')
  await writing.click(write)
  await writing.ready(nHeading(d, v))
  await writing.click(startWriting(d))
  await writing.ready(field(d, 'S'))
  await expect(field(d, 'S')).toBeFocused()
  for (const letter of ['S', 'O', 'A', 'P'] as const) await field(d, letter).fill(`架空の${letter}の文`)

  // 書き終えた → 確定する（目標 4）
  await writing.scene('書き終えた記録を確定する', '管理栄養士')
  await writing.click(minutesField(d))
  await writing.type(minutesField(d), '30')
  await writing.click(formRadio(d, '個別'))
  await writing.click(finalizeButton(d))
  const confirm = d.getByRole('dialog')
  for (const t of [v.number, v.name, '1958/03/14', '架空の間食の目的', '架空のSの文', '架空のPの文', '30分', '個別', '書き始めた時刻のままです']) await expect(confirm).toContainText(t)
  await writing.click(button(confirm, '確定する'))
  await writing.ready(d.getByText(/栄養指導の記録を確定しました/).first())
  await expectText(d, '依頼した医師の画面に「未読」と出ます。')

  // 医師：診察画面の札と参照のタブに「未読」
  await openExam(m, v)
  const pane = await openRequestTab(m)
  await expect(pane).toContainText('栄養指導の記録あり（未読）')
  await expect(referenceTab(m)).toContainText('未読 1')
  // 未読の一覧から読む（目標 4）
  const reading = caseMeter(m)
  const place = button(nav(m), /^栄養指導の記録・未読/)
  await reading.scene('依頼した医師が未読の記録を読む', '医師')
  await reading.click(place)
  await reading.ready(rowOf(m, v))
  await expect(rowOf(m, v)).toContainText('未読')
  await expect(rowOf(m, v)).toContainText('1958/03/14')
  await reading.click(rowOf(m, v))
  await reading.click(button(m, '患者を開いて記録を読む'))
  await reading.ready(nvHeading(m, v))
  await expect(main(m)).toContainText('架空のSの文')
  await reading.click(button(main(m), '読んだ'))
  await reading.ready(m.getByText(/読んだと記録しました（\d\d:\d\d）。/).first())
  await button(m, '未読の一覧に戻る').click()
  await expect(rowOf(m, v)).toHaveCount(0)

  // 管理栄養士：訂正する
  await button(card(d, '架空のPの文'), '訂正する').click()
  await d.getByRole('textbox', { name: /訂正の理由/ }).fill('架空の書き誤り')
  await field(d, 'P').fill('直した計画の文')
  await button(d, '下書きを保存する').click()
  await button(d, '内容を確かめて訂正を確定する').click()
  await run(d, /確定する$/)
  await expectText(d, '訂正を確定しました')

  // 医師：未読の一覧・札とも「訂正あり（未読）」。札の［記録を読む］から、診察画面を離れずに読む
  await openUnread(m)
  await expect(rowOf(m, v)).toContainText('訂正あり（未読）')
  await openExam(m, v)
  await openRequestTab(m)
  await expect(pane).toContainText('訂正あり（未読）')
  await button(pane, /^記録を読む/).click()
  const panel = referencePanel(m)
  await expect(panel).toContainText('直した計画の文')
  await expect(panel).toContainText('訂正あり（未読）')
  await expect(m.getByRole('heading', { name: new RegExp(`診察\\s+対象：患者ID ${v.number}`) })).toBeVisible()
  await button(panel, '読んだ').click()
  await expect(button(panel, '読んだ')).toHaveCount(0)
  await expect(pane).not.toContainText('訂正あり（未読）')
  await expect(referenceTab(m)).not.toContainText('未読')

  // 管理栄養士：取消す
  await button(card(d, '直した計画の文'), '取消にする').click()
  await run(d, '取消にする', '架空の取消の理由')
  await expectText(d, '依頼は記録なしに戻りました。')

  // 医師：未読の一覧と診察画面の札の両方に「取消（未確かめ）」。取消した中身は、開くまで出ない
  await openUnread(m)
  await expect(rowOf(m, v)).toContainText('取消（未確かめ）')
  await openExam(m, v)
  await openRequestTab(m)
  await expect(pane).toContainText('取消（未確かめ）')
  await expect(referenceTab(m)).toContainText('未読 1')
  await openFromUnread(m, v)
  await expect(main(m)).toContainText('前に読んだ記録が取消されました。')
  await expect(main(m)).toContainText('架空の取消の理由')
  await expect(m.locator('body')).not.toContainText('直した計画の文')
  await button(m, '取消を確かめたと記録する').click()
  await expect(button(m, '取消を確かめたと記録する')).toHaveCount(0)
  await openUnread(m)
  await button(m, '一覧を読み直す').click()
  await expect(rowOf(m, v)).toHaveCount(0)
  await openExam(m, v)
  await openRequestTab(m)
  await expect(pane).toContainText('引き受け済み（記録なし）')
  await expect(pane).not.toContainText('取消（未確かめ）')

  const counts = [...(await writing.finish()), ...(await reading.finish())]
  expect(counts.map((s) => [s.id, hands(s)]), '手数（文の入力を除く。15.12 の目標 2・4・4 以内）').toEqual([
    ['栄養指導の記録を書き始める', 2],
    ['書き終えた記録を確定する', 4],
    ['依頼した医師が未読の記録を読む', 4],
  ])
  await dietitian.close()
  await doctor.close()
})

test('NG-U2（作成・保存・確定で送った値）・NG-U5（端末の時計がずれているとき）・HZ-532：受付が2つ・依頼が2つある患者で、端末の時計が1時間ずれていても、選んだ受付と依頼に、画面に出した文と、サーバーの時刻で書かれる', async ({ browser, page }) => {
  await sameDay(page, 240_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const v = await prepareVisit(clerk.page, '架空 春子', '1958-03-14', uniqueKana())
  const second = await addEncounter(clerk.page, v.patientId, true)
  await clerk.close()
  const doctor = await staffPage(browser, 'dev-doctor')
  // 1時間進める。進めると端末だけ翌日になる時間帯は、1時間戻す（端末の日付が違う場合は、ここでは見ない）
  const ahead = new Date(Date.now() + 3600_000)
  const shifted = hhmm(ahead) < hhmm(new Date()) ? new Date(Date.now() - 3600_000) : ahead
  const dietitian = await staffPage(browser, 'dev-dietitian', shifted)
  await startExamination(doctor.page, v)
  const other = await acceptedRequest(doctor.page, dietitian.page, v, short('甲'))
  const chosen = await acceptedRequest(doctor.page, dietitian.page, v, short('乙'))
  await doctor.close()

  const d = dietitian.page
  await openByNav(d, v)
  // どちらの受付も依頼も、選ぶまで書き始められない
  await expect(startWriting(d)).toBeDisabled()
  const detail = await apiOk(d, 'GET', `/api/patients/${v.patientId}/nutrition-requests/linkable`)
  const encounters = detail.encounters as { encounterId: string; acceptedAt: string }[]
  expect(encounters.map((e) => e.encounterId).sort()).toEqual([v.encounterId, second].sort())
  // 受付の行は時刻で見分けるが、続けて作った2つは同じ分になりうるので、並び（新しい順）の位置で選ぶ
  const index = encounters.findIndex((e) => e.encounterId === second)
  const visits = main(d).getByRole('radio', { name: /^(?!.*目的).*(受付|\d\d:\d\d)/s })
  await expect(visits.first()).toBeVisible()
  await visits.nth(index).check()
  await main(d).getByRole('radio', { name: /乙の目的/ }).check()
  const posted = d.waitForRequest((r) => r.method() === 'POST' && new URL(r.url()).pathname.endsWith('/nutrition-records'))
  await startWriting(d).click()
  const request = await posted
  expect(new URL(request.url()).pathname).toBe(`/api/encounters/${second}/nutrition-records`)
  expect(request.postDataJSON()).toMatchObject({ patientId: v.patientId, nutritionRequestId: chosen.id })
  await expect(field(d, 'S')).toBeVisible()

  // 既定の時刻は、サーバーの時刻（端末の時計でない）
  const [draft] = (await recordsOf(d, v.patientId, second)).myDrafts
  expect(Math.abs(Date.parse(draft!.clinicalAt) - Date.now()), 'サーバーが入れた時刻が今から5分より離れている').toBeLessThan(5 * 60_000)
  await expect(timeField(d)).toHaveValue(hhmm(draft!.clinicalAt))

  await fillAll(d, '乙の記録')
  await button(d, '下書きを保存する').click()
  await expect(d.getByText(/保存しました（\d\d:\d\d）/).first()).toBeVisible()
  await finalizeButton(d).click()
  await expect(d.getByRole('dialog')).toContainText('乙の目的')
  await run(d, '確定する')
  await expectText(d, '栄養指導の記録を確定しました')
  const written = await recordsOf(d, v.patientId, second)
  expect(written.finalizedVersions.map((r) => [r.nutritionRequest?.nutritionRequestId, r.subjective, r.objective, r.assessment, r.plan, r.guidanceMinutes, r.guidanceForm, r.clinicalAt])).toEqual([
    [chosen.id, '乙の記録の訴え', '乙の記録の所見', '乙の記録の評価', '乙の記録の計画', 30, 'individual', draft!.clinicalAt],
  ])
  // 選ばなかった受付・依頼には、何も書かれていない
  expect(await recordRowsOnServer(d, v)).toEqual({ drafts: 0, finalized: 0 })
  const untouched = await apiOk(d, 'GET', `/api/nutrition-requests/${other.id}`)
  expect(((untouched.records as { finalized: unknown[] }).finalized ?? []).length).toBe(0)
  await dietitian.close()
})

test('NG-U6・HZ-516：書きかけがある間、医師の依頼の取消は止まり、書いた管理栄養士に頼む文が出る。破棄した後は取消でき、取消した依頼の画面に書く入口が出ない', async ({ browser, page }) => {
  await sameDay(page, 300_000)
  const { v, doctor, dietitian } = await people(browser)
  const m = doctor.page
  const d = dietitian.page
  const r = await acceptedRequest(m, d, v, short('架空の間食'))
  // 医師は、書きかけができる前の札を開いたまま
  await openExam(m, v)
  const pane = await openRequestTab(m)
  await expect(button(pane, '取消にする')).toBeVisible()
  await draftRecord(d, v, r.id, soap('書きかけ'))

  await button(pane, '取消にする').click()
  const dialog = m.getByRole('dialog', { name: '栄養指導の依頼を取消にする' })
  await dialog.getByRole('radio').first().check()
  if ((await dialog.getByRole('textbox').count()) > 0) await dialog.getByRole('textbox').last().fill('架空の理由')
  await button(dialog, '取消にする').click()
  await expectText(m, '栄養指導の記録があるため、取消できません。', '書いた管理栄養士（架空 栄養士）に直接伝えて')
  // 依頼は取消されていない。書きかけも残っている
  expect((await apiOk(d, 'GET', `/api/nutrition-requests/${r.id}`)).cancelled).toBe(false)
  expect(await recordRowsOnServer(d, v)).toEqual({ drafts: 1, finalized: 0 })
  if ((await dialog.count()) > 0) await button(dialog, 'やめる').click()
  // 読み直した札では、取消のボタンの代わりに同じ文が出る（医師に、書きかけの中身は出ない）
  await button(pane, '読み直す').first().click()
  await expect(button(pane, '取消にする')).toHaveCount(0)
  await expect(pane).toContainText('書いた管理栄養士（架空 栄養士）に直接伝えて')
  await expect(m.locator('body')).not.toContainText('書きかけの訴え')

  // 管理栄養士：依頼の画面の［書きかけの記録を開く］から、破棄する
  await openRequest(d, v)
  await button(d, '書きかけの記録を開く').click()
  await expect(field(d, 'S')).toHaveValue('書きかけの訴え')
  await button(d, '下書きを破棄する').click()
  await run(d, /破棄/, '架空の破棄の理由')
  await expect(field(d, 'S')).toHaveCount(0)
  expect(await recordRowsOnServer(d, v)).toEqual({ drafts: 0, finalized: 0 })

  // 医師：取消できる
  await button(pane, '読み直す').first().click()
  await button(pane, '取消にする').click()
  await dialog.getByRole('radio').first().check()
  if ((await dialog.getByRole('textbox').count()) > 0) await dialog.getByRole('textbox').last().fill('架空の理由')
  await button(dialog, '取消にする').click()
  await expect(dialog).toHaveCount(0)
  expect((await apiOk(d, 'GET', `/api/nutrition-requests/${r.id}`)).cancelled).toBe(true)
  // 管理栄養士：取消された依頼の画面に、書く入口がない
  await openRequest(d, v)
  await expect(main(d)).toContainText('取消')
  await expect(button(d, /栄養指導の記録を書く|書きかけの記録を開く/)).toHaveCount(0)
  await dietitian.close()
  await doctor.close()
})

for (const gap of [100, 200]) {
  test(`NG-U13（引き受けの2回押し。${gap}ミリ秒の間）：［依頼を引き受ける］と同じ場所を2回押しても、記録の画面へ移らず、記録もできず、フォーカスは完了の知らせにある`, async ({ browser, page }) => {
    await sameDay(page, 120_000)
    const { v, doctor, dietitian } = await people(browser)
    await finalizeRequest(doctor.page, v, short('架空の間食'))
    await doctor.close()
    const d = dietitian.page
    await openRequest(d, v)
    const accept = button(d, '依頼を引き受ける')
    const box = (await accept.boundingBox())!
    // 中央と、ボタンの端の点の両方で
    const at = gap === 100 ? { x: box.x + box.width / 2, y: box.y + box.height / 2 } : { x: box.x + box.width - 3, y: box.y + box.height - 3 }
    await d.mouse.click(at.x, at.y)
    await d.waitForTimeout(gap)
    await d.mouse.click(at.x, at.y)
    await expect(d.getByText(/依頼を引き受けました（\d\d:\d\d）。/).first()).toBeVisible()
    // 完了の知らせが出た直後（ボタンが入れ替わった直後）にも、もう一度同じ場所を押す
    await d.mouse.click(at.x, at.y)
    await expectFocusOnNotice(d, '依頼を引き受けました')
    await d.waitForTimeout(1000)
    await expect(requestHeading(d, v)).toBeVisible()
    await expect(nHeading(d, v)).toHaveCount(0)
    expect(await recordRowsOnServer(d, v)).toEqual({ drafts: 0, finalized: 0 })
    // 落ち着いた後は押せる
    await button(d, '栄養指導の記録を書く').click()
    await expect(nHeading(d, v)).toBeVisible()
    await dietitian.close()
  })
}

test('NG-U13（書き始め・確定・訂正・訂正の破棄・取消・［読んだ］の後と、窓を［やめる］で閉じた後）：フォーカスが 15.12 のとおりにあり、body に落ちない', async ({ browser, page }) => {
  await sameDay(page, 300_000)
  const { v, doctor, dietitian } = await people(browser)
  const d = dietitian.page
  const m = doctor.page
  await acceptedRequest(m, d, v, short('架空の間食'))
  await openRequest(d, v)
  await button(d, '栄養指導の記録を書く').click()
  await startWriting(d).click()
  await expect(field(d, 'S')).toBeFocused()
  await fillAll(d, '初め')
  const save = button(d, '下書きを保存する')
  await save.click()
  await expect(d.getByText(/保存しました（\d\d:\d\d）/).first()).toBeVisible()
  await expect(save, '保存でフォーカスが動いた').toBeFocused()

  await finalizeButton(d).click()
  await button(d.getByRole('dialog'), 'やめる').click()
  await expect(finalizeButton(d), '確定の窓を閉じた後').toBeFocused()
  await finalizeButton(d).click()
  await run(d, '確定する')
  await expectFocusOnNotice(d, '栄養指導の記録を確定しました')

  const first = card(d, '初めの計画')
  await button(first, '取消にする').click()
  await button(d.getByRole('dialog'), 'やめる').click()
  await expect(button(first, '取消にする'), '取消の窓を閉じた後').toBeFocused()
  await button(first, '訂正する').click()
  const reason = d.getByRole('textbox', { name: /訂正の理由/ })
  await expect(reason, '［訂正する］の後').toBeFocused()
  await button(d, '訂正をやめる（下書きを破棄）').click()
  await run(d, /破棄/, '架空の破棄の理由')
  await expect.poll(() => focusedText(d), { message: '訂正の下書きの破棄の後、フォーカスが body に落ちた' }).not.toBe('')

  await button(first, '訂正する').click()
  await reason.fill('架空の書き誤り')
  await field(d, 'P').fill('直した計画')
  await button(d, '下書きを保存する').click()
  await button(d, '内容を確かめて訂正を確定する').click()
  await run(d, /確定する$/)
  await expectFocusOnNotice(d, '訂正を確定しました')

  await openFromUnread(m, v)
  await button(main(m), '読んだ').click()
  await expectFocusOnNotice(m, '読んだと記録しました')

  await button(card(d, '直した計画'), '取消にする').click()
  await run(d, '取消にする', '架空の取消の理由')
  await expectFocusOnNotice(d, '依頼は記録なしに戻りました')
  await dietitian.close()
  await doctor.close()
})

test('NG-U14：栄養指導の記録・医師の記録・依頼が混ざった患者の［過去の記録］が、医師・看護師・管理栄養士のどれでも開き、栄養指導の記録の行（依頼・時間・形・4欄）が出る', async ({ browser, page }) => {
  await sameDay(page, 240_000)
  const { v, doctor, dietitian } = await people(browser)
  const r = await acceptedRequest(doctor.page, dietitian.page, v, short('架空の間食'))
  await finalizedRecord(dietitian.page, v, r.id, soap('依頼のある指導'))
  await finalizedRecord(dietitian.page, v, null, soap('依頼のない指導'))
  await physicianRecord(doctor.page, v, soap('医師の記録'))
  const nurse = await staffPage(browser, 'dev-nurse')
  for (const [who, staff] of [['医師', doctor], ['看護師', nurse], ['管理栄養士', dietitian]] as const) {
    const p = staff.page
    await openPatient(p, v)
    await button(nav(p), '過去の記録').click()
    const list = main(p).getByRole('list', { name: /診療の日時の新しい順/ })
    const linked = list.getByRole('listitem').filter({ hasText: '依頼のある指導の計画' })
    await expect(linked, `${who}：依頼のある記録の行`).toHaveCount(1)
    for (const t of ['栄養指導の記録', '架空 栄養士', '架空 医師', '30分', '個別', '依頼のある指導の訴え']) await expect(linked, `${who}：${t}`).toContainText(t)
    const without = list.getByRole('listitem').filter({ hasText: '依頼のない指導の計画' })
    await expect(without, `${who}：依頼のない記録の行`).toHaveCount(1)
    await expect(without, `${who}：依頼のない記録`).toContainText('依頼なし')
    // 確定した医師の記録は、3つの職種のどれでも読める（REQ-701 の表の「患者の過去の記録（時系列）を読む（REQ-302）」、設計メモ 8節）。書く・直す入口は、医師のほかには出ない
    const physicians = list.getByRole('listitem').filter({ hasText: '医師の記録の計画' })
    await expect(physicians, `${who}：医師の記録`).toHaveCount(1)
    await expect(button(physicians, /訂正する|取消にする|追記|画面で開く/), `${who}：医師の記録に書く入口`).toHaveCount(who === '医師' ? 1 : 0)
    // 未読の印は、依頼した医師にだけ出る
    if (who === '医師') await expect(linked).toContainText('未読')
    else await expect(linked, `${who}：未読と出さない`).not.toContainText('未読')
  }
  await nurse.close()
  await dietitian.close()
  await doctor.close()
})

test('NG-U16(1)（同じ日の2つの受付で。日付の違う受付は画面の試験）・HZ-531：選んだ依頼の書きかけがほかの受付にあると、書く代わりにその書きかけが開き、もう1つの受付に記録が増えない。左の列からも、書きかけの並びが先に出る', async ({ browser, page }) => {
  await sameDay(page, 240_000)
  const clerk = await staffPage(browser, 'dev-clerk')
  const v = await prepareVisit(clerk.page, '架空 春子', '1958-03-14', uniqueKana())
  const doctor = await staffPage(browser, 'dev-doctor')
  const dietitian = await staffPage(browser, 'dev-dietitian')
  const d = dietitian.page
  await startExamination(doctor.page, v)
  const r = await acceptedRequest(doctor.page, d, v, short('架空の間食'))
  await doctor.close()
  await draftRecord(d, v, r.id, soap('続き'))
  const second = await addEncounter(clerk.page, v.patientId, true)
  await clerk.close()

  await openRequest(d, v)
  await expect(button(d, '栄養指導の記録を書く')).toHaveCount(0)
  await button(d, '書きかけの記録を開く').click()
  await expect(nHeading(d, v)).toBeVisible()
  await expect(field(d, 'S')).toHaveValue('続きの訴え')
  expect(await recordRowsOnServer(d, v)).toEqual({ drafts: 1, finalized: 0 })
  expect(await recordRowsOnServer(d, v, second), 'もう1つの受付に記録ができた').toEqual({ drafts: 0, finalized: 0 })

  // 左の列から：今日の受付が1つでないので、自動で決めずに並びを出す
  for (const height of [660, 768]) {
    await d.setViewportSize({ width: 1366, height })
    await openByNav(d, v)
    await expectText(d, 'この患者には、あなたの書きかけの記録があります。同じ指導の続きなら、書きかけを開いてください。')
    const open = button(main(d), /^開く/)
    await expect(open).toHaveCount(1)
    expect(await hiddenBecause(open), `1366×${height}：［開く］の全部が見えない`).toBeNull()
    await expect(startWriting(d)).toHaveCount(0)
  }
  await button(main(d), /^開く/).click()
  await expect(field(d, 'S')).toHaveValue('続きの訴え')
  expect(await recordRowsOnServer(d, v, second)).toEqual({ drafts: 0, finalized: 0 })
  await dietitian.close()
})

test('NG-U19（同僚の記録は置かない）・HZ-519：書きかけがある受付でも、左の列からも［過去の記録］からも、自分の確定した記録の取消まで進め、書きかけの中身は残る', async ({ browser, page }) => {
  await sameDay(page, 300_000)
  const { v, doctor, dietitian } = await people(browser)
  const d = dietitian.page
  const r = await acceptedRequest(doctor.page, d, v, short('架空の間食'))
  await doctor.close()
  await finalizedRecord(d, v, r.id, soap('一つ目'))
  await finalizedRecord(d, v, null, soap('二つ目'))
  await draftRecord(d, v, r.id, soap('続き'))

  // 左の列から：書きかけが開く。保存していない入力があるままタブを移っても、取消に着ける
  await openByNav(d, v)
  await expect(field(d, 'S')).toHaveValue('続きの訴え')
  await field(d, 'P').fill('書き足した計画')
  for (const height of [768, 660]) {
    await resizeAndSettle(d, { width: 1366, height })
    await main(d).getByRole('tab', { name: /^確定した記録（2件/ }).click()
    for (const [name, target] of [
      ['書きかけのタブ', main(d).getByRole('tab', { name: /^書きかけ（1件/ })],
      ['先頭の札の［訂正する］', button(main(d), '訂正する').first()],
      ['先頭の札の［取消にする］', button(main(d), '取消にする').first()],
    ] as const) expect(await hiddenBecause(target), `1366×${height}：${name}の全部が見えない`).toBeNull()
  }
  await button(card(d, '一つ目の計画'), '取消にする').click()
  await run(d, '取消にする', '架空の取消の理由')
  await expect(main(d).getByRole('tab', { name: '確定した記録（1件・取消 1件）', exact: true })).toBeVisible() // 取消した記録は、件数に数えず「取消」に数える（15.2 の表）
  let now = await recordsOf(d, v.patientId, v.encounterId)
  expect(now.myDrafts.map((x) => [x.subjective, x.plan]), '書きかけの中身').toEqual([['続きの訴え', '書き足した計画']])

  // ［過去の記録］から：書きかけでなく、選んだ記録の札が開く
  await button(nav(d), '過去の記録').click()
  const item = main(d).getByRole('list', { name: /診療の日時の新しい順/ }).getByRole('listitem').filter({ hasText: '二つ目の計画' })
  await button(item, '栄養指導の画面で開く').click()
  await expect(nHeading(d, v)).toBeVisible()
  await expect(field(d, 'S')).toHaveCount(0)
  await button(card(d, '二つ目の計画'), '取消にする').click()
  await run(d, '取消にする', '架空の取消の理由')
  now = await recordsOf(d, v.patientId, v.encounterId)
  expect(now.myDrafts.map((x) => [x.subjective, x.objective, x.assessment, x.plan]), '書きかけの中身').toEqual([['続きの訴え', '続きの所見', '続きの評価', '書き足した計画']])
  await main(d).getByRole('tab', { name: /^書きかけ（1件/ }).click()
  await expect(field(d, 'P')).toHaveValue('書き足した計画')
  await dietitian.close()
})

test('HZ-010・HZ-007（同じ読みの2人を2つのタブで開いたとき）：あとから開いた患者に引きずられず、それぞれのタブの患者・依頼に書かれる。医師の未読の一覧でも、行の患者の記録が開く', async ({ browser, page }) => {
  await sameDay(page, 300_000)
  const kana = uniqueKana()
  const { v: first, doctor, dietitian } = await people(browser, kana)
  const clerk = await staffPage(browser, 'dev-clerk')
  const twin = await prepareVisit(clerk.page, '架空 晴子', '1961-07-02', kana)
  await clerk.close()
  await startExamination(doctor.page, twin)
  const d = dietitian.page
  const requests: [Visit, Request][] = []
  for (const x of [first, twin]) requests.push([x, await acceptedRequest(doctor.page, d, x, short(x.name))])
  const other = await d.context().newPage()
  await other.goto('/')
  const tabs: [Page, Visit][] = [[d, first], [other, twin]]
  for (const [tab, x] of tabs) {
    await openRequest(tab, x)
    await button(tab, '栄養指導の記録を書く').click()
    await expect(nHeading(tab, x)).toBeVisible()
  }
  // 先に開いたタブから順に、書いて確定する
  for (const [tab, x] of tabs) {
    await startWriting(tab).click()
    await fillAll(tab, x.name)
    await finalizeButton(tab).click()
    await expect(tab.getByRole('dialog')).toContainText(x.number)
    await run(tab, '確定する')
    await expectText(tab, '栄養指導の記録を確定しました')
  }
  for (const [x, r] of requests) {
    const written = await recordsOf(d, x.patientId, x.encounterId)
    expect(written.finalizedVersions.map((y) => [y.subjective, y.nutritionRequest?.nutritionRequestId]), x.name).toEqual([[`${x.name}の訴え`, r.id]])
  }
  // 医師：行を続けて開いても、開いた行の患者の記録
  for (const x of [first, twin]) {
    await openFromUnread(doctor.page, x)
    await expect(main(doctor.page)).toContainText(`${x.name}の訴え`)
    await expect(main(doctor.page)).not.toContainText(`${(x === first ? twin : first).name}の訴え`)
  }
  await button(main(doctor.page), '読んだ').click()
  await expectText(doctor.page, '読んだと記録しました')
  await button(doctor.page, '未読の一覧に戻る').click()
  await expect(rowOf(doctor.page, twin)).toHaveCount(0)
  await expect(rowOf(doctor.page, first)).toHaveCount(1)
  await dietitian.close()
  await doctor.close()
})

test('権限（実物の API と画面）：医師・看護師・医事職員に栄養指導の記録を書く入口がなく、直に送っても断られる。管理栄養士・看護師・医事職員に未読の一覧がない', async ({ browser, page }) => {
  await sameDay(page, 240_000)
  const { v, doctor, dietitian } = await people(browser)
  const r = await acceptedRequest(doctor.page, dietitian.page, v, short('架空の間食'))
  await openRequest(dietitian.page, v)
  await expect(button(nav(dietitian.page), '栄養指導')).toHaveCount(1)
  await expect(button(nav(dietitian.page), /^栄養指導の記録・未読/)).toHaveCount(0)
  await expect(button(nav(doctor.page), /^栄養指導の記録・未読/)).toHaveCount(1)
  const nurse = await staffPage(browser, 'dev-nurse')
  const clerk = await staffPage(browser, 'dev-clerk')
  for (const [who, staff] of [['医師', doctor], ['看護師', nurse], ['医事職員', clerk]] as const) {
    await openPatient(staff.page, v)
    await expect(button(nav(staff.page), '栄養指導'), `${who}の左の列`).toHaveCount(0)
    if (who !== '医師') await expect(button(nav(staff.page), /^栄養指導の記録・未読/), `${who}の左の列`).toHaveCount(0)
    await expect(button(staff.page, /栄養指導の記録を書/), who).toHaveCount(0)
    const sent = await api(staff.page, 'POST', `/api/encounters/${v.encounterId}/nutrition-records`, { requestId: crypto.randomUUID(), patientId: v.patientId, nutritionRequestId: r.id })
    expect(sent.status, `${who}の書き始め`).toBe(403)
  }
  expect(await recordRowsOnServer(dietitian.page, v)).toEqual({ drafts: 0, finalized: 0 })
  for (const s of [nurse, clerk, dietitian, doctor]) await s.close()
})
