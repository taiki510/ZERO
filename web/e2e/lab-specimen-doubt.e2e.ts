// 同じ検体かもしれない結果の取消を、対応の担当に見せる（#1169。リスクA。HZ-572）の通し試験。実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。
// 文と操作は #1169 の【画面の設計】、番号（FS-13 など）はその7節の表。用語：A は取り消した報告、X は対応の指示が付いた、同じ患者に残る採取日の同じ報告。
//   ここで確かめる：「流れ」（医事職員が担当の指示）、FS-13 のうち開いている指示（対応済みは API の試験 Issue1169SpecimenDoubtInformationTests）。
//   ほかの通し試験：V-10 は lab-followups-list、V-11 は lab-followups-patient、LI-V22 は lab-remaining-resend。V-12 は実装のPR。
// 患者・報告・結び付けは、どれも API で作った実データ。応答は差し替えない。架空の患者・架空の検査会社・架空の検査だけを使う。
// 医師は本人にだけ知らせが出るので、予備の利用者に替えない（staffPage は exact で入る）。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e lab-specimen-doubt
import type { Browser, Locator, Page } from '@playwright/test'
import { api, apiOk, main, nav, sameDay, staffPage, suffix, uniqueKana, type Json, type Staff } from './support/nutrition.ts'
import { expect, test } from './support/test.ts'

type Person = { patientId: string; number: string; name: string }
type Report = { reportId: string; accession: string; day: string }
type Scene = { p: Person; a: Report; x: Report; followUpId: string; clerk: Staff; doctor: Staff }

const slash = (iso: string) => iso.replaceAll('-', '/')
const band = (page: Page) => page.getByRole('region', { name: '選んだ行の操作' })
const detailHeading = (page: Page, p: Person) => page.getByRole('heading', { name: new RegExp(`^結果への対応\\s*対象：患者ID ${p.number}`) })
const report = (page: Page, r: Report) => page.getByRole('article', { name: `検査結果 採取 ${slash(r.day)}` }).filter({ hasText: r.accession })
/** 操作の後、フォーカスがページの外（body）に落ちていない（UI-7-6）。描き直しと読み直しが終わるまで待ってから見る。 */
const focusKept = (page: Page, after: string) => expect.poll(() => page.evaluate(() => document.activeElement !== null && document.activeElement !== document.body), `${after}の後のフォーカスが body に落ちた`).toBe(true)

const HEAD_WAIT = 'この結果がこの患者のものかを、医師がまだ確かめていません。'
const HEAD_CONFIRMED = '同じ検体かもしれない別の結果が、この患者から取り消されています。'
const STOP = '医師が取消の知らせを確かめたと記録するまで、対応済みにできません。'
const MARK_WAIT = '検体の確かめ待ち（医師）'
const MARK_CONFIRMED = '同じ検体かもしれない結果の取消あり'
/** A の事実。担当の画面のどこにも出さない（応答にもない）。 */
const REASON = '架空：送り直しの前の検体と連絡'

/** 担当の種類（医事職員）。開発の種には看護師と医師の種類しかないので、前の実行が作ったものがなければ管理者で1つ作る。 */
async function ensureClerkKind(admin: Page): Promise<void> {
  const r = await api(admin, 'POST', '/api/admin/lab-followup-kinds', { requestId: crypto.randomUUID(), code: 'e2e_clerk_letter', name: '手紙で連絡（試験）', handling: 'contact', assigneeRole: 'clerk', active: true, displayOrder: 90 })
  if (r.status === 409) expect(r.json.type).toBe('urn:zero:problem:lab-followup-kind-code-taken')
  else expect(r.status, '医事職員の種類の登録').toBeLessThan(400)
}

