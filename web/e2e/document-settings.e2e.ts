// #550 の E2c（文書の設定の画面。管理者。リスクA）の通し試験。設計は docs/specs/documents.md 20.12・29節（DOC-V22）。本物のサーバーでしか分からないことだけを置く：
//   - 画面で作った様式をサーバーが受け取り、版を増やし、使わない様式にできる（画面が送る欄の形が、サーバーの決まりに合う）
//   - 作る応答が届かず送り直しても、サーバーの様式は1つ
//   - 別々の検査会社の同じ名前の項目が、会社の名前で読み分けられる（HZ-586）／先に変えられた 409 で、違いと［保存する］が見える
//   - 1366×660・1366×768・1920×1080 で、最も長い名前でも、名前と操作のボタンが切れない
//   - 1366×660 で面を下まで送って操作しても、結果の知らせが見えてフォーカスを受け、Shift+Tab で戻ったボタンが留めた見出しに隠れない（PR #1420 の画面の U1〜U4）
//   - 画面で欄の名前・役割だけを直すと、前回の計画のその欄は写せない（HZ-584。同じ PR の臨床安全 S1・動作確認 M1）
// ほかの状態・職種は画面の試験（web/src/documents/documentSettings*.test.tsx）と API の試験（Issue550Template*Tests）。
// 様式は医療機関で1つの設定なので、違う名前で作り、終わりに「使わない」にする（ほかの通し試験の選択肢に出さない）。患者・検査会社・様式はすべて架空。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e document-settings
import type { Browser, Locator, Page } from '@playwright/test'
import { snap } from './support/album.ts'
import { expect, test } from './support/test.ts'
import { addTemplate, finalizedPlan, sourceIds } from './support/documents.ts'
import { apiOk, button, expectText, importLab, main, nav, openExam, orders, prepareVisit, staffPage, startExamination, suffix, uniqueKana, type Json, type Staff } from './support/nutrition.ts'
import { hiddenBecause, unseen } from './support/visible.ts'

const sizes = [{ width: 1366, height: 660 }, { width: 1366, height: 768 }, { width: 1920, height: 1080 }] as const
type Field = Json & { fieldKey: string; kind: string; label: string; labItems: { sourceId: string; itemCode: string }[] }
type Template = { templateId: string; name: string; title: string; kind: string; active: boolean; revision: number; versionNumber: number; fields: Field[] }

const templates = async (admin: Page) => (await apiOk(admin, 'GET', '/api/document-templates')).templates as Template[]
const named = async (admin: Page, name: string) => (await templates(admin)).filter((t) => t.name === name)
/** 使った様式を「使わない」にする（試験の終わりに）。 */
async function retire(admin: Page, mark: string): Promise<void> {
  for (const t of (await templates(admin)).filter((x) => x.name.includes(mark) && x.active)) await apiOk(admin, 'PATCH', `/api/document-templates/${t.templateId}`, { expectedRevision: t.revision, active: false })
}
async function withStaff(browser: Browser, run: (admin: Page, clerk: Page) => Promise<void>): Promise<void> {
  const opened: Staff[] = []
  try {
    for (const user of ['dev-admin', 'dev-clerk'] as const) opened.push(await staffPage(browser, user))
    await run(opened[0]!.page, opened[1]!.page)
  } finally {
    for (const s of opened) await s.close()
  }
}
/** 架空の検査会社を2つ作り、どちらからも同じ符号・同じ名前の項目が届いたことにする。会社の名前を返す（足した順）。 */
async function twoCompanies(admin: Page, clerk: Page): Promise<{ sourceId: string; name: string }[]> {
  const sources = async () => (await apiOk(admin, 'GET', '/api/admin/lab-result-sources')).items as { sourceId: string; name: string }[]
  const birth = '1961-02-03'
  const visit = await prepareVisit(clerk, '架空 様式', birth, uniqueKana())
  const made: { sourceId: string; name: string }[] = []
  for (let n = 0; n < 2; n++) {
    const known = (await sources()).map((s) => s.sourceId)
    await importLab(admin, clerk, visit, birth, new Date(Date.now() - 24 * 3600_000))
    made.push((await sources()).find((s) => !known.includes(s.sourceId))!)
  }
  return made
}

