// 検査結果への対応の画面のうち、患者を開いた側（#1026。リスクA。docs/specs/lab-result-followups.md 13節）の通し試験。実装より先に qa が書いた（実装前の受入テスト）。
// 本物のブラウザと手元で起動したアプリで、次を確かめる（設計メモ 13.12 の表のうち、#1026 の画面の分だけ。V-10・K-11・V-13 の取消の知らせの窓は lab-followups-list.e2e.ts）。
//   V-11：看護師と医師の LF2（帯2、見出しの行、4つの確かめの知らせ（検体の確かめ待ちは #1169）、電話番号、2つのボタンと4つの押せない理由）。電話番号の違う同じ読みの患者を先に開いてから切り替える。
//   V-12：医師の診察画面（参照の面の4つのタブの名前、件数の行、［受診時に説明したと記録する］、見出しの行が1行）。
//   V-13（残りの3つの窓）：対応済みにする・受診時に説明したと記録する・確認の続きの段。
//   K-12・K-13 と、指示から完了までの流れ（実データ）。
// 患者・受付・報告・指示は、どれも API で作った実データ。確かめる状態のうち API だけでは重ねにくいもの（3つの知らせが重なる・試みが10件・種類が最も多い）は、
// 本物の応答の一部の項目だけをブラウザの中で差し替える。架空の患者・架空の検査会社・架空の検査だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e lab-followups-patient
import type { Locator, Page } from '@playwright/test'
import { caseMeter } from './support/caseMeter.ts'
import { waitBeforeDayChange } from './support/caseClock.ts'
import { loginByScreen } from './support/devApp.ts'
import { expect, test } from './support/test.ts'

type Json = Record<string, unknown>

const SIZES = [
  { width: 1366, height: 768 },
  { width: 1366, height: 660 },
] as const

const nav = (page: Page) => page.getByRole('navigation', { name: '業務の行き先' })
const main = (page: Page) => page.getByRole('main')
const band2 = (page: Page) => page.getByRole('region', { name: '開いている患者' })
const rowBand = (page: Page) => page.getByRole('region', { name: '選んだ行の操作' })
const labTab = (page: Page) => page.getByRole('tab', { name: /^検査結果/ })
const slash = (iso: string) => iso.replaceAll('-', '/')

/**
 * 要素の文字の全体がビューポートの中にあり、行ごとの左・真ん中・右の点を指したときにその要素自身が当たる（切れていない・ほかのものに覆われていない）。
 * toBeInViewport は一部が入るだけで通るので使わない（lab-followups-list.e2e.ts と同じ）。
 */
async function expectWhole(l: Locator, label: string): Promise<void> {
  await expect(l, `${label} が1つに決まらない`).toHaveCount(1)
  const seen = await l.evaluate((el) => {
    const range = document.createRange()
    range.selectNodeContents(el)
    const r = range.getBoundingClientRect()
    const inside = r.width > 0 && r.left >= 0 && r.top >= 0 && r.right <= document.documentElement.clientWidth + 0.5 && r.bottom <= document.documentElement.clientHeight + 0.5
    const onTop = Array.from(range.getClientRects())
      .filter((q) => q.width > 2 && q.height > 2)
      .every((q) =>
        [q.left + 1, q.left + q.width / 2, q.right - 1].every((x) => {
          const hit = document.elementFromPoint(x, q.top + q.height / 2)
          return hit !== null && (el.contains(hit) || hit.contains(el))
        }),
      )
    return { inside, onTop, rect: `${Math.round(r.left)},${Math.round(r.top)}〜${Math.round(r.right)},${Math.round(r.bottom)}` }
  })
  expect(seen.inside && seen.onTop, `${label} がスクロールせずに全部見えない（${seen.rect}）`).toBe(true)
}

// ======================================================================
// 準備（API）
// ======================================================================

