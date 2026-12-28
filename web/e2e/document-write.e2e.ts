// 診察画面の「文書」のタブ・文書を書く画面・確定の窓（#550 の E2a。docs/specs/documents.md 20.3〜20.7・20.17・26節）の通し試験。
// 画面の試験（web/src/documents/*.acceptance.test.tsx）は偽のサーバーで動くので、ここでは、本物のサーバーの応答で書いて確定できることと、画面の大きさで決まることを確かめる。
// 開発用の種の様式は値の欄が手入力だけなので、予診・検査結果を差し込む様式を管理者で足す。架空の患者・値だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e document-write（CI は ci.yml の e2e）。
import type { Locator, Page, Request as SentRequest } from '@playwright/test'
import { snap } from './support/album.ts'
import { K_TARGETS } from './support/kTargets.ts'
import { apiOk, button, field, importLab, main, openExam, orders, own, physicianDraft, prepareLongPatient, prepareVisit, recordBody, sameDay, soap, staffPage, startExamination, suffix, uniqueKana, type Json, type Visit } from './support/nutrition.ts'
import { expect, test } from './support/test.ts'
import { hiddenBecause } from './support/visibleInWindow.ts'

const SIZES = [{ width: 1366, height: 768 }, { width: 1366, height: 660 }] as const
const squeeze = (t: string | null) => (t ?? '').replace(/\s/g, '')
const isoToday = () => new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Tokyo' }).format(new Date())
const slash = (iso: string) => iso.replaceAll('-', '/')

async function expectSeen(at: string, items: [string, Locator][]): Promise<void> {
  for (const [name, target] of items) {
    await expect(target.first(), `${at}${name} がない`).toBeVisible()
    expect.soft(await hiddenBecause(target.first()), `${at}${name} の全部が見えない`).toBeNull()
  }
}

// ---- 準備（API） ----

type Template = { templateId: string; name: string }
const sourceIds = async (admin: Page): Promise<string[]> => ((await apiOk(admin, 'GET', '/api/admin/lab-result-sources')).items as { sourceId: string }[]).map((s) => s.sourceId)
/** 様式に足す「重点を置く領域」（前回から写せる選択の欄）。 */
const FOCUS: Json = { fieldKey: 'focus', kind: 'multi_choice', label: '重点を置く領域', role: 'focus_area', required: false, choices: [{ choiceKey: 'diet', label: '食事' }, { choiceKey: 'exercise', label: '運動' }] }
/** 体重（予診）と HbA1c（渡した検査会社の検査結果）を差し込める療養計画書の様式。 */
async function addTemplate(admin: Page, labSourceId: string, extra: Json[] = []): Promise<Template> {
  const items = (await apiOk(admin, 'GET', '/api/measurement-items')).items as { itemId: string; standardKind: string | null }[]
  const name = `療養計画書（架空の差し込み ${suffix()}）`
  const f = (fieldKey: string, kind: string, label: string, over: Json = {}): Json => ({ fieldKey, kind, label, role: null, required: false, ...over })
  const made = await apiOk(admin, 'POST', '/api/document-templates', {
    requestId: crypto.randomUUID(), kind: 'care_plan', name, title: '療養計画書',
    fields: [
      f('patient', 'patient_identity', '患者'),
      f('entry_date', 'entry_date', '記入日'),
      f('round', 'plan_round', '回'),
      f('main_disease', 'single_choice', '主病', { role: 'primary_disease', choices: [{ choiceKey: 'diabetes', label: '糖尿病' }, { choiceKey: 'hypertension', label: '高血圧症' }] }),
      f('weight', 'value', '体重', { unitText: 'kg', valueOrigin: 'preinterview', measurementItemId: items.find((i) => i.standardKind === 'body_weight')!.itemId }),
      f('hba1c', 'value', 'HbA1c', { unitText: '%', valueOrigin: 'lab', labItems: [{ sourceId: labSourceId, itemCode: 'HBA1C' }] }),
      f('goal', 'text', '達成の目標', { role: 'goal', required: true }),
      f('behavior_goal', 'text', '行動の目標', { role: 'behavior_goal' }),
      f('achievement', 'text', '達成の状況', { role: 'achievement' }),
      ...extra,
      f('physician', 'physician', '医師'),
    ],
  })
  return { templateId: String(made.templateId), name }
}
/** 前回の計画（確定した第1版）。版の ID も返す。 */
async function finalizedPlan(doctor: Page, v: Visit, t: Template, goal: string, behavior: string, extra: Json[] = []): Promise<{ documentId: string; versionId: string }> {
  const { documentId, revision } = (await apiOk(doctor, 'POST', `/api/encounters/${v.encounterId}/documents`, { requestId: crypto.randomUUID(), patientId: v.patientId, templateId: t.templateId })) as { documentId: string; revision: number }
  const numbers = { ...own(v), versionNumber: 1, attemptNumber: 1 }
  const text = (fieldKey: string, words: string) => ({ fieldKey, text: words })
  const empty = (fieldKey: string) => ({ fieldKey, value: null, valueDate: null, source: null })
  const saved = await apiOk(doctor, 'PUT', `/api/documents/${documentId}/draft`, {
    ...numbers, expectedRevision: revision, entryDate: isoToday(), planRound: { kind: 'initial', number: null }, correctionReason: null,
    fields: [{ fieldKey: 'main_disease', selected: [] }, empty('weight'), empty('hba1c'), text('goal', goal), text('behavior_goal', behavior), text('achievement', ''), ...extra],
  })
  const done = await apiOk(doctor, 'POST', `/api/documents/${documentId}/finalize`, { ...numbers, requestId: crypto.randomUUID(), expectedRevision: saved.revision, acknowledged: [] })
  return { documentId, versionId: String(done.versionId) }
}
// ---- 画面 ----