const table = (admin: Page, name: string) => main(admin).getByRole('table', { name })
const rowIn = (admin: Page, caption: string, text: string) => table(admin, caption).getByRole('row').filter({ hasText: text })
const list = (where: Locator, name: string) => where.getByRole('combobox', { name: new RegExp(`^${name}`) })
const box = (where: Locator, name: string) => where.getByRole('textbox', { name: new RegExp(`^${name}`) })
const dialog = (admin: Page) => admin.getByRole('dialog')
const squeezed = async (l: Locator) => ((await l.textContent()) ?? '').replace(/\s/g, '')

async function openSettings(admin: Page): Promise<void> {
  await button(nav(admin), '文書の設定').click()
  await expect(admin.getByRole('heading', { level: 1, name: '文書の設定' })).toBeVisible()
  await expect(table(admin, '文書の様式の一覧')).toBeVisible()
}
/** 開いている欄の窓で、検査会社を選んで項目に印を付ける。 */
async function pick(admin: Page, company: string, item: string): Promise<void> {
  await list(dialog(admin), '検査会社').selectOption({ label: company })
  await dialog(admin).getByRole('checkbox', { name: new RegExp(item) }).check()
}

test('DOC-V22・REQ-330・HZ-586・HZ-590：画面で様式を作る（応答が届かず送り直しても1つ）→ 2つの検査会社の項目が会社つきで並ぶ → 直して第2版 → 使わない様式にする', async ({ browser }) => {
  test.setTimeout(180_000)
  await withStaff(browser, async (admin, clerk) => {
    const mark = suffix()
    const name = `療養計画書（架空 ${mark}）`
    const [first, second] = await twoCompanies(admin, clerk)
    try {
      await admin.setViewportSize({ width: 1366, height: 768 })
      await openSettings(admin)
      await button(main(admin), '新しい様式を作る').click()
      await box(main(admin), '様式の名前').fill(name)
      await box(main(admin), '紙の題').fill('療養計画書')
      await list(main(admin), '種類').selectOption({ label: '療養計画書' })
      // 氏名・生年月日は始めから入っていて、外すボタンがない
      const identity = rowIn(admin, '紙に載せる欄', '患者の氏名・生年月日')
      await expect(identity).toContainText('外せません')
      await expect(button(identity, '外す')).toHaveCount(0)

      await button(main(admin).getByRole('region', { name: '紙に載せる欄' }), '欄を足す').click()
      await list(dialog(admin), '種類').selectOption({ label: '記入日' })
      await box(dialog(admin), '欄の名前').fill('記入日')
      await button(dialog(admin), '欄を足す').click()
      await button(main(admin).getByRole('region', { name: '紙に載せる欄' }), '欄を足す').click()
      await list(dialog(admin), '種類').selectOption({ label: '初回・継続' })
      await box(dialog(admin), '欄の名前').fill('初回・継続')
      await button(dialog(admin), '欄を足す').click()
      await button(main(admin).getByRole('region', { name: '紙に載せる欄' }), '欄を足す').click()
      await list(dialog(admin), '種類').selectOption({ label: '選択肢（1つ）' })
      await box(dialog(admin), '欄の名前').fill('主病')
      await list(dialog(admin), '役割').selectOption({ label: '主病' })
      await box(dialog(admin), '選択肢').fill('糖尿病\n高血圧症')
      await button(dialog(admin), '欄を足す').click()
      await button(main(admin).getByRole('region', { name: '紙に載せる欄' }), '欄を足す').click()
      await list(dialog(admin), '種類').selectOption({ label: '値' })
      await box(dialog(admin), '欄の名前').fill('HbA1c')
      await list(dialog(admin), '何を載せるか').selectOption({ label: '検査結果' })
      await pick(admin, first!.name, 'HBA1C')
      await pick(admin, second!.name, 'HBA1C')
      const chosen = dialog(admin).getByRole('listitem').filter({ has: admin.getByRole('button', { name: /外す$/ }) })
      await expect(chosen).toHaveCount(2)
      for (const [n, s] of [first!, second!].entries()) expect(await squeezed(chosen.nth(n))).toContain(`〔HBA1C〕${s.name}`.replace(/\s/g, ''))
      await snap(admin, 'template-field-lab')
      await button(dialog(admin), '欄を足す').click()
      const line = rowIn(admin, '紙に載せる欄', 'HbA1c')
      for (const s of [first!, second!]) expect(await unseen(line, `〔HBA1C〕${s.name}`), `「${s.name}」の項目の全部が見えない`).toBeNull()

      // サーバーは作ったが、応答が画面に届かない
      await admin.route('**/api/document-templates', async (route) => {
        if (route.request().method() !== 'POST') return route.fallback()
        await route.fetch()
        await route.abort()
      }, { times: 1 })
      await button(main(admin), '第1版として保存する').click()
      const retry = button(main(admin), 'もう一度送って確かめる')
      await expect(retry).toBeVisible()
      await expectText(admin, '確かめられませんでした')
      await admin.waitForTimeout(1100) // 続けての押しは受けない
      await retry.click()
      await expectText(admin, `第1版を保存しました`)
      const made = await named(admin, name)
      expect(made).toHaveLength(1)
      expect(made[0]!.fields.map((f) => f.kind)).toEqual(['patient_identity', 'entry_date', 'plan_round', 'single_choice', 'value'])
      // 検査の項目は順番のない集まり（サーバーは会社の ID の順に返す）。過不足なく2つだけであることを照らす
      expect(made[0]!.fields[4]!.labItems.map((l) => `${l.sourceId} ${l.itemCode}`).sort()).toEqual([first!, second!].map((s) => `${s.sourceId} HBA1C`).sort())

      // 直すと第2版。前からある欄の番号は変わらない
      await button(rowIn(admin, '紙に載せる欄', 'HbA1c'), '直す').click()
      await dialog(admin).getByRole('button', { name: new RegExp(`${first!.name}を外す$`) }).click()
      await button(dialog(admin), 'この内容で直す').click()
      await admin.waitForTimeout(1100) // 第1版の知らせが出てから1秒までの押しは、続けての押しとして受けない
      await button(main(admin), '第2版として保存する').click()
      await expectText(admin, `第2版を保存しました`)
      const [after] = await named(admin, name)
      expect(after!.versionNumber).toBe(2)
      expect(after!.fields.map((f) => f.fieldKey)).toEqual(made[0]!.fields.map((f) => f.fieldKey))
      expect(after!.fields[4]!.labItems).toEqual([{ sourceId: second!.sourceId, itemCode: 'HBA1C' }])

      await button(main(admin), '設定に戻る').click()
      await button(rowIn(admin, '文書の様式の一覧', name), '使わない様式にする').click()
      await expect(dialog(admin)).toContainText(name)
      await button(dialog(admin), '使わない様式にする').click()
      await expectText(admin, `「${name}」を、使わない様式にしました`)
      expect((await named(admin, name))[0]!.active).toBe(false)
    } finally {
      await retire(admin, mark)
    }
  })
})