async function api(page: Page, method: string, path: string, body?: unknown): Promise<{ status: number; json: Json }> {
  const token = (await page.context().cookies()).find((x) => x.name === 'XSRF-TOKEN')?.value ?? ''
  const response = await page.request.fetch(path, { method, headers: { 'X-XSRF-TOKEN': token, 'Content-Type': 'application/json' }, data: body === undefined ? undefined : JSON.stringify(body) })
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

const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワ'
const pick = (from: string, n: number) => Array.from({ length: n }, () => from[Math.floor(Math.random() * from.length)]).join('')
/** 13.12 の「氏名とカナが長い」：氏名10字・カナ13字。 */
const longName = '架空川原 美知恵莉子'
const dayBefore = (days: number) => new Intl.DateTimeFormat('sv-SE', { timeZone: 'Asia/Tokyo' }).format(new Date(Date.now() - days * 24 * 3600_000))

type Person = { patientId: string; number: string; versionId: string; name: string; kana: string; birthDate: string; phone: string }
type Reviewer = { staffId: string; departmentId: string }
type Lab = { reportId: string; collectedOn: string }

/** 流している途中で日付をまたぐと受付が「本日」でなくなる。case01.e2e.ts と同じ形でよける。 */
async function guardDayChange(page: Page): Promise<void> {
  const dateHeader = (await page.request.get('/')).headers()['date']
  expect(dateHeader, 'サーバーの応答に Date の見出しがない').toBeDefined()
  const wait = waitBeforeDayChange(new Date(String(dateHeader)))
  test.setTimeout(420_000 + wait)
  if (wait > 0) await page.waitForTimeout(wait)
}

async function prepareVisit(page: Page, who: Reviewer, kana: string, birthDate: string, phone: string): Promise<Person> {
  const input = { name: longName, nameKana: kana, birthDate, sex: 'male', postalCode: null, address: null, phone }
  const first = await api(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), ...input })
  let patient = first.json
  if (first.status === 409) {
    const candidates = ((first.json.candidates ?? []) as { patientId: string }[]).map((x) => x.patientId)
    patient = await apiOk(page, 'POST', '/api/patients', { requestId: crypto.randomUUID(), ...input, duplicateDecision: { kind: 'register_as_distinct', candidatePatientIds: candidates } })
  } else {
    expect(first.status, '架空の患者の登録').toBeLessThan(400)
  }
  const patientId = String(patient.patientId)
  await apiOk(page, 'POST', '/api/encounters', { requestId: crypto.randomUUID(), patientId, departmentId: who.departmentId, attendingPhysician: who.staffId, visitKind: 'first', identityLinkAcknowledged: false })
  const read = await apiOk(page, 'GET', `/api/patients/${patientId}`)
  // 画面で探す電話番号は、保存の形（区切りを除いた数字。docs/specs/patients.md の入力の決まり）。登録には区切りつきのまま送る
  return { patientId, number: String(patient.patientNumber).padStart(7, '0'), versionId: String((read.demographicsVersion as Json).versionId), name: longName, kana, birthDate, phone: phone.replaceAll('-', '') }
}

async function importAndLink(page: Page, source: string, no: number, p: Person, reviewer: Reviewer, collectedOn: string): Promise<Lab> {
  const accession = `${source}-${no}`
  const file = [
    `H,ZLR,1,${source},B-${accession},${collectedOn}T09:00:00+09:00`,
    ['R', accession, '', '', p.name, p.kana, p.birthDate, 'M', collectedOn, collectedOn, 'HBA1C', 'HbA1c', 'N', '7.40', '%', '4.6', '6.2', '', 'H'].join(','),
    'T,1',
    '',
  ].join('\n')
  const token = (await page.context().cookies()).find((x) => x.name === 'XSRF-TOKEN')?.value ?? ''
  const imported = await page.request.fetch('/api/lab-result-imports', {
    method: 'POST',
    headers: { 'X-XSRF-TOKEN': token },
    multipart: { requestId: crypto.randomUUID(), file: { name: `${accession}.csv`, mimeType: 'text/csv', buffer: Buffer.from(file, 'utf8') } },
  })
  expect(imported.status(), '架空の検査結果の取り込み').toBeLessThan(400)
  const items = (await apiOk(page, 'GET', '/api/lab-reports/unmatched?limit=500')).items as { reportId: string; accessionNo: string }[]
  const reportId = items.find((x) => x.accessionNo === accession)?.reportId
  expect(reportId, `取り込んだ報告 ${accession} が結び付け待ちにない`).toBeDefined()
  await apiOk(page, 'POST', `/api/lab-reports/${reportId}/links`, { requestId: crypto.randomUUID(), patientId: p.patientId, expectedDemographicsVersionId: p.versionId, expectedLinkNo: 1, labOrderId: null, reviewerStaffId: reviewer.staffId, reason: null })
  return { reportId: String(reportId), collectedOn }
}

