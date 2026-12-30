// #84 実装G1 の実装前の受入テスト（qa）。対象の職員の取り違え：職員ごとに読む履歴（…/usage/history・…/roles/history）が遅れて届いた場合。
// 設計は docs/specs/staff-administration.md 20.1（SM2 が読む口）・20.6（解除の窓の「最後の停止」）・20.13（遅れて届いた読みで対象を替えない）。
// 停止の理由（「端末をなくした」か「長い休み」か）で、解除の前に仮のパスワードと認証アプリを替えるかを決める。送り先が正しくても、別の人の理由を見せてはならない。
import { screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import {
  band, card, dialog, focusOnDone, holder, jst, mamoru, noDialog, openList, openStaff, press, select, sent, serve, settle, squeeze, staffIdOf, staffOfClinic, suspended, textOf, usagePath, writeReason,
  type Person, type Role, type Server,
} from './staffKit.test'

const name = '架空 同名'
/** 停止中の同じ氏名の2人。停止の理由・日時と、職種を付けた理由が違う。どの語も、窓の決まった文（「端末をなくした、…」など）には出てこない。 */
const first = { userId: 'ns-saki', day: '2026-12-25', time: '18:10', shown: '2026/12/25 18:10', reason: '長い休み', roleReason: '先の人に付けた理由' }
const later = { userId: 'ns-ushiro', day: '2026-12-24', time: '09:15', shown: '2026/12/24 09:15', reason: '昨夜から端末が見つからない', roleReason: '後の人に付けた理由' }
type Who = typeof first
function stopped(w: Who, roles: Role[], over: Partial<Person> = {}): Person {
  const p = suspended(w.userId, name, roles, w.reason)
  return {
    ...p, usageHistory: [{ ...p.usageHistory[0]!, changedAt: jst(w.time, w.day) }],
    roleHistory: [{ changedBy: 'mamoru', changedAt: jst('09:10', '2026-04-01'), before: [], after: roles, reason: w.roleReason, changedByPerson: mamoru, approvedBy: null, approvalKind: 'before_approval' }], ...over,
  }
}

const main = () => screen.getByRole('main')
const has = (box: HTMLElement, ...texts: string[]) => {
  for (const text of texts) expect(textOf(box)).toContain(squeeze(text))
}
/** 先に開いた人の理由・日時が、画面と窓のどこにもない。 */
const nothingOfFirst = () => {
  for (const text of [first.reason, first.shown, first.roleReason]) expect(textOf(document.body), '先に開いた人の履歴が、後の人の画面か窓に出ている').not.toContain(squeeze(text))
}

/** その人の履歴（利用・職種）の応答を、届けると決めるまで全部止める。 */
function late(server: Server, w: Who) {
  const held = holder()
  let stopping = true
  const before = server.first
  server.first = (call) => (stopping && call.method === 'GET' && call.path.startsWith(`/api/admin/staff/${staffIdOf(w.userId)}/`) && call.path.endsWith('/history') ? held.hold(call) : before(call))
  return {
    /** 止めている読みの口（usage・roles）。 */
    kinds: () => [...new Set(held.pending.map((p) => p.call.path.split('/').at(-2)!))].toSorted(),
    arrive: async () => {
      stopping = false
      expect(held.pending.length, '止めている履歴の読みがない').toBeGreaterThan(0)
      while (held.pending.length > 0) await held.deliver(server.answer)
    },
  }
}

const orders: [string, boolean][] = [['後の人の履歴が出た後', false], ['後の人の履歴がまだ届かないうち', true]]

describe('#84 遅れて届いた、前の人の履歴が、別の人の窓と画面に出ない（20.6・20.13。対象の職員の取り違え）', () => {
  it.each<[string, boolean, boolean]>([
    ['後の人の履歴が出た後に、前の人の履歴が届いても', false, false], ['後の人の履歴がまだ届かないうちに、前の人の履歴が届いても', true, false], ['前の人の窓に履歴が出ていて、後の人の履歴がまだ届かなくても', true, true],
  ])('解除の窓：窓をやめて、同じ氏名の別の人の窓を開く。%s、「最後の停止」は後の人の日時と理由だけ。送り先も後の人', async (_, waiting, shown) => {
    const server = serve([...staffOfClinic(), stopped(first, ['nurse']), stopped(later, ['nurse'])])
    await openList()
    const old = late(server, first)
    const now = waiting ? late(server, later) : null
    await select(first.userId)
    await waitFor(() => expect(textOf(band())).toContain(first.userId))
    press(band(), '停止を解除する')
    await waitFor(() => expect(old.kinds()).toContain('usage'))
    if (shown) {
      await old.arrive()
      await waitFor(async () => has(await dialog(), first.shown, first.reason))
    }
    await settle()
    const early = screen.queryByRole('dialog')
    if (early !== null) {
      press(early, 'やめる')
      await noDialog()
    }
    await select(later.userId)
    await waitFor(() => expect(textOf(band())).toContain(later.userId))
    press(band(), '停止を解除する')
    if (now === null) await waitFor(async () => has(await dialog(), later.shown, later.reason))
    else await waitFor(() => expect(now.kinds()).toContain('usage'))
    nothingOfFirst()
    if (!shown) await old.arrive()
    nothingOfFirst()
    await now?.arrive()
    await waitFor(async () => has(await dialog(), later.shown, later.reason))
    await settle()
    nothingOfFirst()
    const box = await dialog()
    has(within(box).getByRole('region', { name: '対象の職員' }), name, later.userId)
    writeReason(box, '端末が見つかった')
    press(box, '停止を解除する')
    await focusOnDone(`${name}（${later.userId}）さん`, '解除しました')
    expect(sent(server)).toEqual([['POST', usagePath(later.userId), { status: 'active', reason: '端末が見つかった', usageRevision: 1 }]])
  })

  /** 後の人の画面（SM2）の札「利用」「履歴」が、後の人の履歴だけになる。 */
  const onlyLater = async () => {
    await waitFor(async () => {
      has(await card('利用'), later.shown, later.reason)
      has(await card('履歴'), later.reason, later.roleReason)
    })
    await settle()
    has(await card('利用'), later.shown, later.reason)
    has(await card('履歴'), later.reason, later.roleReason)
    has(main(), later.userId)
    nothingOfFirst()
  }

  it.each(orders)('職員の画面：一覧に戻って同じ氏名の別の人を開いた後、%sに前の人の利用と職種の履歴が届いても、札「利用」「履歴」は後の人の理由だけ', async (_, waiting) => {
    const server = serve([...staffOfClinic(), stopped(first, ['nurse']), stopped(later, ['nurse'])])
    await openList()
    const old = late(server, first)
    const now = waiting ? late(server, later) : null
    await openStaff(first.userId, name)
    await waitFor(() => expect(old.kinds()).toEqual(['roles', 'usage']))
    press(main(), '職員の管理に戻る')
    await screen.findByRole('heading', { level: 1, name: '職員の管理' })
    await openStaff(later.userId, name)
    if (now === null) await onlyLater()
    else await waitFor(() => expect(now.kinds()).toEqual(['roles', 'usage']))
    nothingOfFirst()
    await old.arrive()
    nothingOfFirst()
    await now?.arrive()
    await onlyLater()
  })

  // 一覧を通らずに、職員の画面から別の人の画面へ直接移る道（20.12 の、準備中の管理者の［職員を開く］）。前の人の画面が消えずに中身だけ替わる作りで起きる。
  it.each<[string, boolean]>([
    ['移った後に前の人の履歴が届いても', false], ['移る前に前の人の履歴が出ていて、後の人の履歴がまだ届かなくても', true],
  ])('職員の画面：窓の［職員を開く］で同じ氏名の別の人へ直接移る。%s、後の人の理由だけ', async (_, waiting) => {
    const server = serve([
      ...staffOfClinic().filter((p) => p.userId !== 'mamoru'), stopped(first, ['admin']),
      stopped(later, ['admin'], { usage: 'active', credential: 'not_issued', hasSecondFactor: false, lastLoginAt: null }),
    ])
    // 後の人は、停止の後に戻した、最初のログインの準備中の管理者。最後の変更は「戻した」行。
    const p = server.people.find((x) => x.userId === later.userId)!
    p.usageHistory = [{ ...p.usageHistory[0]!, statusBefore: 'suspended', statusAfter: 'active' }]
    await openList()
    const old = late(server, first)
    const now = waiting ? late(server, later) : null
    await openStaff(first.userId, name)
    await waitFor(() => expect(old.kinds()).toEqual(['roles', 'usage']))
    if (waiting) {
      // 前の人の履歴を先に出しておく：移った後に、後の人の履歴が届くまで残してはならない。
      await old.arrive()
      await waitFor(async () => has(await card('履歴'), first.reason, first.roleReason))
    }
    press(await card('利用'), '無効にする')
    await waitFor(async () => has(await dialog(), `${name}（${later.userId}）さんは管理者ですが、最初のログインの準備中です。`))
    press(await dialog(), '職員を開く')
    await noDialog()
    await waitFor(() => expect(textOf(main())).toContain(later.userId))
    if (now === null) {
      await onlyLater()
      await old.arrive()
    } else {
      await waitFor(() => expect(now.kinds()).toEqual(['roles', 'usage']))
      nothingOfFirst()
      await now.arrive()
    }
    await onlyLater()
  })
})