test('DOC-V22・HZ-586（1366×660・1366×768・1920×1080。名前が60文字）：一覧・直す画面・検査の項目の窓・先に変えられた 409 で、名前と検査会社と操作のボタンが切れずに見える', async ({ browser }) => {
  test.setTimeout(240_000)
  await withStaff(browser, async (admin, clerk) => {
    const mark = suffix()
    const pad = (text: string) => text.padEnd(60, '長い名前の架空の様式')
    const name = pad(`架空 ${mark} `)
    const label = pad('架空の長い欄')
    const companies = await twoCompanies(admin, clerk)
    const f = (fieldKey: string, kind: string, words: string, over: Json = {}): Json => ({ fieldKey, kind, label: words, role: null, required: false, ...over })
    const fields = [
      f('patient', 'patient_identity', '患者'),
      f('hba1c', 'value', label, { unitText: '%', valueOrigin: 'lab', labItems: companies.map((s) => ({ sourceId: s.sourceId, itemCode: 'HBA1C' })) }),
      ...Array.from({ length: 12 }, (_, n) => f(`text${n}`, 'text', `架空の文${n + 1}`, { role: 'general' })),
      f('physician', 'physician', '医師'),
    ]
    const made = await apiOk(admin, 'POST', '/api/document-templates', { requestId: crypto.randomUUID(), kind: 'other', name, title: pad('架空の題'), fields })
    try {
      for (const [n, size] of sizes.entries()) {
        const at = `${size.width}×${size.height}：`
        const seen = async (what: string, target: Locator) => expect.soft(await hiddenBecause(target), `${at}${what}の全部が見えない`).toBeNull()
        await admin.setViewportSize(size)
        await admin.reload()
        await openSettings(admin)
        const row = rowIn(admin, '文書の様式の一覧', mark)
        await row.scrollIntoViewIfNeeded()
        expect.soft(await unseen(row, name), `${at}一覧の様式の名前の全部が見えない`).toBeNull()
        await seen('一覧の［直す］', button(row, '直す'))
        await seen('一覧の［使わない様式にする］', button(row, '使わない様式にする'))
        await button(row, '直す').click()

        const line = rowIn(admin, '紙に載せる欄', label)
        await expect(line).toContainText(companies[1]!.name)
        expect.soft(await unseen(line, label), `${at}欄の名前の全部が見えない`).toBeNull()
        await line.scrollIntoViewIfNeeded()
        for (const s of companies) expect.soft(await unseen(line, `〔HBA1C〕${s.name}`), `${at}「${s.name}」の項目の全部が見えない`).toBeNull()
        for (const b of ['上へ', '下へ', '直す', '外す']) await seen(`欄の［${b}］`, button(line, b))
        await seen('［設定に戻る］', button(main(admin), '設定に戻る'))
        await seen('［保存する］', main(admin).getByRole('button', { name: /として保存する$/ }))

        await button(line, '直す').click()
        await list(dialog(admin), '検査会社').selectOption({ label: companies[0]!.name })
        await expect(dialog(admin).getByRole('checkbox', { name: /HBA1C/ })).toBeVisible()
        await seen('窓の［この内容で直す］', button(dialog(admin), 'この内容で直す'))
        await seen('窓の［やめる］', button(dialog(admin), 'やめる'))
        const scrolled = dialog(admin).getByText(/単位が同じ別の検査は/)
        await scrolled.scrollIntoViewIfNeeded()
        for (const s of companies) {
          const item = dialog(admin).getByRole('button', { name: new RegExp(`${s.name}を外す$`) })
          await item.scrollIntoViewIfNeeded()
          await seen(`窓の「${s.name}」の［外す］`, item)
        }
        await button(dialog(admin), 'やめる').click()

        // 書いている間に、別の管理者が検査の対応を直した
        await box(main(admin), '紙の題').fill(`架空の直した題${n}`)
        const now = (await templates(admin)).find((t) => t.templateId === made.templateId)!
        const theirs = now.fields.map((x) => (x.fieldKey === 'hba1c' ? { ...x, labItems: [{ sourceId: companies[(n + 1) % 2]!.sourceId, itemCode: 'HBA1C' }] } : x))
        await apiOk(admin, 'POST', `/api/document-templates/${now.templateId}/versions`, { requestId: crypto.randomUUID(), expectedVersion: now.versionNumber, title: now.title, fields: theirs })
        // 面を下まで送ってから保存する（先に変わった所は面の先頭に出るので、送り戻さないと見えない）
        await button(main(admin).getByRole('region', { name: '紙に載せる欄' }), '欄を足す').scrollIntoViewIfNeeded()
        expect(await hiddenBecause(main(admin).getByRole('heading', { name: '様式', exact: true })), `${at}面を下へ送れていない`).not.toBeNull()
        await main(admin).getByRole('button', { name: /として保存する$/ }).click()
        await expectText(admin, '先に変えられて')
        const changes = main(admin).getByRole('region', { name: '先に変わった所' })
        await expect(changes.getByRole('listitem').filter({ hasText: label })).toContainText('（前は')
        expect.soft(await unseen(main(admin), /先に変えられて/), `${at}409 の知らせの全部が見えない`).toBeNull()
        expect.soft(await unseen(changes, /変わった欄/), `${at}変わった欄の文の全部が見えない`).toBeNull()
        await seen('409 の後の［保存する］', main(admin).getByRole('button', { name: /として保存する$/ }))
        if (n === 1) await snap(admin, 'template-changed-elsewhere')
        // 次の大きさのために、2つの会社へ戻す
        const last = (await templates(admin)).find((t) => t.templateId === made.templateId)!
        await apiOk(admin, 'POST', `/api/document-templates/${last.templateId}/versions`, { requestId: crypto.randomUUID(), expectedVersion: last.versionNumber, title: last.title, fields })
      }
    } finally {
      await retire(admin, mark)
    }
  })
})