const documentsTab = (page: Page) => orders(page).getByRole('tab', { name: /^文書/ })
const sheet = (page: Page) => page.getByRole('region', { name: '文書の欄' })
const reference = (page: Page) => page.getByRole('region', { name: '参照', exact: true })
const heading = (page: Page) => page.getByRole('heading', { level: 1, name: /^療養計画書を書く/ })
const finalizeWindow = (page: Page) => page.getByRole('dialog', { name: '療養計画書を確定する' })
const check = (page: Page) => button(page, '内容を確かめて確定する')
/** 書く画面の知らせ（欄と一緒に送られない所にある。UI-6-9）。 */
const notices = (page: Page) => sheet(page).locator('[data-focus="notice"]')
/** 最後の欄まで送る。欄の区画が、書ける高さ（2つの欄が見える）を保っていることも見る。 */
async function toLastField(page: Page, at: string): Promise<void> {
  await sheet(page).getByText('確定した医師の氏名を載せます').scrollIntoViewIfNeeded()
  expect.soft(await sheet(page).locator('[data-part="document-fields"]').evaluate((e) => e.clientHeight), `${at}欄の区画の高さ`).toBeGreaterThanOrEqual(160)
}
const saved = (page: Page) => expect(sheet(page).getByText(/^保存しました（/)).toBeVisible()

async function writeNew(page: Page, t: Template): Promise<void> {
  await documentsTab(page).click()
  await button(orders(page), '療養計画書を作る').click()
  await orders(page).getByLabel('作る文書の様式').selectOption({ label: t.name })
  await button(orders(page), 'この様式で作る').click()
  await expect(heading(page)).toBeVisible()
}
async function fillHead(page: Page): Promise<void> {
  await sheet(page).getByLabel('記入日').fill(slash(isoToday()))
  await sheet(page).getByRole('radio', { name: '継続' }).check()
  await sheet(page).getByLabel('何回目').fill('2')
}

