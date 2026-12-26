// #531（予診の訂正・取消の窓）の通し試験（実装者）：409 の後の2度押しの2回目で、見ていない版への訂正・取消が送られない（HZ-104。docs/specs/preinterview.md 15.6・15.13 の V-PI-12）。
// 本物のサーバーとブラウザで、押す点を固定して確かめる。聞き取りを長くして窓の高さを上限にし、知らせが出てもボタンが動かない形で見る
// （短い予診では、知らせの分だけボタンが下がって2回目が外れ、守りがなくても通る）。間が長い2回目（1回目の押しとして届くもの）は、画面の試験（preinterviewEditing.test.tsx）で見る。
// 架空の患者だけを使う。動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e preinterview-double-press
import type { Page, Request } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { apiOk, button, expectText, nav, own, prepareVisit, rowOf, sameDay, staffPage, uniqueKana, type Json, type Visit } from './support/nutrition.ts'

const newId = () => crypto.randomUUID()
const interview = '架空の長い聞き取り。'.repeat(150)
type Values = { pulse_rate: number; body_weight: number }
type Row = { preinterviewId: string; versionNumber: number; measuredAt: string; measurements: { standardKind: string | null; value: string }[]; voiding: { reason: string } | null }

async function measurements(nurse: Page, values: Values): Promise<Json[]> {
  const items = (await apiOk(nurse, 'GET', '/api/measurement-items')).items as { itemId: string; standardKind: string | null; unit: string }[]
  return Object.entries(values).map(([kind, value]) => {
    const item = items.find((i) => i.standardKind === kind)
    expect(item, `標準の測定の項目 ${kind} がない`).toBeDefined()
    return { itemId: item!.itemId, unit: item!.unit, value, confirmOutOfRange: false }
  })
}
async function record(nurse: Page, v: Visit): Promise<string> {
  const made = await apiOk(nurse, 'POST', `/api/encounters/${v.encounterId}/preinterviews`, {
    requestId: newId(), patientId: v.patientId, measuredAt: new Date().toISOString(), interview, measurements: await measurements(nurse, { pulse_rate: 72, body_weight: 584 }),
  })
  return String(made.preinterviewId)
}
async function current(nurse: Page, v: Visit, id: string): Promise<Row> {
  const rows = (await apiOk(nurse, 'GET', `/api/encounters/${v.encounterId}/preinterviews?patientId=${v.patientId}`)).preinterviews as Row[]
  const found = rows.find((r) => r.preinterviewId === id)
  expect(found, 'サーバーにその予診がない').toBeDefined()
  return found!
}
const valueOf = (r: Row, kind: string) => r.measurements.find((m) => m.standardKind === kind)?.value
/** 別の画面で、同じ看護師が先に訂正した（脈拍 80・体重 58.4）。 */
async function correctElsewhere(nurse: Page, v: Visit, id: string): Promise<void> {
  const now = await current(nurse, v, id)
  await apiOk(nurse, 'POST', `/api/preinterviews/${id}/corrections`, {
    requestId: newId(), ...own(v), expectedVersionNumber: now.versionNumber, reason: '架空の、別の画面での訂正', measuredAt: now.measuredAt, interview, measurements: await measurements(nurse, { pulse_rate: 80, body_weight: 58.4 }),
  })
}

const kinds = {
  訂正: { open: '訂正する', title: '予診を訂正する', submit: '訂正を記録する', unknown: '訂正を記録できたか、確かめられませんでした。', done: '予診を訂正しました（' },
  取消: { open: '取消にする', title: '予診を取消にする', submit: '取消にする', unknown: '取消にできたか、確かめられませんでした。', done: '予診を取消しました（' },
} as const

type Sent = { status: number | null; version: unknown }

