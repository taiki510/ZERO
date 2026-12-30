// #84 実装G1 の実装前の受入テスト（qa）。主な防御（対象の職員の取り違えの防止）を、操作の順を変えても成り立つかで確かめる（design-and-verification.md 3.5）。
// 乱数の種は固定。落ちたら、種と、そこまでの操作の列を失敗の文に出す（氏名は出さない）。
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import {
  as, band, callsTo, card, dialog, doneNotices, filterButton, holder, isDisabled, listPath, mulberry32, noDialog, once, openList, person, press, rowOf, run, serve, settle, squeeze, staffIdOf, textOf, usagePath, writeReason, writes,
  type Person, type Server,
} from './staffKit.test'

const same = '架空 同名'
/** 同じ氏名の5人（職種と利用がそれぞれ違う）と、管理者2人。 */
const clinic = (): Person[] => [
  person('kanriko', '架空 管理子', ['admin']), person('mamoru', '架空 守', ['admin']), person('aa-1', same, ['physician']), person('bb-2', same, ['clerk']), person('cc-3', same, ['nurse'], { lockedUntil: '2026-12-26T01:00:00.000Z' }),
  person('dd-4', same, ['clerk']), person('ee-5', same, ['nurse']),
]
const ids = ['aa-1', 'bb-2', 'cc-3', 'dd-4', 'ee-5'] as const
const main = () => screen.getByRole('main')

type Op = 'select' | 'usage' | 'cancel' | 'behind' | 'reload-late' | 'unlock' | 'open-staff' | 'roles' | 'filter'
const ops: readonly Op[] = ['select', 'usage', 'usage', 'cancel', 'behind', 'reload-late', 'unlock', 'open-staff', 'roles', 'filter']

/** 窓の枠にある利用者ID（1人だけのはず）。 */
const inBox = (box: HTMLElement) => ids.filter((id) => textOf(within(box).getByRole('region', { name: '対象の職員' })).includes(id))