test('DOC-V2・V4・V13・V23・K-32（HZ-583・HZ-584・HZ-006・HZ-104 のうち、この流れだけ）：診察画面から療養計画書を作り、前回の計画を写し、この患者の体重だけを差し込んで確定すると、窓に出た内容がそのまま確定し、文書の面に戻る。診察画面を開いただけでは、文書の一覧を読まない', async ({ browser, page }) => {
  await sameDay(page, 240_000)
  const [admin, clerk, nurse, doctor] = [await staffPage(browser, 'dev-admin'), await staffPage(browser, 'dev-clerk'), await staffPage(browser, 'dev-nurse'), await staffPage(browser, 'dev-doctor')]
  const m = doctor.page
  const kana = uniqueKana()
  const v = await prepareVisit(clerk.page, '架空 計画花子', '1961-02-03', kana)
  const same = await prepareVisit(clerk.page, '架空 計画華子', '1972-05-06', kana) // 同じ読みの別の患者
  await recordBody(nurse.page, v, { body_height: '158.0', body_weight: '64.2' })
  await recordBody(nurse.page, same, { body_height: '161.0', body_weight: '71.5' })
  const known = await sourceIds(admin.page)
  await importLab(admin.page, clerk.page, v, '1961-02-03', new Date(Date.now() - 24 * 3600_000))
  const template = await addTemplate(admin.page, (await sourceIds(admin.page)).find((id) => !known.includes(id))!)
  await startExamination(m, v)
  await startExamination(m, same)
  const previous = await finalizedPlan(m, v, template, '架空の前回の目標', '架空の前回の行動')
  for (const s of [admin, clerk, nurse]) await s.close()

  const lists: string[] = []
  const counts: string[] = []
  const writes: { path: string; body: Json }[] = []
  m.on('request', (r: SentRequest) => {
    const { pathname } = new URL(r.url())
    if (r.method() === 'GET' && pathname === `/api/patients/${v.patientId}/documents`) lists.push(pathname)
    if (r.method() === 'GET' && pathname === `/api/patients/${v.patientId}/document-counts`) counts.push(pathname)
    if (r.method() !== 'GET' && pathname.startsWith('/api/documents/')) writes.push({ path: pathname, body: r.postDataJSON() as Json })
  })

  // V23：診察画面を開き、記録を書いて確定しても、文書の一覧は読まない（閲覧の記録 patient_documents を作る口はこれだけ）。
  await openExam(m, v)
  await expect(documentsTab(m)).toHaveText('文書')
  await field(m, 'S').fill('架空の訴え')
  await expect(main(m).getByText('保存しました', { exact: false }).first()).toBeVisible()
  expect(lists, '診察画面を開いただけで、文書の一覧を読んだ').toEqual([])
  expect(counts, '件数は、患者を開いたときに1回だけ読む').toHaveLength(1)

  // K-32：ここから「確定しました」までの操作を数える（文字の入力は数えない）
  let operations = 0
  const act = async (target: Locator) => {
    operations += 1
    await target.click()
  }
  await act(documentsTab(m))
  await expect.poll(() => lists.length, { message: 'タブを選んだときに、一覧を1回読む' }).toBe(1)
  await act(button(orders(m), '療養計画書を作る'))
  operations += 1
  await orders(m).getByLabel('作る文書の様式').selectOption({ label: template.name })
  await act(button(orders(m), 'この様式で作る'))
  await expect(heading(m)).toContainText(v.name)
  await expect(heading(m)).toContainText(v.number)

  // V4：何も選ばれていない。文のある欄だけ、消えることを確かめてから写す
  await expect(reference(m).getByText('架空の前回の目標')).toBeVisible()
  for (const box of await reference(m).getByRole('checkbox').all()) await expect(box).not.toBeChecked()
  await sheet(m).getByLabel('達成の状況').fill('写す直前に打った文') // 自動の保存（3秒）より前に写す
  await act(reference(m).getByRole('checkbox', { name: '達成の目標を写す' }))
  await act(reference(m).getByRole('checkbox', { name: '行動の目標を写す' }))
  await act(button(reference(m), '選んだ欄を写す（2）'))
  await expect(sheet(m).getByLabel('達成の目標')).toHaveValue('架空の前回の目標')
  await expect(sheet(m).getByLabel('行動の目標')).toHaveValue('架空の前回の行動')
  await expect(sheet(m).getByLabel('達成の状況')).toHaveValue('写す直前に打った文')
  await expect(sheet(m).getByText('前回から写したまま')).toHaveCount(2)
  await sheet(m).getByLabel('達成の目標').fill('架空の今回の目標')

  // V2：候補はこの患者の値だけ。どれも差し込まれていない。未確認の検査結果には［差し込む］がない
  await act(reference(m).getByRole('tab', { name: '差し込む値' }))
  await expect(reference(m).getByText('64.2 kg').first()).toBeVisible()
  await expect(reference(m).getByText('差し込み済み')).toHaveCount(0)
  await expect(reference(m).getByRole('button', { name: /^結果を開いて確かめる：HbA1c/ })).toBeVisible()
  await expect(reference(m).getByRole('button', { name: /^差し込む：HbA1c/ })).toHaveCount(0)
  expect(squeeze(await m.locator('body').innerText()), '同じ読みの別の患者の体重が出た').not.toContain('71.5')
  await act(reference(m).getByRole('button', { name: /^差し込む：体重 64\.2 kg/ }))
  await expect(sheet(m).getByLabel('体重の値')).toHaveValue('64.2')
  await expect(reference(m).getByText('差し込み済み')).toBeVisible()
  // 差し込みは出所の ID だけを送り、値を送らない
  const sources = writes.flatMap((w) => (w.body.fields as Json[] | undefined) ?? []).filter((x) => x.fieldKey === 'weight' && x.source != null)
  expect(sources).toHaveLength(1)
  expect(sources[0]!.value ?? null).toBeNull()
  await snap(m, 'document-write')
  // 差し込んだ値を直すと「差し込み済み」が［差し込む］に替わり、押すと、同じ出所の値に戻る（20.5。数える操作には入れない）
  await expect(reference(m).getByText('今の値：64.2 kg（差し込み）')).toBeVisible()
  await sheet(m).getByLabel('体重の値').fill('63.0')
  await expect(reference(m).getByText('今の値：63.0 kg（手で直した）。差し込むと入れ替わります')).toBeVisible()
  await expect(reference(m).getByText('差し込み済み')).toHaveCount(0)
  // 誤りの文が出ても、右の［差し込みを外す］は動かない（押し間違えない）
  const removeAt = async () => (await button(sheet(m), '差し込みを外す').boundingBox())!
  const before = await removeAt()
  await sheet(m).getByLabel('体重の値').fill('ごじゅう')
  await expect(sheet(m).getByText(/^数字と小数点/)).toBeVisible()
  await snap(m, 'document-value-error')
  const now = await removeAt()
  expect([Math.round(now.x - before.x), Math.round(now.y - before.y)], '誤りの文で［差し込みを外す］が動いた').toEqual([0, 0])
  await reference(m).getByRole('button', { name: /^差し込む：体重 64\.2 kg/ }).click()
  await expect(sheet(m).getByLabel('体重の値')).toHaveValue('64.2')
  await expect(reference(m).getByText('差し込み済み')).toBeVisible()
  await expect(sheet(m).getByText('手で直した')).toHaveCount(0)

  await fillHead(m)
  operations += 1 // 継続
  await act(sheet(m).getByRole('checkbox', { name: '糖尿病' }))
  await expect(check(m)).not.toHaveAttribute('aria-disabled', 'true')
  await act(check(m))
  const dialog = finalizeWindow(m)
  await expect(dialog).toContainText(v.name)
  for (const words of ['架空の今回の目標', '架空の前回の行動', '写す直前に打った文', '64.2 kg', '糖尿病', slash(isoToday())]) await expect(dialog).toContainText(words)
  await expect(dialog).not.toContainText('架空の前回の目標')
  await snap(m, 'document-finalize')
  await act(button(dialog, '確定する'))
  const done = orders(m).getByText(/療養計画書 第1版を確定しました（\d{2}:\d{2}）。$/)
  await expect(done).toBeVisible()
  await expect(documentsTab(m)).toHaveAttribute('aria-selected', 'true')
  await expect(documentsTab(m)).toHaveText('文書')
  await expect.poll(() => m.evaluate(() => document.activeElement?.textContent ?? ''), { message: '戻った後のフォーカスが、知らせにない' }).toContain('確定しました')
  const target = K_TARGETS.find((k) => k.id === 'K-32')!
  // 目標は、様式が1つで、写す欄が4つ・差し込む値が4つ・主病が2つの場面。この試験は、様式を選ぶ2手が増え、写す欄が2つ・値が1つ・主病が1つ
  expect(operations, '操作の数').toBeLessThanOrEqual(target.operations + 2 - 2 - 3 - 1)

  // 確定された版が、窓に出た内容と同じ
  const documentId = writes.at(-1)!.path.split('/')[3]!
  const read = JSON.stringify((await apiOk(m, 'GET', `/api/documents/${documentId}?patientId=${v.patientId}&encounterId=${v.encounterId}`)).version)
  for (const words of ['架空の今回の目標', '架空の前回の行動', '写す直前に打った文', '64.2']) expect(read).toContain(words)
  expect(documentId).not.toBe(previous.documentId)

  // UI-7-6：候補の［結果を開いて確かめる］で検査結果の画面へ移ると、フォーカスは見出しにある
  await writeNew(m, template)
  await reference(m).getByRole('tab', { name: '差し込む値' }).click()
  await reference(m).getByRole('button', { name: /^結果を開いて確かめる：HbA1c/ }).click()
  await expect(m.getByRole('heading', { name: /^検査結果/ }).first()).toBeFocused()
  await openExam(m, v)
  await documentsTab(m).click()
  await button(orders(m), '続きを書く').click()
  await expect(heading(m)).toBeVisible()

  // HZ-110（動作確認 Q2）：差し込みから通信が途切れ、その間に書いた文は、［読み直す］の後に何も押さなくても保存される
  await reference(m).getByRole('tab', { name: '差し込む値' }).click()
  const insertWeight = reference(m).getByRole('button', { name: /^差し込む：体重 64\.2 kg/ })
  await expect(insertWeight).toBeVisible()
  let cut = 0
  await m.route(/\/api\/documents\//, (route) => {
    cut += 1
    return route.abort()
  })
  await insertWeight.click()
  const again = button(sheet(m), '読み直す')
  await expect(again).toBeVisible()
  const lost = cut
  await sheet(m).getByLabel('行動の目標').fill('途切れている間に書いた文')
  await expect.poll(() => cut, { message: '自動の保存も失敗した' }).toBeGreaterThan(lost)
  await expect(notices(m).getByRole('alert')).toBeVisible()
  await m.unroute(/\/api\/documents\//)
  await again.click()
  await expect(sheet(m).getByText('差し込みは保存されていませんでした。もう一度押してください。')).toBeVisible()
  await expect(sheet(m).getByText(/^保存しました（/)).toBeVisible({ timeout: 15_000 }) // 3秒の自動の保存
  const stored = await apiOk(m, 'GET', `${writes.at(-1)!.path.replace(/\/draft$/, '')}?patientId=${v.patientId}&encounterId=${v.encounterId}`)
  expect(JSON.stringify(stored.draft ?? stored), '途切れている間に書いた文が、サーバーにない').toContain('途切れている間に書いた文')

  // V13：保存の応答が遅れている間に、同じ読みの別の患者を開く。前の患者の内容も、確定の窓も出ない
  await sheet(m).getByLabel('達成の目標').fill('前の患者の書きかけ')
  await fillHead(m)
  await saved(m)
  await sheet(m).getByLabel('行動の目標').fill('前の患者の書き足し')
  let release: () => void = () => undefined
  const gate = new Promise<void>((resolve) => (release = resolve))
  let held = 0
  await m.route(/\/api\/documents\/[^/]+\/draft$/, async (route) => {
    const response = await route.fetch()
    held += 1
    await gate
    await route.fulfill({ response }).catch(() => undefined) // 画面が離れた後でも、サーバーには届いている
  })
  await check(m).click()
  await expect.poll(() => held, { message: '確定の窓を開く前の保存' }).toBe(1)
  // 書きかけの保存を待つ間は、別の患者へ移れない（待ってから移るか、確かめの窓で離れる）。応答を返した後に移る場面は画面の試験が見るので、ここでは窓が開いた後に離れる
  release()
  await expect(finalizeWindow(m)).toContainText('前の患者の書き足し')
  await button(finalizeWindow(m), 'やめる').click()
  await expect(check(m)).toBeFocused()
  await m.unroute(/\/api\/documents\/[^/]+\/draft$/)
  await openExam(m, same)
  const text = squeeze(await m.locator('body').innerText())
  expect(text).toContain(squeeze(same.name))
  expect(text, '別の患者を開いた画面に、前の患者の文が残っている').not.toContain('前の患者の書き')
  await expect(m.getByRole('dialog')).toHaveCount(0)
  await expect(documentsTab(m), '別の患者のタブに、前の患者の下書きが数えられている').toHaveText('文書')
  await openExam(m, v)
  await expect(documentsTab(m)).toHaveText('文書（下書き 1）')
  await doctor.close()
})