/** 管理者と医事職員の準備：同じ読みで生年月日と電話番号の違う P1・P2 と、患者ごとの報告（日数前の採取日で指定）。終わったら医事職員のログインを抜ける。 */
async function prepare(page: Page, days: { p1: number[]; p2: number[] }): Promise<{ source: string; p1: Person; p2: Person; labs1: Lab[]; labs2: Lab[] }> {
  await guardDayChange(page)
  await page.goto('/')
  await loginByScreen(page, 'dev-admin')
  const source = `F${pick('ABCDEFGHJKLMNPQRSTUVWXYZ23456789', 6)}`
  await apiOk(page, 'POST', '/api/admin/lab-result-sources', { code: source, name: `架空検査センター ${source}`, format: 'zero-fictional-v1', active: true })
  await logout(page)
  await loginByScreen(page, 'dev-clerk')
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const reviewer = { staffId: options.physicians.find((x) => x.displayName === '架空 医師')!.staffId, departmentId: options.departments.find((x) => x.name === '内科')!.id }
  const kana = `カクウ${pick(letters, 3)} ${pick(letters, 6)}`
  const p1 = await prepareVisit(page, reviewer, kana, '1958-03-14', '03-0000-7711')
  const p2 = await prepareVisit(page, reviewer, kana, '1961-07-02', '03-0000-8822')
  const labs1: Lab[] = []
  const labs2: Lab[] = []
  let no = 0
  for (const d of days.p1) labs1.push(await importAndLink(page, source, ++no, p1, reviewer, dayBefore(d)))
  for (const d of days.p2) labs2.push(await importAndLink(page, source, ++no, p2, reviewer, dayBefore(d)))
  await logout(page)
  return { source, p1, p2, labs1, labs2 }
}

/** 医師として：結果を確認済みにし、対応を指示する（開発の種の code で選ぶ）。指示の ID を返す。 */
async function reviewAndInstruct(page: Page, lab: Lab, p: Person, code: string, memo: string): Promise<string> {
  const detail = await apiOk(page, 'GET', `/api/lab-reports/${lab.reportId}`)
  const resultIds = (detail.items as { resultId: string }[]).map((x) => x.resultId)
  const review = await apiOk(page, 'POST', `/api/lab-reports/${lab.reportId}/reviews`, { requestId: crypto.randomUUID(), patientId: p.patientId, linkNo: 1, resultIds })
  const kind = ((await apiOk(page, 'GET', '/api/lab-followup-kinds')).items as { kindId: string; code: string }[]).find((k) => k.code === code)
  expect(kind, `開発の種に種類 ${code} がない`).toBeDefined()
  const made = await apiOk(page, 'POST', `/api/lab-reports/${lab.reportId}/follow-ups`, { requestId: crypto.randomUUID(), patientId: p.patientId, linkNo: 1, reviewId: review.reviewId, resultIds, kindId: kind!.kindId, memo, encounterId: null, completeAtVisit: false, occurredAt: null, note: null })
  return String(made.followUpId)
}

const stateOf = async (page: Page, p: Person, followUpId: string) => (await apiOk(page, 'GET', `/api/patients/${p.patientId}/lab-followups/${followUpId}`)).state

// ======================================================================
// 画面の操作
// ======================================================================

async function openFromList(page: Page, p: Person): Promise<void> {
  await nav(page).getByRole('button', { name: /^対応待ち/ }).click()
  await expect(page.getByRole('heading', { name: '対応待ち', level: 1 })).toBeVisible()
  await page.getByRole('row').filter({ hasText: p.number }).click()
  await rowBand(page).getByRole('button', { name: '患者を開いて対応する' }).click()
  await expect(page.getByRole('heading', { name: new RegExp(`^結果への対応\\s*対象：患者ID ${p.number}`) })).toBeVisible()
}

async function openExam(page: Page, p: Person): Promise<void> {
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  await page.getByRole('row').filter({ hasText: p.number }).click()
  await rowBand(page).getByRole('button', { name: '診察画面を開く' }).click()
  await expect(page.getByRole('heading', { name: new RegExp(`診察\\s*対象：患者ID ${p.number}`) })).toBeVisible()
}

/**
 * 診察画面の［検査結果］のタブを開き、開いたときの読み直しが終わるまで待つ。
 * タブを押すと、先に読んであった内容が一瞬出てから「検査結果を読み込んでいます…」に替わり、読み終わるとまた出る。押してすぐ位置を測ると、
 * 消えた瞬間に当たって落ちる（PR #1090 の動作確認 M2）。読み直しは表 → 報告の順なので、押した後の表の読みに続く報告の読みの応答を待つ。
 */
async function openLabTab(page: Page, p: Person): Promise<void> {
  // 診察画面を開いたときの読みが終わると、タブの名前に件数が出る（この後の表の読みは、押したことによる読み直しだけ）
  await expect(labTab(page)).toHaveText(/未確認 \d+/)
  let reread = false
  const asked = page.waitForRequest((r) => {
    const path = new URL(r.url()).pathname
    if (path === `/api/patients/${p.patientId}/lab-results`) reread = true
    return reread && r.method() === 'GET' && /^\/api\/lab-reports\/[^/]+$/.test(path)
  })
  await labTab(page).click()
  const response = await (await asked).response()
  expect(response?.status(), '読み直した報告の応答').toBe(200)
  await expect(page.getByRole('article', { name: /^検査結果 採取/ })).toBeVisible()
}

