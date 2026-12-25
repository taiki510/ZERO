// 処方箋の画面の通し試験（prescription-slips.e2e.ts と prescription-slips-remaining.e2e.ts）の部品。架空の患者だけを使う。
import type { Locator, Page, Route } from '@playwright/test'
import { expect } from './test.ts'

const letters = 'アイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワ'

export function uniqueKana(): string {
  let given = ''
  for (let i = 0; i < 6; i++) given += letters[Math.floor(Math.random() * letters.length)]
  return `カクウ ${given}`
}

export type Json = Record<string, unknown>

export async function apiOk(page: Page, method: string, path: string, body?: unknown): Promise<Json> {
  const token = (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? ''
  const response = await page.request.fetch(path, {
    method,
    headers: { 'X-XSRF-TOKEN': token, 'Content-Type': 'application/json' },
    data: body === undefined ? undefined : JSON.stringify(body),
  })
  const text = await response.text()
  expect(response.status(), `${method} ${path} ${text}`).toBeLessThan(400)
  return (text === '' ? {} : JSON.parse(text)) as Json
}

export async function logout(page: Page): Promise<void> {
  await page.getByRole('banner').getByRole('button', { name: 'ログアウト' }).click()
  await expect(page.getByRole('form', { name: 'ログイン' })).toBeVisible()
}

export const nav = (page: Page) => page.getByRole('navigation', { name: '業務の行き先' })

/** name は保存されている形（語の間は全角の空白1つ。patients.md 4.3）で、紙の生の文字とそのまま照らせる。 */
export type Visit = { name: string; number: string; birthDate: string; patientId: string; encounterId: string }

/**
 * 準備（API。医事職員で）：架空の患者と、担当医 dev-doctor の受付を作る。insurance が 'none' なら「保険なし」を選ぶ
 * （選んでいない受付の処方は刷れない。3.9）。'later' なら呼ぶ側が選ぶ。
 */
export async function prepareVisit(page: Page, kana: string, birthDate: string, name: string, distinctFrom: string[] = [], insurance: 'none' | 'later' = 'none'): Promise<Visit> {
  const options = (await apiOk(page, 'GET', '/api/reception/options')) as { departments: { id: string; name: string }[]; physicians: { staffId: string; displayName: string }[] }
  const patient = await apiOk(page, 'POST', '/api/patients', {
    requestId: crypto.randomUUID(), name, nameKana: kana, birthDate, sex: 'male', postalCode: null, address: null, phone: null,
    ...(distinctFrom.length === 0 ? {} : { duplicateDecision: { kind: 'register_as_distinct', candidatePatientIds: distinctFrom } }),
  })
  // 登録に送った氏名の形のまま照らすと、紙に「現れない」の確かめが必ず通る空振りになるので、保存された形をサーバーから読む
  const found = (await apiOk(page, 'POST', '/api/patients/search', { patientNumber: String(patient.patientNumber) })).results as { patientId: string; name: string }[]
  expect(found.map((r) => [r.patientId, r.name])).toEqual([[patient.patientId, name.replace(' ', '　')]])
  const physician = options.physicians.find((p) => p.displayName === '架空 医師')
  const department = options.departments.find((d) => d.name === '内科')
  if (physician === undefined || department === undefined) throw new Error('受付の選択肢に、担当医 dev-doctor か内科がない')
  const encounter = await apiOk(page, 'POST', '/api/encounters', {
    requestId: crypto.randomUUID(), patientId: patient.patientId, departmentId: department.id, attendingPhysician: physician.staffId, visitKind: 'first', identityLinkAcknowledged: false,
  })
  const visit = { name: found[0].name, number: String(patient.patientNumber).padStart(7, '0'), birthDate, patientId: String(patient.patientId), encounterId: String(encounter.encounterId) }
  if (insurance === 'none') await selectInsuranceByApi(page, visit, null, null, [])
  return visit
}

/** 受付で使う保険を選ぶ（版の ID の組）。expected は今の選択の ID（はじめは null）。返り値は新しい選択の ID。 */
export async function selectInsuranceByApi(page: Page, visit: Visit, expected: string | null, medical: string | null, publicExpenses: string[]): Promise<string> {
  const r = await apiOk(page, 'POST', `/api/encounters/${visit.encounterId}/insurance-selections`, {
    requestId: crypto.randomUUID(), patientId: visit.patientId, expectedSelectionId: expected, medical, publicExpenses,
  })
  return String(r.selectionId)
}

const masterDrugs = async (page: Page) =>
  (await apiOk(page, 'GET', '/api/order-masters/drugs?q=ZX&limit=50')).items as { code: string; releaseId: string; units: { code: string }[] }[]
const masterUsages = async (page: Page) =>
  (await apiOk(page, 'GET', '/api/order-masters/usages')).items as { code: string; releaseId: string; timesPerDay: number | null; durationKind: string }[]

/** 架空のマスタの薬と用法を、本文の行の形（drugReleaseId・drugCode、usageReleaseId・usageCode）で引く口。 */
export async function masters(page: Page): Promise<{ drug: (code: string) => Json; usage: (code: string) => Json }> {
  const [drugs, usages] = [await masterDrugs(page), await masterUsages(page)]
  return {
    drug: (code) => {
      const found = drugs.find((d) => d.code === code)
      if (found === undefined) throw new Error(`架空のマスタに薬 ${code} がない`)
      return { drugReleaseId: found.releaseId, drugCode: found.code }
    },
    usage: (code) => {
      const found = usages.find((u) => u.code === code)
      if (found === undefined) throw new Error(`架空のマスタに用法 ${code} がない`)
      return { usageReleaseId: found.releaseId, usageCode: found.code }
    },
  }
}

/** 準備（API。医師で）：架空のマスタの錠の薬を count 行、1回 amount 錠・1日3回・28日分で入れる本文の行。 */
export async function lines(page: Page, amount: string, count: number): Promise<Json[]> {
  const drugs = (await masterDrugs(page)).filter((d) => d.units.some((u) => u.code === 'tablet'))
  const usage = (await masterUsages(page)).find((u) => u.durationKind === 'days' && u.timesPerDay === 3)
  if (drugs.length === 0 || usage === undefined) throw new Error('架空のマスタに、錠の薬か1日3回の用法がない')
  return Array.from({ length: count }, (_, i) => ({
    lineNo: i + 1,
    drugReleaseId: drugs[i % drugs.length].releaseId,
    drugCode: drugs[i % drugs.length].code,
    dose: { mode: 'uniform', amount, unit: 'tablet', per: 'once', substance: 'product' },
    usageReleaseId: usage.releaseId,
    usageCode: usage.code,
    duration: { kind: 'days', value: '28' },
    note: '',
  }))
}

export type Rx = { prescriptionId: string; versionId: string }

/** 応答にある版の番号は、そのまま返して送る（版の指定の細部に頼らない）。 */
const versionOf = (body: Json): Json =>
  Object.fromEntries(['versionNumber', 'attemptNumber'].filter((k) => body[k] !== undefined).map((k) => [k, body[k]]))

export async function saveAndFinalize(page: Page, visit: Visit, prescriptionId: string, started: Json, body: Json): Promise<Rx> {
  const ids = { patientId: visit.patientId, encounterId: visit.encounterId }
  const saved = await apiOk(page, 'PUT', `/api/prescriptions/${prescriptionId}/draft`, { ...ids, ...versionOf(started), expectedRevision: started.revision, dispensing: 'outside', ...body })
  const finalized = await apiOk(page, 'POST', `/api/prescriptions/${prescriptionId}/finalize`, { ...ids, ...versionOf({ ...started, ...saved }), requestId: crypto.randomUUID(), expectedRevision: saved.revision, acknowledgedNoteLines: [] })
  return { prescriptionId, versionId: String(finalized.versionId) }
}

/** 準備（API。医師で）：処方を作って確定する。body を省くと、院外の錠の薬 count 行。 */
export async function prescribe(page: Page, visit: Visit, count = 1, body?: Json): Promise<Rx> {
  const created = await apiOk(page, 'POST', `/api/encounters/${visit.encounterId}/prescriptions`, { requestId: crypto.randomUUID(), patientId: visit.patientId })
  return saveAndFinalize(page, visit, String(created.prescriptionId), created, body ?? { lines: await lines(page, '1', count) })
}

export async function startCorrection(page: Page, visit: Visit, rx: Rx): Promise<Json> {
  return apiOk(page, 'POST', `/api/prescriptions/${rx.prescriptionId}/corrections`, { requestId: crypto.randomUUID(), patientId: visit.patientId, encounterId: visit.encounterId, baseVersionId: rx.versionId })
}

/** 準備（API。医師で）：処方を訂正して次の版を確定する（body を省くと、院外の錠の薬1行を1回2錠）。 */
export async function correct(page: Page, visit: Visit, rx: Rx, body: Json = {}): Promise<Rx> {
  const started = await startCorrection(page, visit, rx)
  return saveAndFinalize(page, visit, rx.prescriptionId, started, { lines: await lines(page, '2', 1), correctionReason: '架空の理由：1回量の入力の誤り', ...body })
}

export type Paper = { issueNumber: number; slipLabel: string; status: string; slipId: string }

export async function papers(page: Page, visit: Visit): Promise<Paper[]> {
  const body = await apiOk(page, 'GET', `/api/encounters/${visit.encounterId}/prescription-slips`)
  expect(body).toMatchObject({ patientId: visit.patientId, encounterId: visit.encounterId })
  return (body.prescriptions as { slips: Paper[] }[]).flatMap((p) => p.slips)
}

/** window.print を差し替え、開いた時点の印刷用の要素の中身を覚える。 */
export async function recordPrints(page: Page): Promise<void> {
  await page.addInitScript(() => {
    const target = window as unknown as { printed: string[] }
    target.printed = []
    window.print = () => {
      target.printed.push(document.querySelector('#slip-print')?.textContent ?? '')
    }
  })
}

export const printed = (page: Page) => page.evaluate(() => (window as unknown as { printed: string[] }).printed)
export const printArea = (page: Page) => page.evaluate(() => document.querySelector('#slip-print')?.textContent ?? '')
export const afterPrint = (page: Page) => page.evaluate(() => window.dispatchEvent(new Event('afterprint')))

/** 処方箋の画面（PS）が開いて読み終わった。 */
export async function expectSlipsScreen(page: Page, visit: Visit): Promise<void> {
  await expect(page.getByRole('heading', { name: '処方箋', exact: true })).toBeVisible()
  await expect(page.getByRole('banner')).toContainText(visit.number)
  await expect(page.getByText(/刷れない理由/).first()).toBeVisible()
}

/** 受付一覧の行の帯の［処方箋を印刷する］から、その受付の処方箋の画面を開く（17.1 の入口1）。 */
export async function openSlips(page: Page, visit: Visit): Promise<void> {
  await nav(page).getByRole('button', { name: '受付一覧' }).click()
  // 受付一覧を開いたままだと、項目を押しても読み直さない。作った直後の受付は、自動の読み直し（15秒）を待たずにここで読み直す
  await page.getByRole('button', { name: '一覧を読み直す' }).click()
  const row =page.getByRole('row').filter({ hasText: visit.number })
  await expect(row).toHaveCount(1)
  await row.click()
  const open = page.getByRole('region', { name: '選んだ行の操作' }).getByRole('button', { name: '処方箋を印刷する' })
  await expect(open).toBeVisible() // ないときに、試験の持ち時間いっぱいまで待たせない
  await open.click()
  await expectSlipsScreen(page, visit)
}

export async function openPrintDialog(page: Page, button = '内容を確かめて印刷する', title: string | RegExp = '処方箋を印刷する'): Promise<Locator> {
  await page.getByRole('button', { name: button }).click()
  const dialog = page.getByRole('dialog', { name: title })
  await expect(dialog.getByText(/交付年月日/).first()).toBeVisible()
  return dialog
}

/** PS から刷り、印刷の後の窓を［後で渡す］で閉じる。reason を渡すと再発行。 */
export async function printFromScreen(page: Page, visit: Visit, button: string, title: string | RegExp, action: string, reason?: RegExp): Promise<void> {
  const before = (await papers(page, visit)).length
  const prints = (await printed(page)).length
  const dialog = await openPrintDialog(page, button, title)
  if (reason !== undefined) await dialog.getByRole('radio', { name: reason }).check()
  await dialog.getByRole('button', { name: action }).click()
  await expect.poll(async () => (await papers(page, visit)).length).toBe(before + 1)
  await expect.poll(async () => (await printed(page)).length).toBe(prints + 1)
  await afterPrint(page)
  await page.getByRole('dialog', { name: '処方箋を印刷しました' }).getByRole('button', { name: /後で渡す/ }).click()
  await expect.poll(() => printArea(page)).toBe('')
}

/** 発行の要求をサーバーまで届け、その応答を、試験が放すまで画面に渡さない。firstUnknown なら、最初の1回はサーバーに届けたうえで 503 を返す。 */
export async function holdIssue(page: Page, firstUnknown = false): Promise<{ held: () => number; release: () => Promise<void> }> {
  const waiting: (() => Promise<void>)[] = []
  let unknown = firstUnknown
  const handler = async (route: Route) => {
    if (route.request().method() !== 'POST') return route.fallback()
    const response = await route.fetch()
    expect(response.status(), await response.text()).toBeLessThan(400)
    if (unknown) {
      unknown = false
      return route.fulfill(unknownOutcome)
    }
    await new Promise<void>((resolve) => {
      waiting.push(async () => {
        // 画面が要求を取り消していたら（正しい作り方の1つ）渡せないので、そのまま進む
        await route.fulfill({ response }).catch(() => undefined)
        resolve()
      })
    })
  }
  await page.route(issuePath, handler)
  return {
    held: () => waiting.length,
    release: async () => {
      for (const give of waiting.splice(0)) await give()
      await page.unroute(issuePath, handler)
    },
  }
}

export const issuePath = /\/api\/prescriptions\/[^/]+\/slips$/
export const unknownOutcome = { status: 503, contentType: 'application/problem+json', body: JSON.stringify({ type: 'urn:zero:problem:commit-outcome-unknown', title: 'x', status: 503 }) }

export type Measured = {
  /** 紙の余白（6mm）の内側の下端・右端から、はみ出した長さ（mm）。0 以下なら中。 */
  parts: { name: string; inArea: boolean; text: string; height: number; belowSheet: number; belowArea: number }[]
  wideTexts: string[]
  areaHeight: number
  areaOverflow: number
  sheetOverflow: number
}

/** 刷る形の紙を1枚ずつ測る。要素の下端・右端が、紙の余白の内側・処方の欄の枠の内側にあるか（ページ数だけでは、切れても気づけない）。 */
export async function measureSheets(page: Page): Promise<Measured[]> {
  return page.locator('#slip-print').evaluate((root) =>
    Array.from(root.querySelectorAll<HTMLElement>('[data-slip-sheet]')).map((sheet) => {
      const paper = sheet.getBoundingClientRect()
      const mm = paper.width / 148
      const area = sheet.querySelector<HTMLElement>('[data-slip-area]')!
      const areaBox = area.getBoundingClientRect()
      const areaBottom = areaBox.top + area.clientTop + area.clientHeight
      const wideTexts: string[] = []
      const walker = document.createTreeWalker(sheet, NodeFilter.SHOW_TEXT)
      for (let n = walker.nextNode(); n !== null; n = walker.nextNode()) {
        if ((n.textContent ?? '').trim() === '') continue
        const frame = (n.parentElement!.closest('td, th, [data-slip-area]') ?? sheet).getBoundingClientRect()
        const range = document.createRange()
        range.selectNodeContents(n)
        for (const r of Array.from(range.getClientRects())) if (r.right > Math.min(frame.right, paper.right - 6 * mm) + 0.5 || r.left < frame.left - 0.5) wideTexts.push(n.textContent ?? '')
      }
      return {
        parts: Array.from(sheet.querySelectorAll<HTMLElement>('[data-slip-part]')).map((el) => {
          const r = el.getBoundingClientRect()
          return {
            name: el.dataset.slipPart ?? '', inArea: area.contains(el), text: el.textContent ?? '', height: r.height / mm,
            belowSheet: (r.bottom - (paper.bottom - 6 * mm)) / mm, belowArea: (r.bottom - areaBottom) / mm,
          }
        }),
        wideTexts,
        areaHeight: areaBox.height / mm,
        areaOverflow: (area.scrollHeight - area.clientHeight) / mm,
        sheetOverflow: (sheet.scrollHeight - sheet.clientHeight) / mm,
      }
    }),
  )
}