test('DOC-V1・V6・V7・V17（HZ-104・HZ-110・HZ-408 のうち、画面の大きさで決まることだけ）：書く画面と確定の窓で、患者・理由・ボタンが送らずに見え、窓を開いた後に写した元が取消されると、確かめ直すまで確定できない。文書のタブを足しても、記録の4欄が見える', async ({ browser, page }) => {
  await sameDay(page, 240_000)
  const [admin, clerk, doctor] = [await staffPage(browser, 'dev-admin'), await staffPage(browser, 'dev-clerk'), await staffPage(browser, 'dev-doctor')]
  const m = doctor.page
  const v = await prepareLongPatient(clerk.page)
  const code = `D${suffix()}`
  await apiOk(admin.page, 'POST', '/api/admin/lab-result-sources', { code, name: `架空検査センター ${code}`, format: 'zero-fictional-v1', active: true })
  const template = await addTemplate(admin.page, (await sourceIds(admin.page))[0]!)
  for (const s of [admin, clerk]) await s.close()
  await startExamination(m, v)
  const previous = await finalizedPlan(m, v, template, '架空の前回の目標。'.repeat(60), '架空の前回の行動')
  await physicianDraft(m, v, soap('医師'))
  await openExam(m, v)
  await writeNew(m, template)

  // V1：最後の欄まで送っても、対象・理由・2つのボタンが見える
  await expect(m.getByText(/^確定できない理由：/)).toBeVisible()
  for (const size of SIZES) {
    await m.setViewportSize(size)
    await sheet(m).getByText('確定した医師の氏名を載せます').scrollIntoViewIfNeeded()
    await expectSeen(`書く画面 ${size.height}：`, [['対象の患者', heading(m)], ['保存の状態', sheet(m).getByText(/^保存しました（/)], ['確定できない理由', m.getByText(/^確定できない理由：/)], ['［下書きを保存する］', button(m, '下書きを保存する')], ['［内容を確かめて確定する］', check(m)]])
  }
  // V1：保存に失敗した間も同じ
  await m.route(/\/api\/documents\/[^/]+\/draft$/, (route) => route.fulfill({ status: 503, contentType: 'application/problem+json', body: '{"status":503}' }))
  // 下の端で書いている欄は、自動の保存の失敗の知らせが上に出ても、押し下げられて隠れない（動作確認 R3。1366×660）
  await m.setViewportSize(SIZES[1])
  const writingAt = sheet(m).getByLabel('達成の状況')
  await writingAt.fill('下の端で書いている文')
  const below = () => writingAt.evaluate((e) => Math.round(e.getBoundingClientRect().bottom - e.closest('[data-part="document-fields"]')!.getBoundingClientRect().bottom))
  await writingAt.evaluate((e) => {
    const area = e.closest('[data-part="document-fields"]')!
    area.scrollTop += e.getBoundingClientRect().bottom - area.getBoundingClientRect().bottom
  })
  expect(Math.abs(await below()), '書いている欄を、区画の下の端に置けていない').toBeLessThanOrEqual(1)
  await expect(notices(m).getByRole('alert')).toBeVisible()
  expect(await below(), '知らせが出て、書いている欄が区画の下に隠れた').toBeLessThanOrEqual(1)
  await expect(writingAt).toBeFocused()
  await writingAt.fill('保存できない文')
  await button(m, '下書きを保存する').click()
  await expect(sheet(m).getByText('保存できていません').first()).toBeVisible()
  for (const size of SIZES) {
    await m.setViewportSize(size)
    await toLastField(m, `保存の失敗 ${size.height}：`)
    await expectSeen(`保存の失敗 ${size.height}：`, [['対象の患者', heading(m)], ['失敗の知らせ', notices(m).getByRole('alert')], ['保存の状態', sheet(m).getByText('保存できていません', { exact: true })], ['確定できない理由', m.getByText(/^確定できない理由：/)], ['［下書きを保存する］', button(m, '下書きを保存する')], ['［内容を確かめて確定する］', check(m)]])
  }
  await m.unroute(/\/api\/documents\/[^/]+\/draft$/)
  await button(m, '下書きを保存する').click()
  await saved(m)

  // V1：別のタブが先に保存していた間も同じ。知らせと［保存されている内容と見比べる］が見え、フォーカスは知らせ → 左のタブ
  const other = await m.context().newPage()
  await other.goto('/')
  await openExam(other, v)
  await documentsTab(other).click()
  await button(orders(other), '続きを書く').click()
  await sheet(other).getByLabel('行動の目標').fill('別のタブで保存した文')
  await button(other, '下書きを保存する').click()
  await saved(other)
  await other.close()
  await sheet(m).getByLabel('達成の状況').fill('後から保存しようとした文')
  await button(m, '下書きを保存する').click()
  const compare = button(sheet(m), '保存されている内容と見比べる')
  await expect(compare).toBeVisible()
  await expect(notices(m)).toBeFocused()
  for (const size of SIZES) {
    await m.setViewportSize(size)
    await toLastField(m, `保存の重なり ${size.height}：`)
    await expectSeen(`保存の重なり ${size.height}：`, [['対象の患者', heading(m)], ['重なりの知らせ', notices(m).getByRole('status')], ['［保存されている内容と見比べる］', compare], ['確定できない理由', m.getByText(/^確定できない理由：/)]])
  }
  await compare.click()
  await expect(reference(m).getByText('別のタブで保存した文').first()).toBeVisible()
  await expect(reference(m).getByRole('tab', { selected: true })).toBeFocused()
  await m.reload()
  await openExam(m, v)
  await documentsTab(m).click()
  await button(orders(m), '続きを書く').click()

  await reference(m).getByRole('checkbox', { name: '達成の目標を写す' }).check()
  await button(reference(m), '選んだ欄を写す（1）').click()
  await expect(sheet(m).getByLabel('達成の目標')).not.toHaveValue('')
  await fillHead(m)
  await expect(check(m)).not.toHaveAttribute('aria-disabled', 'true')
  await check(m).click()
  const dialog = finalizeWindow(m)
  await expect(dialog).toBeVisible()
  await expect(dialog.getByRole('checkbox')).toHaveCount(0)

  // V7：窓を開いた後に、写した元が取消された。確定は断られ、知らせが増えて、確かめるまで押せない（自動で送り直さない）
  await apiOk(m, 'POST', `/api/documents/${previous.documentId}/cancellation`, { ...own(v), requestId: crypto.randomUUID(), versionId: previous.versionId, reason: '架空の取消の理由' })
  let finalizes = 0
  m.on('request', (r) => {
    if (r.method() === 'POST' && r.url().endsWith('/finalize')) finalizes += 1
  })
  await button(dialog, '確定する').click()
  const notice = dialog.getByRole('checkbox', { name: /写した元の療養計画書.*取消されました/ })
  await expect(notice).not.toBeChecked()
  await expect(button(dialog, '確定する')).toBeDisabled()
  await expect.poll(() => m.evaluate(() => document.activeElement?.textContent ?? ''), { message: '窓の中の知らせにフォーカスがない' }).toContain('変わりました')
  expect(finalizes).toBe(1)

  // V6：最も多い知らせ（3件。応答に足して作る）でも、患者と2つのボタンが、開いた直後・下まで送った後・結果が分からない間に見える
  const seeWindow = (at: string, action: string) =>
    expectSeen(at, [['患者の氏名', dialog.getByText(v.name).first()], ['患者番号', dialog.getByText(v.number).first()], ['やめる側のボタン', dialog.getByRole('button', { name: /^(やめる|閉じる)$/ })], [`［${action}］`, button(dialog, action)]])
  await button(dialog, 'やめる').click()
  await expect(check(m)).toBeFocused()
  await m.route(/\/api\/documents\/[^/?]+\?/, async (route) => {
    const response = await route.fetch()
    const body = (await response.json()) as { draft?: { notices?: Json[] } }
    if (Array.isArray(body.draft?.notices)) body.draft.notices.push(...['hba1c', 'weight'].map((fieldKey) => ({ fieldKey, kind: 'lab_blocked_correction', observedId: crypto.randomUUID(), document: null })))
    await route.fulfill({ response, json: body })
  })
  await check(m).click()
  await expect(dialog.getByRole('checkbox')).toHaveCount(3)
  await snap(m, 'document-notices-finalize')
  for (const size of SIZES) {
    await m.setViewportSize(size)
    await seeWindow(`確定の窓 ${size.height}、開いた直後：`, '確定する')
    await dialog.getByText('次の内容を確定します。', { exact: false }).scrollIntoViewIfNeeded() // 前の大きさで下まで送ったので、先頭へ戻す（開いた直後と同じ位置）
    await expectSeen(`確定の窓 ${size.height}、開いた直後：`, [['知らせの見出し', dialog.getByText('次の知らせを確かめてください（3件）。')]])
    await dialog.getByText('確定した医師の氏名を載せます').scrollIntoViewIfNeeded()
    await seeWindow(`確定の窓 ${size.height}、下まで送った後：`, '確定する')
  }
  for (const box of await dialog.getByRole('checkbox').all()) await box.check()
  await m.route(/\/finalize$/, (route) => route.abort())
  await button(dialog, '確定する').click()
  await expect(button(dialog, '確定されたか確かめる')).toBeVisible()
  for (const size of SIZES) {
    await m.setViewportSize(size)
    await seeWindow(`確定の窓 ${size.height}、結果が分からない間：`, '確定されたか確かめる')
  }
  await button(dialog, '閉じる').click()
  // V1：窓を閉じた後も、結果が分からないことと確かめ直す操作が、最後の欄まで送っても見える
  await expect(notices(m)).toBeFocused()
  for (const size of SIZES) {
    await m.setViewportSize(size)
    await toLastField(m, `結果が分からない間 ${size.height}：`)
    await expectSeen(`結果が分からない間 ${size.height}：`, [['対象の患者', heading(m)], ['結果が分からない知らせ', notices(m).getByRole('status')], ['［確定されたか確かめる］', button(sheet(m), '確定されたか確かめる')]])
  }
  await m.unroute(/\/finalize$/)
  await m.unroute(/\/api\/documents\/[^/?]+\?/)

  // V17：文書の下書きがあり、タブに数が出ても、記録の4欄が送らずに見える
  await m.setViewportSize(SIZES[0])
  await m.reload()
  await openExam(m, v)
  await expect(documentsTab(m)).toHaveText('文書（下書き 1）')
  await expectSeen('診察画面 768：', [...(['S', 'O', 'A', 'P'] as const).map((l): [string, Locator] => [`${l}の欄`, field(m, l)]), ['文書のタブ', documentsTab(m)], ['確定の帯の文書の下書き', m.getByText(/文書の下書き：1件/)]])
  await documentsTab(m).click()
  await expect(button(orders(m), '続きを書く')).toBeVisible()
  await snap(m, 'exam-documents')
  await doctor.close()
})