/** 窓の患者の識別（氏名・患者ID・生年月日・年齢）と、実行のボタン・閉じるボタンが、項目ごとに全部見える（V-13）。 */
async function expectDialogWhole(d: Locator, p: Person, when: string, action: string, cancel: string): Promise<void> {
  await expectWhole(d.getByText(p.name).last(), `${when}：窓の氏名`)
  await expectWhole(d.getByText(p.number).last(), `${when}：窓の患者ID`)
  await expectWhole(d.getByText(new RegExp(slash(p.birthDate))).last(), `${when}：窓の生年月日`)
  await expectWhole(d.getByText(/満\d+歳/).last(), `${when}：窓の年齢`)
  await expectWhole(d.getByRole('button', { name: action, exact: true }), `${when}：［${action}］`)
  await expectWhole(d.getByRole('button', { name: cancel, exact: true }), `${when}：［${cancel}］`)
}

/** その口への POST を、放すまで止めてから切る（送信中と、結果が分からない間を作る）。 */
async function holdAndCut(page: Page, url: RegExp): Promise<{ cut: () => void; restore: () => Promise<void> }> {
  let cut: () => void = () => undefined
  const held = new Promise<void>((r) => {
    cut = r
  })
  await page.route(url, async (route) => {
    if (route.request().method() !== 'POST') return route.fallback()
    await held
    await route.abort('connectionreset')
  })
  return { cut, restore: () => page.unroute(url) }
}

const memo500 = '食事の内容と運動の様子を聞き取り、次の受診の時期を相談する。'.repeat(20).slice(0, 500)
const tenActions = (done: boolean): Json[] =>
  Array.from({ length: 10 }, (_, i) => ({
    actionId: crypto.randomUUID(),
    entryKind: done && i === 9 ? 'completion' : 'attempt',
    occurredAt: new Date(Date.now() - (20 - i) * 60_000).toISOString(),
    method: 'phone',
    result: done && i === 9 ? null : 'not_reached',
    encounterId: null,
    note: '留守番電話につながった。かけ直す時間を家族に聞いた。',
    recordedBy: { staffId: crypto.randomUUID(), displayName: '試験 看護' },
    recordedAt: new Date(Date.now() - (20 - i) * 60_000).toISOString(),
    retraction: null,
  }))

// ======================================================================

/** V-11：4つの知らせの見出しの文、電話番号、2つのボタンと、押せない理由の全部。知らせの本文の続きはスクロールで読めればよい（#1169 の画面の設計 7節）。 */
async function expectV11(page: Page, p: Person, at: string): Promise<void> {
  const b = band2(page)
  for (const [text, label] of [[p.number, '患者ID'], [p.name, '氏名'], [p.kana, 'カナ'], [slash(p.birthDate), '生年月日'], [/満?\d+歳/, '年齢'], ['同じ読みの患者あり', '同じ読みの印'], [/アレルギー[：:]\s*あり/, 'アレルギー']] as const)
    await expectWhole(b.getByText(text).last(), `${at} 帯2の${label}`)
  const m = main(page)
  await expectWhole(m.getByRole('heading', { name: new RegExp(`対象：患者ID ${p.number}.*${p.name}`) }), `${at} 見出しの行の患者`)
  await expectWhole(m.getByText('連絡がつかず残す', { exact: true }).first(), `${at} 状態`)
  for (const text of [/検体の取り違えの疑いがあります。/, 'この結果がこの患者のものかを、医師がまだ確かめていません。', /結果が訂正されました（/, /医師が訂正後の値をまだ確認していません/]) await expectWhole(m.getByText(text).last(), `${at} 知らせ ${String(text)}`)
  await expectWhole(m.getByText(p.phone).last(), `${at} 電話番号`)
  await expectWhole(m.getByRole('button', { name: '連絡の試みを記録する' }), `${at} ［連絡の試みを記録する］`)
  const complete = m.getByRole('button', { name: '対応済みにする' })
  await expectWhole(complete, `${at} ［対応済みにする］`)
  await expect(complete).toBeDisabled()
  for (const text of ['検体の取り違えの疑いが消えるまで、対応済みにできません。', '医師が取消の知らせを確かめたと記録するまで、対応済みにできません。', '医師が訂正後の値を確認し直すまで、対応済みにできません。', '先に［訂正後の値を見たと記録する］を押してください。']) await expectWhole(m.getByText(text, { exact: true }), `${at} 押せない理由「${text}」`)
}