/** 知らせの全部の行が見えて、その枠にフォーカスがある。 */
async function noticeSeen(admin: Page, at: string, text: RegExp): Promise<void> {
  await expect(main(admin).getByText(text).first(), at).toBeVisible()
  await expect.poll(() => admin.evaluate(() => (document.activeElement?.matches('div') === true ? (document.activeElement.textContent ?? '') : '')), { message: `${at}：知らせにフォーカスがない` }).toMatch(text)
  expect(await unseen(main(admin), text), `${at}：知らせの全部が見えない`).toBeNull()
}

test('UI-6-9・UI-7-3（1366×660。PR #1420 の U1〜U4）：面を下まで送って操作しても、保存の誤り・渡し方と様式の結果の知らせが見える。Shift+Tab で戻ったボタンが見出しに隠れない。誤りの文は誤りの色', async ({ browser }) => {
  test.setTimeout(180_000)
  const opened = await staffPage(browser, 'dev-admin')
  const admin = opened.page
  const mark = suffix()
  try {
    await admin.setViewportSize({ width: 1366, height: 660 })
    await openSettings(admin)

    // U1：欄を足した後に種類を替え、下に留めた［保存する］を押す
    await button(main(admin), '新しい様式を作る').click()
    await box(main(admin), '様式の名前').fill(`架空 ${mark}`)
    await box(main(admin), '紙の題').fill('架空の題')
    await list(main(admin), '種類').selectOption({ label: '療養計画書' })
    const addField = button(main(admin).getByRole('region', { name: '紙に載せる欄' }), '欄を足す')
    for (const [n, kind] of ['初回・継続', ...Array.from({ length: 7 }, () => '文')].entries()) {
      await addField.click()
      await list(dialog(admin), '種類').selectOption({ label: kind })
      await box(dialog(admin), '欄の名前').fill(`架空の欄${n + 1}`)
      if (kind === '文') await list(dialog(admin), '役割').selectOption({ index: 1 })
      await button(dialog(admin), '欄を足す').click()
      await expect(dialog(admin)).toHaveCount(0)
    }
    await list(main(admin), '種類').selectOption({ label: '紹介状' })
    await button(main(admin), '第1版として保存する').click()
    await noticeSeen(admin, '種類に合わない欄', /まだ保存していません。「初回・継続」の欄は、療養計画書だけで使えます。この欄を外してください。/)
    await snap(admin, 'template-fields-wrong')

    // U4：欄の外に出す誤りの文は、本文と違う誤りの色。検査会社を選んでいなければ、その欄へ移る
    const inline = main(admin).locator('p').filter({ hasText: /^「初回・継続」の欄は/ })
    const color = (l: Locator) => l.evaluate((e) => getComputedStyle(e).color)
    const safety = await admin.evaluate(() => {
      const probe = document.createElement('span')
      probe.style.color = 'var(--zero-color-safety)'
      document.querySelector('main section')!.append(probe)
      const found = getComputedStyle(probe).color
      probe.remove()
      return found
    })
    expect(await color(inline)).toBe(safety)
    expect(safety, '誤りの色が本文と同じ').not.toBe(await color(main(admin).getByRole('heading', { level: 1 })))
    await addField.click()
    await list(dialog(admin), '種類').selectOption({ label: '値' })
    await box(dialog(admin), '欄の名前').fill('架空の検査')
    await list(dialog(admin), '何を載せるか').selectOption({ label: '検査結果' })
    await button(dialog(admin), '欄を足す').click()
    await expect(list(dialog(admin), '検査会社')).toBeFocused()
    expect(await unseen(dialog(admin), '検査会社を選んでから、検査の項目を選んでください。'), '検査会社の誤りの文が見えない').toBeNull()
    await button(dialog(admin), 'やめる').click()
    await button(main(admin), '設定に戻る').click()
    await button(dialog(admin), '入力を捨てて戻る').click()

    // U3：17欄の様式で、［欄を足す］から Shift+Tab で上まで戻る間、フォーカスのあるボタンがいつも全部見える
    const f = (fieldKey: string, kind: string, words: string, over: Json = {}): Json => ({ fieldKey, kind, label: words, role: null, required: false, ...over })
    const fields = [f('patient', 'patient_identity', '患者'), ...Array.from({ length: 16 }, (_, n) => f(`text${n}`, 'text', `架空の文${n + 1}`, { role: 'general' }))]
    await apiOk(admin, 'POST', '/api/document-templates', { requestId: crypto.randomUUID(), kind: 'other', name: `架空 ${mark}`, title: '架空の題', fields })
    await admin.reload()
    await openSettings(admin)
    await button(rowIn(admin, '文書の様式の一覧', mark), '直す').click()
    await addField.focus()
    let walked = 0
    for (; walked < 80; walked++) {
      await admin.keyboard.press('Shift+Tab')
      const at = admin.locator(':focus')
      if ((await at.evaluate((e) => e.closest('table') === null))) break
      expect(await hiddenBecause(at), `${walked + 1}つ戻った［${await at.textContent()}］が隠れている`).toBeNull()
    }
    expect(walked, '表のボタンを通っていない').toBeGreaterThan(50)
    await button(main(admin), '設定に戻る').click()

    // U2：渡し方が14・様式が13 あり、最後の行を変える（消せない設定なので、一覧の応答だけを増やす）
    await admin.route('**/api/document-handover-methods**', async (route) => {
      if (route.request().method() === 'PATCH') return route.abort()
      const response = await route.fetch()
      const body = (await response.json()) as { methods: Json[] }
      const extra = Array.from({ length: 14 - body.methods.length }, (_, n) => ({ ...body.methods[0]!, methodId: crypto.randomUUID(), code: `m_9${n}`, label: `架空の渡し方${n + 1}`, active: true, displayOrder: 9000 + n }))
      await route.fulfill({ response, json: { ...body, methods: [...body.methods, ...extra] } })
    })
    await admin.reload()
    await openSettings(admin)
    const lastMethod = table(admin, '渡し方の一覧').getByRole('row').last()
    await expect(table(admin, '渡し方の一覧').getByRole('row')).toHaveCount(15)
    await main(admin).getByText('変える理由').last().scrollIntoViewIfNeeded() // 面の下まで
    await button(lastMethod, '使わない').click()
    await noticeSeen(admin, '渡し方の結果が分からない', /を変えられたか、確かめられませんでした。/)
    await admin.unroute('**/api/document-handover-methods**')

    const last = (await named(admin, `架空 ${mark}`))[0]!
    await admin.route('**/api/document-templates', async (route) => {
      if (route.request().method() !== 'GET') return route.fallback()
      const response = await route.fetch()
      const body = (await response.json()) as { templates: Template[] }
      const mine = body.templates.find((t) => t.templateId === last.templateId)!
      const others = Array.from({ length: 12 }, (_, n) => ({ ...mine, templateId: crypto.randomUUID(), name: `架空の様式${n + 1}` }))
      await route.fulfill({ response, json: { ...body, templates: [...others, mine] } })
    })
    await admin.reload()
    await openSettings(admin)
    await button(rowIn(admin, '文書の様式の一覧', mark), '使わない様式にする').click()
    await button(dialog(admin), '使わない様式にする').click()
    await noticeSeen(admin, '様式を使わないにした', /を、使わない様式にしました。/)
    expect((await named(admin, `架空 ${mark}`))[0]!.active).toBe(false)
  } finally {
    await admin.unrouteAll({ behavior: 'ignoreErrors' })
    await retire(admin, mark)
    await opened.close()
  }
})