/** 409 の後の2度押しと、間を置いた押し。way は、409 が返る送信（最初の送信か、「結果が分からない」後の送り直しか）。 */
async function doublePress(clerk: Page, nurse: Page, kind: keyof typeof kinds, way: '最初の送信' | '送り直し'): Promise<void> {
  const k = kinds[kind]
  const v = await prepareVisit(clerk, '架空 春子', '1958-03-14', uniqueKana())
  const id = await record(nurse, v)
  const sent: Sent[] = []
  const add = async (r: Request) => {
    if (r.method() === 'POST' && new URL(r.url()).pathname.startsWith(`/api/preinterviews/${id}/`)) sent.push({ status: (await r.response())?.status() ?? null, version: (r.postDataJSON() as Json).expectedVersionNumber })
  }
  nurse.on('requestfinished', (r) => void add(r))
  nurse.on('requestfailed', (r) => void add(r))
  await button(nav(nurse), '受付一覧').click()
  await rowOf(nurse, v).click()
  await button(nurse.getByRole('region', { name: '選んだ行の操作' }), '予診を開く').click()
  await button(nurse.locator(`[data-preinterview-id="${id}"]`), k.open).click()
  const dialog = nurse.getByRole('dialog', { name: k.title })
  if (kind === '訂正') await dialog.getByRole('row').filter({ has: nurse.getByRole('rowheader', { name: '脈拍', exact: true }) }).getByRole('textbox').fill('73')
  const reason = dialog.getByRole('textbox', { name: /の理由（200文字まで）/ })
  await reason.fill('架空の理由')

  const expected: Sent[] = []
  let press = button(dialog, k.submit)
  if (way === '送り直し') {
    await nurse.route(/\/api\/preinterviews\/[^/]+\/(corrections|void)$/, (route) => route.abort('connectionreset'), { times: 1 })
    await press.click()
    await expect(dialog.getByText(k.unknown)).toBeVisible()
    press = button(dialog, 'もう一度送って確かめる')
    expected.push({ status: null, version: 1 })
  }
  await correctElsewhere(nurse, v, id)

  // 2度押し：1回目 → 409 と読み直しが終わって知らせが出る → 同じ点に2回目（click の detail は2）
  const box = (await press.boundingBox())!
  const [x, y] = [box.x + box.width / 2, box.y + box.height / 2]
  await nurse.mouse.click(x, y)
  expected.push({ status: 409, version: 1 })
  const notice = dialog.getByText(/今は第2版/)
  await notice.waitFor()
  const again = button(dialog, k.submit)
  await expect(again).toBeEnabled()
  expect(await again.evaluate((el, at) => el.contains(document.elementFromPoint(at.x, at.y)), { x, y }), `${way}：この試験の前提：2回目は、また押せるようになった同じ場所のボタンに当たる`).toBe(true)
  await expect(again, 'フォーカスを戻すと、Enter の続けての押しで送られる').not.toBeFocused()
  await nurse.mouse.down({ clickCount: 2 })
  await nurse.mouse.up({ clickCount: 2 })
  await nurse.waitForTimeout(1_200) // 送っていれば、この間に届く。次の押しとの間も兼ねる
  expect(sent, `${way}：2回目で送られた`).toEqual(expected)
  await expect(notice).toBeVisible()
  await expect(reason).toHaveValue('架空の理由')
  expect(await current(nurse, v, id)).toMatchObject({ versionNumber: 2, voiding: null })

  // 間を置いた1回の押しでは送れる
  await nurse.mouse.click(x, y)
  expected.push({ status: 200, version: 2 })
  await expect(dialog).toBeHidden()
  await expectText(nurse, k.done)
  await expect.poll(() => sent).toEqual(expected)
  const after = await current(nurse, v, id)
  if (kind === '訂正') expect([after.versionNumber, valueOf(after, 'pulse_rate'), valueOf(after, 'body_weight')]).toEqual([3, '73', '58.4'])
  else expect(after).toMatchObject({ versionNumber: 2, voiding: { reason: '架空の理由' } })
}

for (const kind of ['訂正', '取消'] as const)
  test(`V-PI-12・HZ-104（${kind}。最初の送信と送り直し）：別の画面で先に訂正された予診で、409 の後、同じ点に続けて届いた2回目の押しでは送られず、窓と入力と知らせが残る。間を置いて押せば、今の版に送れる`, async ({ browser, page: clock }) => {
    await sameDay(clock, 180_000)
    const clerk = await staffPage(browser, 'dev-clerk')
    const nurse = await staffPage(browser, 'dev-nurse')
    try {
      for (const way of ['最初の送信', '送り直し'] as const) await doublePress(clerk.page, nurse.page, kind, way)
    } finally {
      await nurse.close()
      await clerk.close()
    }
  })