test('V-11・V-13（対応済みにする窓だけ）・FS-1・FS-2（電話番号の切り替えだけ）：看護師と医師（V-13 と切り替えは看護師だけ）・1366×768 と 1366×660・4つの確かめの知らせが重なり、メモ500字・記録10件・長い氏名とカナ・同じ読みとアレルギーの印の患者で、項目ごとに全部見える', async ({ page }) => {
  const { p1, p2, labs1, labs2 } = await prepare(page, { p1: [1], p2: [1] })
  await loginByScreen(page, 'dev-doctor')
  await reviewAndInstruct(page, labs1[0]!, p1, 'phone', '架空の相談')
  const id2 = await reviewAndInstruct(page, labs2[0]!, p2, 'phone', memo500)
  await apiOk(page, 'POST', `/api/patients/${p2.patientId}/allergies/entries`, { requestId: crypto.randomUUID(), patientId: p2.patientId, category: 'drug', cause: '架空の薬', symptom: '全身の発疹' })
  await logout(page)

  // P2 の指示の詳細（7.4）だけ、知らせの項目と記録の並びを差し替える。marks が偽なら、知らせのない（対応済みにできる）状態
  let marks = true
  await page.route(new RegExp(`/api/patients/${p2.patientId}/lab-followups/${id2}(\\?.*)?$`), async (route) => {
    const real = await route.fetch()
    const body = (await real.json()) as Json
    Object.assign(body, { attemptCount: 10, state: 'unreached', actions: tenActions(false) })
    if (marks) {
      Object.assign(body, {
        correctionMark: { correctionId: crypto.randomUUID(), importedAt: new Date().toISOString(), changedItemNames: ['HbA1c'] },
        correctionValuesWithheld: false,
        correctionValues: { items: [{ itemName: 'HbA1c', beforeValue: '7.40', afterValue: '8.80', unit: '%', resultId: crypto.randomUUID() }], currentResultIds: [crypto.randomUUID()] },
        blockedCorrection: { latestRejectedAt: new Date().toISOString(), reason: 'identity-changed', count: 1, rejectionId: crypto.randomUUID(), identitySuspect: true, acknowledged: false },
        reportReviewState: 'pending-corrected',
        specimenDoubt: { confirmedByPhysician: false },
      })
    }
    await route.fulfill({ response: real, json: body })
  })

  await loginByScreen(page, 'dev-nurse')
  for (const size of SIZES) {
    const at = `${size.width}×${size.height}`
    await page.setViewportSize(size)
    marks = true
    // 電話番号の違う P1 を先に開いてから、P2 に切り替える
    await openFromList(page, p1)
    await expect(main(page).getByText(p1.phone)).toBeVisible()
    await openFromList(page, p2)
    await expect(main(page).getByText(p2.phone)).toBeVisible()
    await expect(page.getByText(p1.phone), `${at}：前の患者の電話番号が残っている`).toHaveCount(0)

    await expectWhole(main(page).getByRole('button', { name: '対応待ちの一覧に戻る' }), `${at} ［対応待ちの一覧に戻る］`)
    await expectV11(page, p2, at)

    // V-13：対応済みにする窓（知らせのない状態で開き直す）
    marks = false
    await openFromList(page, p2)
    await main(page).getByRole('button', { name: '対応済みにする' }).click()
    const d = page.getByRole('dialog', { name: '対応済みにする' })
    await expect(d).toBeVisible()
    await expectDialogWhole(d, p2, `${at} 開いた直後（方法未選択）`, '対応済みにする', 'やめる')
    await d.getByRole('combobox', { name: /伝えた方法/ }).selectOption('phone')
    await d.getByRole('textbox', { name: /メモ/ }).fill(memo500)
    await expectDialogWhole(d, p2, `${at} メモ500字`, '対応済みにする', 'やめる')
    const net = await holdAndCut(page, new RegExp(`/api/lab-followups/${id2}/actions$`))
    await d.getByRole('button', { name: '対応済みにする', exact: true }).click()
    await expectDialogWhole(d, p2, `${at} 送信中`, '対応済みにしています…', 'やめる')
    net.cut()
    await expect(d.getByRole('alert')).toBeVisible()
    await expectWhole(d.getByRole('alert'), `${at} 結果が分からない間の知らせ`)
    await expectDialogWhole(d, p2, `${at} 結果が分からない間`, '対応済みにする', 'やめる')
    await d.getByRole('button', { name: 'やめる' }).click()
    await net.restore()
  }
  expect(await stateOf(page, p2, id2), '確かめの間に対応済みになった').not.toBe('completed')
  await logout(page)

  // 医師：左の列の［結果への対応］から開く（文は医師の方が長い。#1169 の画面の設計 3.2）
  marks = true
  await loginByScreen(page, 'dev-doctor')
  for (const size of SIZES) {
    await page.setViewportSize(size)
    await openExam(page, p2)
    await nav(page).getByRole('button', { name: '結果への対応', exact: true }).click()
    await expect(page.getByRole('heading', { name: new RegExp(`^結果への対応\\s*対象：患者ID ${p2.number}`) })).toBeVisible()
    await expectV11(page, p2, `医師 ${size.width}×${size.height}`)
  }
})