describe('#84 主な防御：どの順で操作しても、書き込みの相手は、送る直前に窓（帯）に出ていた職員だけである', () => {
  it.each([84, 2026, 1366])('種 %i：選ぶ・停止・解除・やめる・裏で別の管理者が変える・遅れた読み直し・ロック解除・職員を開く・職種・絞り込みを乱数で並べる', async (seed) => {
    const random = mulberry32(seed)
    const at = <T,>(list: readonly T[]): T => list[Math.floor(random() * list.length)]!
    const server: Server = serve(clinic(), [], { policy: { selfApproval: true, revision: 1, lastChange: null } })
    const log: string[] = []
    const done = new Map<Op, number>()
    const count = (op: Op) => done.set(op, (done.get(op) ?? 0) + 1)
    const expected: string[] = []
    let selected: (typeof ids)[number] = 'aa-1'
    const where = () => `種 ${seed}：${log.join(' → ')}`
    const check = async () => {
      await waitFor(() => expect(writes(server).map((c) => c.path), where()).toEqual(expected))
      await settle(5)
      expect(writes(server).map((c) => c.path), where()).toEqual(expected)
    }
    const pick = async (id: (typeof ids)[number]) => {
      fireEvent.click(await rowOf(id))
      await waitFor(() => expect(textOf(band()), where()).toContain(id))
      selected = id
    }
    const usageBox = async () => {
      const button = within(band()).getAllByRole('button').find((b) => ['利用を停止する', '停止を解除する'].includes(textOf(b)))!
      const action = textOf(button)
      await waitFor(() => expect(isDisabled(button)).toBe(false))
      button.focus()
      fireEvent.click(button)
      const box = await dialog()
      await waitFor(() => expect(inBox(box), where()).toEqual([selected]))
      return { box, action }
    }
    /** 別の管理者が、サーバーの中で1人の利用を替える（画面はまだ知らない）。 */
    const behind = async (id: string) => {
      const p = server.people.find((x) => x.userId === id)!
      await as(server, 'mamoru', 'POST', usagePath(id), { status: p.usage === 'active' ? 'suspended' : 'active', reason: '裏の変更', usageRevision: p.usageRevision })
    }
    await openList()
    fireEvent.click(filterButton('すべて'))
    await pick('aa-1')

    // どの操作も必ず1回は入るように、最初に全部を乱数の順で並べ、その後を乱数で足す。
    const first = [...new Set(ops)].map((op) => [random(), op] as const).toSorted((a, b) => a[0] - b[0]).map(([, op]) => op)
    for (const op of [...first, ...Array.from({ length: 14 }, () => at(ops))]) {
      log.push(op)
      const before = server.people.map((p) => [p.userId, p.usageRevision, p.rolesRevision] as const)
      if (op === 'select') {
        await pick(at(ids))
        count(op)
      } else if (op === 'filter') {
        fireEvent.click(filterButton('無効を除く'))
        fireEvent.click(filterButton('すべて'))
        await pick(selected)
        count(op)
      } else if (op === 'cancel') {
        const { box } = await usageBox()
        writeReason(box, `${selected} の書きかけ`)
        press(box, 'やめる')
        await noDialog()
        count(op)
      } else if (op === 'reload-late') {
        const held = holder()
        once(server, 'GET', listPath, held.hold)
        press(main(), '一覧を読み直す')
        await settle(5)
        const next = at(ids)
        fireEvent.click(await rowOf(next))
        selected = next
        await held.deliver(server.answer)
        await waitFor(() => expect(textOf(band()), where()).toContain(selected))
        count(op)
      } else if (op === 'unlock') {
        const target = server.people.find((p) => p.userId === selected)!
        target.lockedUntil = '2026-12-26T01:00:00.000Z' // 失敗の回数でロックがかかった
        press(main(), '一覧を読み直す')
        await waitFor(() => expect(isDisabled(run(band(), 'ロックを解く')), where()).toBe(false))
        press(band(), 'ロックを解く')
        expected.push(`/api/admin/users/${selected}/unlock`)
        await waitFor(() => expect(doneNotices().join(), where()).toContain(squeeze(`${same}（${selected}）さんのロックを解きました`)))
        count(op)
      } else if (op === 'usage' || op === 'behind') {
        const { box, action } = await usageBox()
        writeReason(box, `${selected} の理由`)
        if (op === 'behind') await behind(selected)
        const sentTo = inBox(box)
        press(box, action)
        expected.push(usagePath(sentTo[0]!))
        if (op === 'behind') {
          await waitFor(() => expect(textOf(document.body), where()).toContain('あなたの操作は行っていません'))
          const kept = screen.queryByRole('dialog')
          if (kept !== null) {
            expect(inBox(kept), where()).toEqual([selected])
            press(kept, 'やめる')
            await noDialog()
          }
          press(main(), '一覧を読み直す') // 一覧の版が古いまま次に進むと、次の操作も断られる（SM-V16）
          await waitFor(async () => {
            const now = server.people.find((p) => p.userId === selected)!
            expect(textOf(await rowOf(selected)), where()).toContain(now.usage === 'active' ? '有効' : '利用停止中')
          })
          await settle(5)
        } else {
          await waitFor(() => expect(doneNotices().join(), where()).toContain(squeeze(`${same}（${selected}）さん`)))
          await noDialog()
        }
        count(op)
      } else {
        press(band(), '職員を開く')
        await screen.findByRole('heading', { level: 1, name: new RegExp(`^職員：${same}`) })
        await waitFor(() => expect(textOf(main()), where()).toContain(selected))
        if (op === 'roles') {
          press(await card('職種'), '職種を変える')
          const box = await dialog()
          await waitFor(() => expect(inBox(box), where()).toEqual([selected]))
          const nutrition = within(box).getByRole<HTMLInputElement>('checkbox', { name: /^管理栄養士/ })
          fireEvent.click(nutrition)
          writeReason(box, `${selected} の職種の理由`)
          press(box, '職種を変える')
          expected.push(`/api/admin/staff/${staffIdOf(selected)}/roles`)
          await waitFor(() => expect(doneNotices().join(), where()).toContain(squeeze(`${same}（${selected}）さんの職種を変えました`)))
        }
        press(main(), '職員の管理に戻る')
        await screen.findByRole('heading', { level: 1, name: '職員の管理' })
        fireEvent.click(filterButton('すべて'))
        await waitFor(() => expect(textOf(band()), where()).toContain(selected))
        count(op)
      }
      await check()
      // 選んでいた人のほかは、版が1つも進まない。
      for (const [id, usage, roles] of before) {
        if (id === selected) continue
        const now = server.people.find((p) => p.userId === id)!
        expect([now.usageRevision, now.rolesRevision], `${where()}：${id}`).toEqual([usage, roles])
      }
      // 書いた理由も、相手と合っている。
      for (const c of writes(server).filter((x) => typeof x.body.reason === 'string')) expect(c.path, where()).toContain(staffIdOf(String(c.body.reason).split(' ')[0]!))
    }
    for (const op of new Set(ops)) expect(done.get(op) ?? 0, `種 ${seed} で「${op}」が1回も成り立っていない`).toBeGreaterThan(0)
    expect(callsTo(server, 'GET', listPath).length).toBeGreaterThan(1)
  })
})
