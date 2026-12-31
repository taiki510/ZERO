// #1507（リスクA）実装前の受入テスト：処方を作る・写す操作の応答が失われても、下書きが2件にならない（REQ-403・REQ-404-3、HZ-104）。
// 実装より先に、実装者とは別に qa が書いた。本物のサーバー（同じ requestId の扱い）と画面を通して確かめる。失敗の種類ごとの細部は web/src/prescriptions/createUnknown.acceptance.test.tsx。
// 見せ方の正本は #821 の画面の設計のコメント（6節の表）。架空の患者だけを使う。
// 動かし方：scripts/dev-app.sh up の後に scripts/dev-app.sh e2e prescription-create-unknown
import type { Page, Route } from '@playwright/test'
import { expect, test } from './support/test.ts'
import { loginByScreen } from './support/devApp.ts'
import { apiOk, openExam, prepareVisit, sameDay, startExamination, uniqueKana, type Visit } from './support/nutrition.ts'
import { lines, logout, prescribe } from './support/prescriptionSlips.ts'

test.use({ viewport: { width: 1366, height: 768 } })

const UNKNOWN = /処方を作れたか確かめられませんでした。/
const BIRTH = '1960-01-02'
const pane = (page: Page) => page.getByRole('tabpanel', { name: /^処方/ })
const copyButtons = (page: Page) => pane(page).getByRole('button', { name: 'この処方を写す' })
const newButton = (page: Page) => pane(page).getByRole('button', { name: '新しい処方を書く' })
/** 面に開いている下書きのカード。 */
const openDrafts = (page: Page) => pane(page).getByRole('button', { name: '内容を確かめて確定する' })

type Draft = { prescriptionId: string; copiedFrom: null | { versionId: string } }
/** サーバーにある、この受付の自分の下書きの、写した元の版。 */
const draftSources = async (page: Page, v: Visit) =>
  ((await apiOk(page, 'GET', `/api/encounters/${v.encounterId}/prescriptions`)) as { myDrafts: Draft[] }).myDrafts.map((d) => d.copiedFrom?.versionId ?? null)

type Sent = { requestId: string; patientId: string; copyFromVersionId?: string }
/** 最初の作成の要求だけ、答えを first で差し替える。送られた本文を順に覚える。 */
async function onFirstCreate(page: Page, v: Visit, first: (route: Route) => Promise<void>): Promise<Sent[]> {
  const sent: Sent[] = []
  await page.route(`**/api/encounters/${v.encounterId}/prescriptions`, async (route) => {
    if (route.request().method() !== 'POST') return route.fallback()
    sent.push(route.request().postDataJSON() as Sent)
    return sent.length === 1 ? first(route) : route.fallback()
  })
  return sent
}

/** 確定した処方が2件（薬が違う）ある診察中の受付を医師で開き、写す元の一覧を出す。 */
async function prepare(page: Page): Promise<Visit> {
  await page.goto('/')
  await sameDay(page, 180000)
  await loginByScreen(page, 'dev-clerk')
  const v = await prepareVisit(page, '試験 花子', BIRTH, uniqueKana())
  await logout(page)
  await loginByScreen(page, 'dev-doctor')
  await startExamination(page, v)
  for (const l of await lines(page, '1', 2)) await prescribe(page, { ...v, birthDate: BIRTH }, 1, { dispensing: 'outside', lines: [{ ...l, lineNo: 1 }] })
  await openExam(page, v)
  await pane(page).getByRole('button', { name: '前回の処方を写す' }).click()
  await expect(copyButtons(page)).toHaveCount(2)
  await expect(openDrafts(page)).toHaveCount(0)
  return v
}

for (const [name, answer] of [
  ['応答が届かない', (route) => route.abort('connectionreset')],
  ['500 が返る', (route) => route.fulfill({ status: 500, contentType: 'application/problem+json', body: JSON.stringify({ title: 'x', status: 500 }) })],
] as [string, (route: Route) => Promise<void>][])
  test(`REQ-403・REQ-404-3・HZ-104 #1507：処方を写した。サーバーでは作られたのに${name}とき、もう一度押さなくても、できている下書きが1件だけ開く。「作れませんでした」と出ない`, async ({ page }) => {
    const v = await prepare(page)
    const sent = await onFirstCreate(page, v, async (route) => {
      await route.fetch() // サーバーでは作られる
      await answer(route)
    })
    await copyButtons(page).first().click()
    await expect(openDrafts(page)).toHaveCount(1)
    await expect(pane(page).getByText(/写し（元：/).first()).toBeVisible()
    await expect(pane(page).getByText('処方を作れませんでした')).toHaveCount(0)
    await expect(newButton(page)).toBeEnabled() // 分かった後は、次の処方を書ける
    expect(await draftSources(page, v)).toEqual([sent[0].copyFromVersionId])
  })

test('REQ-403・REQ-404-3・HZ-104 #1507：処方を写したが応答が届かず、読み直しても下書きがない。知らせが見え、別の行の［この処方を写す］と［新しい処方を書く］は押せない。その後で最初の要求がサーバーに届いても、同じ行をもう一度押したときの下書きは1件だけ', async ({ page }) => {
  const v = await prepare(page)
  const sent = await onFirstCreate(page, v, (route) => route.abort('connectionreset'))
  await copyButtons(page).first().click()
  await expect(pane(page).getByText(UNKNOWN).first()).toBeInViewport()
  await expect(pane(page).getByText('処方を作れませんでした')).toHaveCount(0)
  await expect(copyButtons(page).nth(1)).toBeDisabled()
  await expect(newButton(page)).toBeDisabled()
  expect(await draftSources(page, v)).toEqual([])

  // 遅れて、最初の要求がそのままサーバーに届いた
  await apiOk(page, 'POST', `/api/encounters/${v.encounterId}/prescriptions`, sent[0])
  await copyButtons(page).first().click()
  await expect(openDrafts(page)).toHaveCount(1)
  await expect(newButton(page)).toBeEnabled()
  expect(sent).toHaveLength(2)
  expect(sent[1]).toEqual(sent[0])
  expect(await draftSources(page, v)).toEqual([sent[0].copyFromVersionId])
})