test('V-12・V-13（受診時に説明したと記録する窓・確認の続きの段だけ）：医師・1366×768 と 1366×660・開いている「受診時に説明」が1件の患者で、タブの名前4つ・件数の行・ボタンが全部見え、見出しの行は1行。窓は内容が最も長いときも識別とボタンが見える', async ({ page }) => {
  const { p1, p2, labs1, labs2 } = await prepare(page, { p1: [1], p2: [1, 2] })
  await loginByScreen(page, 'dev-doctor')
  const id1 = await reviewAndInstruct(page, labs1[0]!, p1, 'explain_at_visit', memo500)
  for (let i = 0; i < 10; i++)
    await apiOk(page, 'POST', `/api/lab-followups/${id1}/actions`, { requestId: crypto.randomUUID(), patientId: p1.patientId, entryKind: 'attempt', occurredAt: new Date().toISOString(), method: 'phone', result: 'not_reached', note: null, encounterId: null, retractsActionId: null })
  // 種類の選び肢を最も多く（本物の並びの後に、選べない架空の種類を足す）
  await page.route(/\/api\/lab-followup-kinds$/, async (route) => {
    const real = await route.fetch()
    const body = (await real.json()) as { items: Json[] }
    const more = Array.from({ length: 27 }, (_, i) => ({ kindId: crypto.randomUUID(), code: `fictional_${i}`, name: `架空の対応の種類その${i + 1}（長い名前の確かめ）`, handling: 'contact', assigneeRole: 'nurse' }))
    await route.fulfill({ response: real, json: { ...body, items: [...body.items, ...more] } })
  })

  for (const [i, size] of SIZES.entries()) {
    const at = `${size.width}×${size.height}`
    await page.setViewportSize(size)

    // V-12：既定の「本日と前回」のまま、タブを開く前に4つのタブの名前が見える
    await openExam(page, p1)
    await expect(page.getByRole('tab', { name: '本日と前回' })).toHaveAttribute('aria-selected', 'true')
    for (const name of ['本日と前回', '前回まで', '検査結果（未確認 0・受診時に説明 1）', '病名・既往歴']) await expectWhole(page.getByRole('tab', { name, exact: true }), `${at} タブ「${name}」`)
    const title = page.getByRole('heading', { name: new RegExp(`診察\\s*対象：患者ID ${p1.number}`) })
    const back = main(page).getByRole('button', { name: '受付一覧に戻る' })
    const [t, k] = [await title.boundingBox(), await back.boundingBox()]
    expect(t!.y < k!.y + k!.height && k!.y < t!.y + t!.height, `${at}：［受付一覧に戻る］が見出しと別の行に折り返した`).toBe(true)
    const lines = await title.evaluate((el) => {
      const range = document.createRange()
      range.selectNodeContents(el)
      const rects = Array.from(range.getClientRects()).filter((r) => r.width > 0)
      return Math.max(...rects.map((r) => r.top)) - Math.min(...rects.map((r) => r.top)) < Math.min(...rects.map((r) => r.height))
    })
    expect(lines, `${at}：見出しが2行に折れた`).toBe(true)
    await openLabTab(page, p1)
    await expectWhole(page.getByText(/受診時に説明する結果：\s*1件/).last(), `${at} 件数の行`)
    const explain = page.getByRole('article', { name: /^検査結果 採取/ }).getByRole('button', { name: '受診時に説明したと記録する' })
    await expectWhole(explain, `${at} ［受診時に説明したと記録する］`)

    // V-13：受診時に説明したと記録する窓
    await explain.click()
    const d = page.getByRole('dialog', { name: '受診時に説明したと記録する' })
    await expect(d).toBeVisible()
    await expectDialogWhole(d, p1, `${at} 説明の窓 開いた直後`, '説明したと記録する', 'やめる')
    await d.getByRole('textbox', { name: /メモ/ }).fill(memo500)
    await expectDialogWhole(d, p1, `${at} 説明の窓 メモ500字`, '説明したと記録する', 'やめる')
    const sent = await holdAndCut(page, new RegExp(`/api/lab-followups/${id1}/actions$`))
    await d.getByRole('button', { name: '説明したと記録する', exact: true }).click()
    await expectDialogWhole(d, p1, `${at} 説明の窓 送信中`, '記録しています…', 'やめる')
    sent.cut()
    await expect(d.getByRole('alert')).toBeVisible()
    await expectDialogWhole(d, p1, `${at} 説明の窓 結果が分からない間`, '説明したと記録する', 'やめる')
    await d.getByRole('button', { name: 'やめる' }).click()
    await sent.restore()

    // V-13：確認の続きの段（P2 の未確認の報告を1つずつ使う）
    const lab = labs2[1 - i]! // 開くのは未確認のうち古い順（13.3 の決め方）
    await openExam(page, p2)
    await openLabTab(page, p2)
    const report= page.getByRole('article', { name: `検査結果 採取 ${slash(lab.collectedOn)}` })
    await report.getByRole('button', { name: '確認済みにする' }).click()
    await page.getByRole('dialog').getByRole('button', { name: '確認済みにする', exact: true }).click()
    const next = page.getByRole('dialog', { name: '検査結果を確認済みにしました' })
    await expect(next).toBeVisible()
    await expect(next.getByRole('combobox', { name: /対応の種類/ }).locator('option', { hasText: 'その27（' }), '種類の選び肢が最大になっていない').toHaveCount(1)
    await expectDialogWhole(next, p2, `${at} 続きの段 確認した直後（種類未選択）`, '指示する', '対応を指示せずに閉じる')
    await next.getByRole('combobox', { name: /対応の種類/ }).selectOption({ label: '電話で連絡' })
    await next.getByRole('textbox', { name: /メモ/ }).fill(memo500)
    await expectDialogWhole(next, p2, `${at} 続きの段 メモ500字`, '指示する', '対応を指示せずに閉じる')
    const instruct = await holdAndCut(page, new RegExp(`/api/lab-reports/${lab.reportId}/follow-ups$`))
    await next.getByRole('button', { name: '指示する', exact: true }).click()
    await expectDialogWhole(next, p2, `${at} 続きの段 送信中`, '指示しています…', '対応を指示せずに閉じる')
    instruct.cut()
    await expect(next.getByRole('alert')).toBeVisible()
    await expectDialogWhole(next, p2, `${at} 続きの段 結果が分からない間`, '指示する', '対応を指示せずに閉じる')
    await next.getByRole('button', { name: '対応を指示せずに閉じる' }).click()
    await expect(report).toContainText('対応の指示なし')
    await instruct.restore()
  }
})