test('DOC-V4・HZ-593・UI-6-6：本物のサーバーで、写した選択の欄が「前回から写したまま」と出て確定の窓にも並び、直すと外れる。別のタブで画面をロックした後に文書を保存しようとすると、ロック画面に移り、患者の情報が消える', async ({ browser, page }) => {
  await sameDay(page, 180_000)
  const [admin, clerk, doctor] = [await staffPage(browser, 'dev-admin'), await staffPage(browser, 'dev-clerk'), await staffPage(browser, 'dev-doctor')]
  const m = doctor.page
  const v = await prepareVisit(clerk.page, '架空 重点花子', '1963-04-05', uniqueKana())
  const code = `F${suffix()}`
  await apiOk(admin.page, 'POST', '/api/admin/lab-result-sources', { code, name: `架空検査センター ${code}`, format: 'zero-fictional-v1', active: true })
  const template = await addTemplate(admin.page, (await sourceIds(admin.page))[0]!, [FOCUS])
  for (const s of [admin, clerk]) await s.close()
  await startExamination(m, v)
  await finalizedPlan(m, v, template, '架空の前回の目標', '架空の前回の行動', [{ fieldKey: 'focus', selected: ['diet'] }])
  await openExam(m, v)
  await writeNew(m, template)

  // HZ-593：写した選択の欄を、サーバーが比べて返す
  await reference(m).getByRole('checkbox', { name: '達成の目標を写す' }).check()
  await reference(m).getByRole('checkbox', { name: '重点を置く領域を写す' }).check()
  await button(reference(m), '選んだ欄を写す（2）').click()
  await expect(sheet(m).getByRole('checkbox', { name: '食事' })).toBeChecked()
  await expect(sheet(m).getByText('前回から写したまま')).toHaveCount(2)
  await expect(sheet(m).getByText('写した後に直した')).toHaveCount(0)
  await sheet(m).getByRole('radio', { name: '初回' }).check()
  await sheet(m).getByLabel('記入日').fill(slash(isoToday()))
  await expect(check(m)).not.toHaveAttribute('aria-disabled', 'true')
  await check(m).click()
  const dialog = finalizeWindow(m)
  await expect(dialog.getByText('前回から写したままの欄：達成の目標、重点を置く領域')).toBeVisible()
  await m.setViewportSize({ width: 1920, height: 1080 })
  await snap(m, 'document-copied-finalize')
  await m.setViewportSize(SIZES[0])
  await button(dialog, 'やめる').click()
  await sheet(m).getByRole('checkbox', { name: '運動' }).check()
  await button(m, '下書きを保存する').click()
  await saved(m)
  await expect(sheet(m).getByText('写した後に直した')).toHaveCount(1)
  await check(m).click()
  await expect(dialog.getByText('前回から写したままの欄：達成の目標', { exact: true })).toBeVisible()
  await button(dialog, 'やめる').click()

  // UI-6-6：別のタブでロックした。このタブはまだ知らないので、次の要求の 403 で問い直す
  const other = await m.context().newPage()
  await other.goto('/')
  await other.getByRole('banner').getByRole('button', { name: 'ロック' }).click()
  await expect(other.getByRole('dialog', { name: '画面ロック' })).toBeVisible()
  await expect(heading(m)).toContainText(v.name)
  await sheet(m).getByLabel('行動の目標').fill('ロックの後に打った文')
  await button(m, '下書きを保存する').click()
  await expect(m.getByRole('dialog', { name: '画面ロック' })).toBeVisible()
  const left = squeeze(await m.locator('body').innerText())
  for (const words of [v.name, v.number, '架空の前回の目標', 'ロックの後に打った文']) expect(left, `ロック画面に「${words}」が残った`).not.toContain(squeeze(words))
  await doctor.close()
})