async function importLinked(clerk: Page, source: string, tag: string, p: Json, kana: string, name: string, versionId: string, reviewer: string, day: string): Promise<Report> {
  const accession = `${source}-${tag}`
  const file = [`H,ZLR,1,${source},B-${accession},${day}T09:00:00+09:00`, ['R', accession, '', '', name, kana, '1961-07-02', 'M', day, day, 'HBA1C', 'HbA1c', 'N', '7.40', '%', '4.6', '6.2', '', 'H'].join(','), 'T,1', ''].join('\n')
  const token = (await clerk.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? ''
  const imported = await clerk.request.fetch('/api/lab-result-imports', {
    method: 'POST',
    headers: { 'X-XSRF-TOKEN': token },
    multipart: { requestId: crypto.randomUUID(), file: { name: `${accession}.csv`, mimeType: 'text/csv', buffer: Buffer.from(file, 'utf8') } },
  })
  expect(imported.status(), '架空の検査結果の取り込み').toBeLessThan(400)
  const found = (await apiOk(clerk, 'POST', '/api/lab-reports/search', { accessionNo: accession })) as { items: { reportId: string }[] }
  const reportId = found.items[0]!.reportId
  await apiOk(clerk, 'POST', `/api/lab-reports/${reportId}/links`, { requestId: crypto.randomUUID(), patientId: p.patientId, expectedDemographicsVersionId: versionId, expectedLinkNo: 1, labOrderId: null, reviewerStaffId: reviewer, reason: null })
  return { reportId, accession, day }
}

/** 本日の受付のある患者に A と X（採取日が同じ）を結び付け、医師（dev-doctor）が X だけを確認して kindCode を指示した後、医事職員が A を取り消す。 */
async function prepare(browser: Browser, kindCode: string): Promise<Scene> {
  const admin = await staffPage(browser, 'dev-admin')
  const source = `D${suffix()}`
  await apiOk(admin.page, 'POST', '/api/admin/lab-result-sources', { code: source, name: `架空検査センター ${source}`, format: 'zero-fictional-v1', active: true })
  await ensureClerkKind(admin.page)
  await admin.close()

  const clerk = await staffPage(browser, 'dev-clerk')
  const options = (await apiOk(clerk.page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const reviewer = options.physicians.find((x) => x.displayName === '架空 医師')!.staffId
  const [name, kana] = ['試験 検体', uniqueKana(8)]
  const made = await apiOk(clerk.page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), name, nameKana: kana, birthDate: '1961-07-02', sex: 'male', postalCode: null, address: null, phone: '03-0000-7711' })
  await apiOk(clerk.page, 'POST', '/api/encounters', { requestId: crypto.randomUUID(), patientId: made.patientId, departmentId: options.departments.find((x) => x.name === '内科')!.id, attendingPhysician: reviewer, visitKind: 'first', identityLinkAcknowledged: false })
  const versionId = String(((await apiOk(clerk.page, 'GET', `/api/patients/${String(made.patientId)}`)).demographicsVersion as Json).versionId)
  const p = { patientId: String(made.patientId), number: String(made.patientNumber).padStart(7, '0'), name }
  const day = new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Tokyo' }).format(new Date(Date.now() - 3 * 24 * 3600_000))
  const a = await importLinked(clerk.page, source, 'A', made, kana, name, versionId, reviewer, day)
  const x = await importLinked(clerk.page, source, 'X', made, kana, name, versionId, reviewer, day)

  const doctor = await staffPage(browser, 'dev-doctor')
  const resultIds = ((await apiOk(doctor.page, 'GET', `/api/lab-reports/${x.reportId}`)).items as { resultId: string }[]).map((i) => i.resultId)
  const review = await apiOk(doctor.page, 'POST', `/api/lab-reports/${x.reportId}/reviews`, { requestId: crypto.randomUUID(), patientId: p.patientId, linkNo: 1, resultIds })
  const kind = ((await apiOk(doctor.page, 'GET', '/api/lab-followup-kinds')).items as { kindId: string; code: string }[]).find((k) => k.code === kindCode)
  expect(kind, `種類 ${kindCode} がない`).toBeDefined()
  const instructed = await apiOk(doctor.page, 'POST', `/api/lab-reports/${x.reportId}/follow-ups`, { requestId: crypto.randomUUID(), patientId: p.patientId, linkNo: 1, reviewId: review.reviewId, resultIds, kindId: kind!.kindId, memo: '架空の相談', encounterId: null, completeAtVisit: false, occurredAt: null, note: null })
  await apiOk(clerk.page, 'POST', `/api/lab-reports/${a.reportId}/links/1/unlink`, { requestId: crypto.randomUUID(), patientId: p.patientId, reason: REASON })
  return { p, a, x, followUpId: String(instructed.followUpId), clerk, doctor }
}

async function openList(page: Page): Promise<void> {
  await nav(page).getByRole('button', { name: /^対応待ち/ }).click()
  await expect(page.getByRole('heading', { name: '対応待ち', level: 1 })).toBeVisible()
  await expect(main(page).getByText(/\d\d:\d\d 時点の内容/)).toBeVisible()
}
const listRow = (page: Page, p: Person) => main(page).getByRole('table').getByRole('row').filter({ hasText: p.number })

async function openFromList(page: Page, p: Person): Promise<void> {
  await listRow(page, p).click()
  await band(page).getByRole('button', { name: '患者を開いて対応する' }).click()
  await expect(detailHeading(page, p)).toBeVisible()
}

/** 「未確認の結果」の［知らせ］を開き、この患者の取消の知らせを返す。 */
async function openNotices(page: Page, p: Person): Promise<Locator> {
  await nav(page).getByRole('button', { name: /^未確認の結果/ }).click()
  await page.getByRole('group', { name: '範囲' }).getByRole('button', { name: /^知らせ/ }).click()
  await expect(main(page).getByText(/\d\d:\d\d 時点の内容/)).toBeVisible()
  return main(page).getByRole('status').filter({ hasText: '結び付けを取り消した結果' }).filter({ hasText: p.number })
}

/** 医師が、取消の知らせを確かめたと記録する（画面から）。止めを外すことが、窓に X の受付番号で書かれている。 */
async function acknowledge(page: Page, s: Scene): Promise<void> {
  const notice = await openNotices(page, s.p)
  await expect(notice, '止めを外せる知らせが、この医師に出ていない').toHaveCount(1)
  await notice.getByRole('button', { name: '確かめたと記録する' }).click()
  const d = page.getByRole('dialog', { name: '結び付けの取消の知らせを確かめたと記録する' })
  await expect(d).toContainText(s.p.number)
  await expect(d).toContainText(new RegExp(`受付番号\\s*${s.x.accession}\\s*の結果への対応を、担当が対応済みにできるようになります。`))
  await d.getByRole('button', { name: '記録する', exact: true }).click()
  await expect(d).toHaveCount(0)
  await expect(main(page).getByText(/知らせを確かめたと記録しました/)).toBeVisible()
  await focusKept(page, '知らせを確かめたと記録')
}

const stateOf = async (page: Page, s: Scene, id = s.followUpId) => (await apiOk(page, 'GET', `/api/patients/${s.p.patientId}/lab-followups/${id}`)).state

async function complete(page: Page, s: Scene): Promise<void> {
  await main(page).getByRole('button', { name: '対応済みにする' }).click()
  const d = page.getByRole('dialog', { name: '対応済みにする' })
  await expect(d).toContainText(s.p.number)
  await d.getByRole('combobox', { name: /伝えた方法/ }).selectOption('phone')
  await d.getByRole('button', { name: '対応済みにする', exact: true }).click()
  await expect(page.getByText(/対応済みにしました（\d\d:\d\d）/).first()).toBeVisible()
  await focusKept(page, '対応済みに')
}

// ======================================================================

test('HZ-572・流れ：A の結び付けの取消の後、担当の医事職員に一覧と詳細の注意が出て対応済みにできず、医師が知らせを確かめたと記録し、担当が書きかけの試みを残したまま［読み直す］と、対応済みにできる。各操作の後のフォーカスが body でない', async ({ page, browser }) => {
  await sameDay(page, 420_000)
  const s = await prepare(browser, 'e2e_clerk_letter')
  const clerk = s.clerk.page
  try {
    // ---- 担当：一覧の印と次にすること、詳細の注意と押せない理由 ----
    await openList(clerk)
    await expect(listRow(clerk, s.p)).toHaveCount(1)
    await expect(listRow(clerk, s.p)).toContainText(MARK_WAIT)
    await expect(listRow(clerk, s.p)).toContainText('連絡の前に医師に確かめる')
    await expect(main(clerk).getByText(/検体の確かめ待ち\s*\d+件/).last()).toBeVisible()
    await openFromList(clerk, s.p)
    await focusKept(clerk, '一覧から患者を開いた')
    const m = main(clerk)
    await expect(m.getByText(HEAD_WAIT)).toBeVisible()
    await expect(m.getByText(/連絡の前に、伝えてよいかを、指示した医師（架空 医師）に確かめてください。/)).toBeVisible()
    await expect(m.getByRole('button', { name: '対応済みにする' })).toBeDisabled()
    await expect(m.getByText(STOP)).toBeVisible()
    for (const secret of [s.a.accession, REASON]) await expect(clerk.getByText(secret), 'A の事実を担当に出した').toHaveCount(0)

    // ---- 連絡の試みの書きかけ。医師がまだ記録していない間に［読み直す］を押しても残る ----
    const draft = `書きかけ ${s.x.accession}`
    const note = m.getByRole('textbox', { name: /^メモ/ })
    await m.getByRole('combobox', { name: /結果/ }).selectOption('not_reached')
    await note.fill(draft)
    const reread = m.getByRole('button', { name: '読み直す', exact: true })
    await reread.click()
    await expect(reread).toBeFocused()
    await expect(m.getByText(HEAD_WAIT)).toBeVisible()
    await expect(note).toHaveValue(draft)

    // ---- 医師：知らせを確かめたと記録する ----
    await acknowledge(s.doctor.page, s)

    // ---- 担当：［読み直す］で注意が変わり、対応済みにできる ----
    await reread.click()
    await expect(m.getByText(HEAD_CONFIRMED)).toBeVisible()
    await expect(m.getByText(HEAD_WAIT)).toHaveCount(0)
    await expect(m.getByText(STOP)).toHaveCount(0)
    await expect(detailHeading(clerk, s.p)).toBeFocused() // 押したボタンが消えるので、画面の見出しへ
    await expect(note, '読み直しで書きかけが消えた').toHaveValue(draft)
    await expect(m.getByRole('combobox', { name: /結果/ })).toHaveValue('not_reached')
    // 「確かめた」後も、伝えてよいとは書かない
    await expect(m.getByText(/この患者のものと決まったわけではありません。/)).toBeVisible()
    await m.getByRole('button', { name: '連絡の試みを記録する' }).click()
    await expect(m.getByText(/記録しました（\d\d:\d\d）/).first()).toBeVisible()
    await expect(note).toHaveValue('')
    await focusKept(clerk, '連絡の試みを記録')
    await complete(clerk, s)
    expect(await stateOf(clerk, s)).toBe('completed')
    await openList(clerk)
    await expect(listRow(clerk, s.p)).toHaveCount(0)
  } finally {
    await s.clerk.close()
    await s.doctor.close()
  }
})

test('HZ-572・FS-13（開いている指示だけ。対応済みは API の試験）：X に関わらない医師には知らせが出ないが、詳細の「知らせが出ていないとき」のとおりに取り下げて指示し直すと知らせが出て、記録すると担当が対応済みにできる', async ({ page, browser }) => {
  await sameDay(page, 480_000)
  const s = await prepare(browser, 'phone')
  await s.clerk.close()
  const other = await staffPage(browser, 'dev-doctor-b')
  try {
    // ---- 関わらない医師：知らせはない。患者を開いて、結果への対応へ ----
    const e = other.page
    expect(await (await openNotices(e, s.p)).count(), '関わらない医師に知らせが出た').toBe(0)
    await nav(e).getByRole('button', { name: '受付一覧' }).click()
    await e.getByRole('row').filter({ hasText: s.p.number }).click()
    await band(e).getByRole('button', { name: '診察画面を開く' }).click()
    await expect(e.getByRole('heading', { name: new RegExp(`診察\\s*対象：患者ID ${s.p.number}`) })).toBeVisible()
    await nav(e).getByRole('button', { name: '結果への対応', exact: true }).click()
    await expect(detailHeading(e, s.p)).toBeVisible()
    const m = main(e)
    await expect(m.getByText(HEAD_WAIT)).toBeVisible()
    const how = m.getByText('知らせが出ていないとき', { exact: true })
    const again = m.getByText(/この指示を取り下げ、検査結果の画面の［対応を指示する］で指示し直してください。あなたにも知らせが出ます。/)
    await expect(again, '閉じた状態で出す').toBeHidden()
    await how.click()
    await expect(again).toBeVisible()

    // ---- 書いてあるとおりに：取り下げる → 検査結果の画面で指示し直す ----
    await m.getByRole('button', { name: '指示を取り下げる' }).click()
    const withdraw = e.getByRole('dialog', { name: '指示を取り下げる' })
    await withdraw.getByRole('textbox', { name: /取り下げる理由/ }).fill('架空：指示し直すため')
    await withdraw.getByRole('button', { name: '取り下げる', exact: true }).click()
    await expect(withdraw).toHaveCount(0)
    await expect(m.getByText(/取り下げました（\d\d:\d\d）/).first()).toBeVisible()
    await focusKept(e, '取り下げ')
    expect(await stateOf(e, s)).toBe('withdrawn')
    await m.getByRole('button', { name: 'この報告の結果を開く' }).click()
    await expect(report(e, s.x)).toBeVisible()
    await report(e, s.x).getByRole('button', { name: '対応を指示する' }).click()
    const instruct = e.getByRole('dialog', { name: '対応を指示する' })
    await expect(instruct).toContainText(s.p.number)
    await instruct.getByRole('combobox', { name: /対応の種類/ }).selectOption({ label: '電話で連絡' })
    await instruct.getByRole('button', { name: '指示する', exact: true }).click()
    await expect(instruct).toHaveCount(0)
    await focusKept(e, '指示し直し')
    // 指示し直しただけでは止めは外れず、印が出たまま
    await expect(report(e, s.x)).toContainText(MARK_WAIT)
    const mine = ((await apiOk(e, 'GET', `/api/patients/${s.p.patientId}/lab-followups`)).reports as { followUps: { followUpId: string; state: string }[] }[]).flatMap((r) => r.followUps)
    const fresh = mine.find((f) => f.followUpId !== s.followUpId)
    expect(fresh?.state, '新しい指示').toBe('pending')

    await acknowledge(e, s)

    // ---- 担当（看護師）：対応済みにできる ----
    const nurse = await staffPage(browser, 'dev-nurse')
    try {
      await openList(nurse.page)
      await expect(listRow(nurse.page, s.p)).toHaveCount(1) // 取り下げた前の指示は出ない
      await expect(listRow(nurse.page, s.p)).toContainText(MARK_CONFIRMED)
      await openFromList(nurse.page, s.p)
      await expect(main(nurse.page).getByText(HEAD_CONFIRMED)).toBeVisible()
      await complete(nurse.page, s)
      expect(await stateOf(nurse.page, s, fresh!.followUpId)).toBe('completed')
    } finally {
      await nurse.close()
    }
  } finally {
    await other.close()
    await s.doctor.close()
  }
})