test('K-12・K-13・HZ-570・HZ-571・HZ-575・FS-7（指示・説明・対応済みの後だけ）：医師が確認の続きで2手で指示し、出ていた指示を2手で説明したと記録する。看護師が電話番号を見て対応済みにすると、一覧から消え、結果の画面に「対応済み」が出る。同じ読みの P2 には何も付かない', async ({ page }) => {
  // P1 の報告：新しい方（未確認。ここで確認して指示する）と、古い方（「受診時に説明」が出ている）。P2 は同じ読みの別の患者で、未確認の報告が1つ
  const { source, p1, p2, labs1 } = await prepare(page, { p1: [1, 9], p2: [1] })
  await page.setViewportSize(SIZES[0])
  await loginByScreen(page, 'dev-doctor')
  const explainId = await reviewAndInstruct(page, labs1[1]!, p1, 'explain_at_visit', `${source} 数値の説明`)
  const bodyFocused = () => page.evaluate(() => document.activeElement === null || document.activeElement === document.body)

  await openExam(page, p1)
  await expect(labTab(page)).toHaveText(/未確認 1・受診時に説明 1/)
  await openLabTab(page, p1)
  const fresh= page.getByRole('article', { name: `検査結果 採取 ${slash(labs1[0]!.collectedOn)}` })
  await fresh.getByRole('button', { name: '確認済みにする' }).click()
  const first = page.getByRole('dialog')
  await expect(first).toContainText(p1.number)
  await first.getByRole('button', { name: '確認済みにする', exact: true }).click()
  const next = page.getByRole('dialog', { name: '検査結果を確認済みにしました' })
  await expect(next.getByRole('heading', { name: '検査結果を確認済みにしました' })).toBeFocused()
  await expect(next).toContainText(p1.number)
  await expect(next).not.toContainText(p2.number)

  const meter = caseMeter(page)
  await meter.scene('K-12 確認済みにして、続けて指示する', '医師')
  const kind = next.getByRole('combobox', { name: /対応の種類/ })
  await meter.click(kind) // 種類を選ぶ（選び肢を開く操作と選ぶ操作を合わせて1手。13.10）
  await kind.selectOption({ label: '電話で連絡' })
  await next.getByRole('textbox', { name: /メモ/ }).fill(`${source} 予約の前倒し`) // メモは入力（数えない）
  await meter.click(next.getByRole('button', { name: '指示する', exact: true }))
  await meter.ready(fresh.getByText(new RegExp(`${source} 予約の前倒し`)).last())
  await expect(next).toHaveCount(0)
  await expect(fresh).toContainText(/電話で連絡.*対応待ち/)
  expect(await bodyFocused(), 'FS-7：指示の後のフォーカスがページの外（body）に落ちた').toBe(false)

  // K-13：出ていた指示のある、古い報告を開く（検査結果の面を開いた状態から数える）
  await page.getByRole('list', { name: '報告の並び' }).getByRole('button', { name: new RegExp(slash(labs1[1]!.collectedOn)) }).click()
  const older = page.getByRole('article', { name: `検査結果 採取 ${slash(labs1[1]!.collectedOn)}` })
  await expect(older).toContainText(`${source} 数値の説明`)
  await meter.scene('K-13 出ていた指示を説明して閉じる', '医師')
  await meter.click(older.getByRole('button', { name: '受診時に説明したと記録する' }))
  const explain = page.getByRole('dialog', { name: '受診時に説明したと記録する' })
  await expect(explain).toContainText(p1.number)
  await expect(explain).toContainText('内科')
  await meter.click(explain.getByRole('button', { name: '説明したと記録する', exact: true }))
  await meter.ready(page.getByText(/説明したと記録しました（\d\d:\d\d）/).first())
  await expect(older).toContainText(/受診時に説明.*対応済み/)
  await expect(labTab(page)).not.toHaveText(/受診時に説明/)
  expect(await bodyFocused(), 'FS-7：説明したと記録した後のフォーカスがページの外（body）に落ちた').toBe(false)

  const counts = await meter.finish()
  for (const c of counts) {
    console.log(`${c.id}：操作 ${c.operations}・画面の移り変わり ${c.screenChanges}・待ち ${c.waitsMs.join('・')}ms`)
    expect(c.operations, `${c.id} の操作の数（目標2）`).toBeLessThanOrEqual(2)
    expect(c.screenChanges, `${c.id} の画面の移り変わり（目標0）`).toBe(0)
  }

  // サーバーに残ったもの：P1 の2つの指示だけ。同じ読みの P2 には何も付かない
  expect(await stateOf(page, p1, explainId)).toBe('completed')
  const mine = ((await apiOk(page, 'GET', `/api/patients/${p1.patientId}/lab-followups`)).reports as { reportId: string; followUps: { followUpId: string; code: string; state: string }[] }[]).flatMap((r) => r.followUps.map((f) => ({ ...f, reportId: r.reportId })))
  const phone = mine.find((f) => f.code === 'phone')!
  expect(mine).toHaveLength(2)
  expect([phone.reportId, phone.state]).toEqual([labs1[0]!.reportId, 'pending'])
  expect((await apiOk(page, 'GET', `/api/patients/${p2.patientId}/lab-followups`)).reports).toEqual([])
  await logout(page)

  // 看護師：一覧 → 患者を開く → 電話番号 → 対応済みにする
  await loginByScreen(page, 'dev-nurse')
  await openFromList(page, p1)
  await expect(main(page)).toContainText(p1.phone)
  await main(page).getByRole('button', { name: '対応済みにする' }).click()
  const complete = page.getByRole('dialog', { name: '対応済みにする' })
  await expect(complete).toContainText(p1.number)
  await complete.getByRole('combobox', { name: /伝えた方法/ }).selectOption('phone')
  await complete.getByRole('button', { name: '対応済みにする', exact: true }).click()
  await expect(page.getByText(/対応済みにしました（\d\d:\d\d）/).first()).toBeVisible()
  await expect(page.getByRole('button', { name: '対応待ちの一覧に戻る' }).and(page.locator(':focus'))).toHaveCount(1)
  expect(await stateOf(page, p1, phone.followUpId)).toBe('completed')
  await main(page).getByRole('button', { name: 'この報告の結果を開く' }).click()
  const seen = page.getByRole('article', { name: `検査結果 採取 ${slash(labs1[0]!.collectedOn)}` })
  await expect(seen).toContainText(/電話で連絡.*対応済み/)
  await expect(seen.getByRole('button', { name: '対応を指示する' })).toHaveCount(0) // 指示は医師だけ
  await nav(page).getByRole('button', { name: /^対応待ち/ }).click()
  await expect(page.getByRole('heading', { name: '対応待ち', level: 1 })).toBeVisible()
  await expect(main(page).getByText(/\d\d:\d\d 時点の内容/)).toBeVisible()
  await expect(page.getByRole('row').filter({ hasText: p1.number })).toHaveCount(0)
})