test('UI-7-6・UI-4-1・20.3（PR #1318 の画面の確認 U3・U4 と動作確認 Q1）：様式を選ぶ欄とボタンの間でフォーカスが移る。確定の窓を閉じた後に確定できたと分かると「文書」の面に戻って知らせる。破棄した文書は行に残らない', async ({ browser, page }) => {
  await sameDay(page, 180_000)
  const [admin, clerk, doctor] = [await staffPage(browser, 'dev-admin'), await staffPage(browser, 'dev-clerk'), await staffPage(browser, 'dev-doctor')]
  const m = doctor.page
  const v = await prepareVisit(clerk.page, '架空 終了花子', '1964-05-06', uniqueKana())
  const code = `E${suffix()}`
  await apiOk(admin.page, 'POST', '/api/admin/lab-result-sources', { code, name: `架空検査センター ${code}`, format: 'zero-fictional-v1', active: true })
  const template = await addTemplate(admin.page, (await sourceIds(admin.page))[0]!) // 開発用の種の様式と合わせて2つ以上
  for (const s of [admin, clerk]) await s.close()
  await startExamination(m, v)
  await openExam(m, v)
  await documentsTab(m).click()
  const make = button(orders(m), '療養計画書を作る')
  await make.click()
  const picker = orders(m).getByLabel('作る文書の様式')
  await expect(picker).toBeFocused()
  await expect(picker).toHaveValue('')
  await expect(button(orders(m), 'この様式で作る')).toBeDisabled()
  await button(orders(m), 'やめる').click()
  await expect(make).toBeFocused()

  // 確定の応答が遅れている間に窓を閉じる。確定できたと分かったら、面に戻って知らせる
  await writeNew(m, template)
  await sheet(m).getByLabel('達成の目標').fill('架空の目標')
  await fillHead(m)
  await expect(check(m)).not.toHaveAttribute('aria-disabled', 'true')
  await check(m).click()
  let release: () => void = () => undefined
  const gate = new Promise<void>((resolve) => (release = resolve))
  await m.route(/\/finalize$/, async (route) => {
    const response = await route.fetch()
    await gate
    await route.fulfill({ response })
  })
  await button(finalizeWindow(m), '確定する').click()
  await button(finalizeWindow(m), '閉じる').click()
  await expect(notices(m)).toBeFocused()
  await expect(notices(m)).toContainText('確定の結果を待っています')
  release()
  await expect(orders(m).getByText(/療養計画書 第1版を確定しました/)).toBeVisible()
  await expect(orders(m).getByText('確定　第1版')).toBeVisible()
  await m.unroute(/\/finalize$/)

  // 破棄した文書は、行に残らない（確定した文書の行だけが残る）
  await writeNew(m, template)
  await button(sheet(m), '下書きを破棄する').click()
  const discard = m.getByRole('dialog')
  await discard.getByLabel(/^破棄の理由/).fill('架空の破棄の理由')
  await button(discard, '下書きを破棄する').click()
  await expect(orders(m).getByText(/療養計画書の下書きを破棄しました/)).toBeVisible()
  await expect(orders(m).getByText('療養計画書', { exact: true })).toHaveCount(1)
  await expect(orders(m).getByText('確定　第1版')).toBeVisible()
  await doctor.close()
})