test('HZ-584・REQ-331・DOC-V22（1366×660）：画面で欄の名前だけ・役割だけを直した後、医師の「前回の計画」では、その2つの欄は理由つきで写せず、変えていない欄だけが写る。サーバーも写さない', async ({ browser }) => {
  test.setTimeout(240_000)
  const opened: Staff[] = []
  for (const user of ['dev-admin', 'dev-clerk', 'dev-doctor'] as const) opened.push(await staffPage(browser, user))
  const [admin, clerk, doctor] = opened.map((o) => o.page) as [Page, Page, Page]
  let name = ''
  try {
    const code = `G${suffix()}`
    await apiOk(admin, 'POST', '/api/admin/lab-result-sources', { code, name: `架空検査センター ${code}`, format: 'zero-fictional-v1', active: true })
    const made = await addTemplate(admin, (await sourceIds(admin))[0]!, [{ fieldKey: 'advice', kind: 'text', label: '指導', role: 'behavior_goal', required: false }])
    name = made.name
    const v = await prepareVisit(clerk, '架空 写花子', '1961-02-03', uniqueKana())
    await startExamination(doctor, v)
    const previous = await finalizedPlan(doctor, v, made, '架空の前回の達成の目標', '間食は1日1回まで', [{ fieldKey: 'advice', text: '前回の行動の目標の文' }])

    // 管理者が画面で直す：「行動の目標」は名前だけ、「指導」は役割だけ
    await openSettings(admin)
    await button(rowIn(admin, '文書の様式の一覧', name), '直す').click()
    const field = (label: string) => table(admin, '紙に載せる欄').getByRole('row').filter({ has: admin.getByText(label, { exact: true }) })
    await button(field('行動の目標'), '直す').click()
    await box(dialog(admin), '欄の名前').fill('運動の目標')
    await button(dialog(admin), 'この内容で直す').click()
    await button(field('指導'), '直す').click()
    await list(dialog(admin), '役割').selectOption({ label: '指導の内容（前回の計画から写せる）' })
    await button(dialog(admin), 'この内容で直す').click()
    await button(main(admin), '第2版として保存する').click()
    await expectText(admin, '第2版を保存しました')

    // 医師が第2版の下書きで、前回の計画を見る
    await doctor.setViewportSize({ width: 1366, height: 660 })
    await openExam(doctor, v)
    await orders(doctor).getByRole('tab', { name: /^文書/ }).click()
    await button(orders(doctor), '療養計画書を作る').click()
    await orders(doctor).getByLabel('作る文書の様式').selectOption({ label: name })
    await button(orders(doctor), 'この様式で作る').click()
    const reference = doctor.getByRole('region', { name: '参照', exact: true })
    const sheet = doctor.getByRole('region', { name: '文書の欄' })
    await expect(reference.getByText('間食は1日1回まで')).toBeVisible()
    await expect(reference.getByRole('checkbox')).toHaveCount(1)
    expect(await unseen(reference, '行動の目標間食は1日1回まで写せません。今回の様式では、この欄の名前が「運動の目標」に変わっています。'), '名前の変わった欄の理由').toBeNull()
    expect(await unseen(reference, '指導前回の行動の目標の文写せません。今回の様式では、この欄の役割（目標・行動・指導など）が変わっています。'), '役割の変わった欄の理由').toBeNull()
    await snap(doctor, 'document-copy-refused')
    await reference.getByRole('checkbox', { name: '達成の目標を写す' }).check()
    await button(reference, '選んだ欄を写す（1）').click()
    await expect(sheet.getByLabel('達成の目標')).toHaveValue('架空の前回の達成の目標')
    await expect(sheet.getByLabel('運動の目標')).toHaveValue('')
    await expect(sheet.getByLabel('指導')).toHaveValue('')

    // 画面を通さずに写しを頼んでも、サーバーが写さない
    const documents = (await apiOk(doctor, 'GET', `/api/patients/${v.patientId}/documents`)).documents as { documentId: string; draft: { versionNumber: number; attemptNumber: number } | null }[]
    const mine = documents.find((d) => d.draft !== null)!
    const own = { patientId: v.patientId, encounterId: v.encounterId }
    const read = async () => (await apiOk(doctor, 'GET', `/api/documents/${mine.documentId}?patientId=${v.patientId}&encounterId=${v.encounterId}`)).draft as { revision: number; fields: Json[] }
    const reply = await apiOk(doctor, 'POST', `/api/documents/${mine.documentId}/draft/copies`, {
      ...own, versionNumber: mine.draft!.versionNumber, attemptNumber: mine.draft!.attemptNumber, expectedRevision: (await read()).revision, sourceVersionId: previous.versionId, fieldKeys: ['behavior_goal', 'advice'], overwrite: [],
    })
    expect(reply.notCopied).toEqual(['behavior_goal', 'advice'])
    for (const key of ['behavior_goal', 'advice']) expect((await read()).fields.find((x) => x.fieldKey === key)!.text ?? '').toBe('')
  } finally {
    if (name !== '') await retire(admin, name)
    for (const o of opened) await o.close()
  }
})
