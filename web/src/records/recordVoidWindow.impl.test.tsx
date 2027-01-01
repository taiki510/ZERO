// #821 の (3) の実装の試験（開発担当）：記録の取消の窓で、戻せないことと、この受付に残るものの1行が、送る区画の外にあること（PR #1593 の臨床安全の必須 M3、動作確認の必須 M2。record-corrections.md 16.5）。
// 実際に見えるかは jsdom では測れないので、通し試験 web/e2e/exam-windows-low.e2e.ts が受け持つ。架空の患者・職員・薬だけを使う。
import { cleanup, configure, screen, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { draft, line, listJson, p1, rx, visit, world } from '../prescriptions/correctionKit.test'
import { button, card, doctor, open, press, recOf, reply, serve, soapOf, text, verOf, type Json } from './recordPanesKit.test'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

type Kind = 'prescriptions' | 'lab-orders' | 'nutrition-requests'
const own = { encounterId: 'e-1', patientId: 'p-1' }
const savedAt = '2026-12-12T01:10:00Z'
/** 確定した処方1件と処方の下書き1件・検査の指示1件・栄養指導の依頼1件が残る受付の、3つの一覧。 */
function remaining(): Record<Kind, Json> {
  const w = world({
    visits: [visit(p1, { encounterId: 'e-1', serviceDate: '2026-12-12' })],
    rxs: [rx(p1, 'rx-done', { encounterId: 'e-1' }), rx(p1, 'rx-1', { encounterId: 'e-1', versions: [], attempts: 1, draft: draft(1, { revision: 1, lines: [line(1, 'ZX0020', '架空脂質薬Z錠 10')] }) })],
  })
  const item = { itemNo: 1, releaseId: 'lab-1', code: 'ZL0002', name: '架空の検査B', source: 'ZERO架空マスタ', version: '2026.12.1', specimen: 'blood', availability: 'ok' }
  return {
    prescriptions: listJson(w, 'e-1') as Json,
    'lab-orders': { ...own, cancelled: [], otherDrafts: [], due: [], myDrafts: [], finalized: [{ labOrderId: 'lab-0', versionId: 'lab-0-v1', author: doctor, finalizedAt: savedAt, progress: 'Ordered', authoredByMe: true, timing: 'same_day', scheduledOn: null, destination: 'outside', items: [item] }] },
    'nutrition-requests': {
      ...own, serverNow: '2026-12-12T01:42:00Z', cancelled: [], otherDrafts: [], earlierOpen: [], earlierOpenTruncated: false, myDrafts: [],
      finalized: [{ nutritionRequestId: 'N0', versionId: 'N0-v1', requestedBy: doctor, finalizedAt: savedAt, purpose: '架空の目的', requestedGuidance: '', cautions: '', acceptance: null, authoredByMe: true, records: { openDraftCount: 0, finalized: [] } }],
    },
  }
}
const none: Record<Kind, Json> = {
  prescriptions: listJson(world({ visits: [visit(p1, { encounterId: 'e-1', serviceDate: '2026-12-12' })], rxs: [] }), 'e-1') as Json,
  'lab-orders': { ...own, cancelled: [], otherDrafts: [], due: [], myDrafts: [], finalized: [] },
  'nutrition-requests': { ...own, serverNow: '2026-12-12T01:42:00Z', cancelled: [], otherDrafts: [], earlierOpen: [], earlierOpenTruncated: false, myDrafts: [], finalized: [] },
}

/** 確定した記録が1件の受付で、［取消にする］を押す。lists にない一覧は読めない。窓の、送る区画の外の文と中の文を返す。 */
async function openVoid(lists: Partial<Record<Kind, Json>>): Promise<{ outside: string; inside: string }> {
  const server = serve({ status: 'in_examination', records: [recOf('r-1', { versions: [verOf('r-1', 1, soapOf('一'))] })] })
  const base = globalThis.fetch
  vi.stubGlobal('fetch', async (input: RequestInfo | URL, init?: RequestInit) => {
    const kind = /^\/api\/encounters\/e-1\/(prescriptions|lab-orders|nutrition-requests)$/.exec(new URL(String(input), 'http://localhost').pathname)?.[1] as Kind | undefined
    if (kind === undefined || (init?.method ?? 'GET') !== 'GET') return base(input, init)
    return lists[kind] === undefined ? reply({ status: 500 }, 500) : reply(lists[kind])
  })
  await open(server, 'e-1', { canPrescribe: true, permissions: ['order.nutrition_request.confirm.view'] })
  await press(button('取消にする', card('r-1')))
  const d = await screen.findByRole('dialog', { name: '記録を取消にする' })
  const inside = text(within(d).getByRole('region', { name: '取消する記録の内容' }))
  return { outside: text(d).replace(inside, '｜'), inside }
}

describe('#821 (3)・HZ-118・HZ-503・HZ-508 記録の取消の窓：戻せないことと、残るものの1行は、送る区画の外にある', () => {
  it('処方（下書きを含む）・検査の指示・栄養指導の依頼が残る：件数が区画の外に出て、どうすればよいかの詳しい文は区画の中に残る', async () => {
    const { outside, inside } = await openVoid(remaining())
    expect(outside).toContain('取消は元に戻せません。処方2件・検査の指示1件・依頼1件は、取消されずに残ります。取消は、正しい患者への書き直しではありません。')
    expect(outside).not.toContain('確かめられませんでした')
    for (const t of ['この受付の処方（確定1件・下書き1件）', 'この受付の検査の指示（確定1件）', '検査の面で［取消にする］を使ってください', 'この受付の栄養指導の依頼（確定1件）', '依頼の面で［取消にする］を使ってください', '別の日の受付には書き直せません']) expect(inside, t).toContain(t)
  })

  it('検査の指示だけを読めない：残るものの件数と、検査の指示を確かめられなかったことの両方が区画の外に出る', async () => {
    const { prescriptions, 'nutrition-requests': nutrition } = remaining()
    const { outside } = await openVoid({ prescriptions, 'nutrition-requests': nutrition })
    expect(outside).toContain('取消は元に戻せません。処方2件・依頼1件は、取消されずに残ります。検査の指示が残っているかは、確かめられませんでした。')
  })

  it('3つとも読めない：「残らない」と読ませず、3つの名前で確かめられなかったと区画の外に出す', async () => {
    const { outside } = await openVoid({})
    expect(outside).toContain('取消は元に戻せません。処方・検査の指示・依頼が残っているかは、確かめられませんでした。')
    expect(outside).not.toContain('取消されずに残ります')
  })

  it('どれも0件と読めた：残るものの文も、確かめられなかった文も出さない。戻せないことは出る', async () => {
    const { outside } = await openVoid(none)
    expect(outside).toContain('取消は元に戻せません。取消は、正しい患者への書き直しではありません。')
  })
})
