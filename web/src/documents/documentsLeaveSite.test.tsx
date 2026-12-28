// #1363（再読み込み・閉じる・戻るのブラウザの確かめと、受付一覧の選んだ行）を、文書の一覧と窓口（DO。#550 の E2b）から続く流れに当てた試験（docs/specs/documents.md 28節の14）。
// 診察画面から開いた書く画面は documentsWrite.acceptance.test.tsx、本物のブラウザは web/e2e/leave-site.e2e.ts が見る。架空の患者・職員・値だけを使う。
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { expectAsks, expectNoAsk } from '../testing/leaveSite.test'
import {
  checkButton, choose, clerk, close, doctor, haruko2, inWin, nav, open, openHandover, openSelected, openWin, page, pause, press, saveButton, savePut, server500, sheet, shut, tap, type, waitPage, win, withValues, writing,
} from './documentsCounterKit.test'
import type { Counter } from './documentsCounterKit.test'
import type { Session } from '../auth/session'

vi.setConfig({ testTimeout: 20_000 })
afterEach(close)

const TITLE = '療養計画書A'
const start = async (session: Session = doctor) => {
  const c = open([], session, (x) => x.put(withValues('doc-1'), { title: TITLE }))
  await openSelected(c, TITLE)
  return c
}
/** 一覧から訂正を始めて、書く画面へ移る。 */
const correcting = async (): Promise<Counter> => {
  const c = await start()
  await openWin('訂正を始める', () => win(/訂正を始める/))
  await expectNoAsk('訂正を始める窓')
  await tap(inWin(win(/訂正を始める/), '訂正を始める'))
  await waitFor(() => expect(writing(), '書く画面へ移らない').toBe(true))
  await waitFor(() => expect(sheet().querySelector('textarea')).not.toBeNull())
  return c
}
const reason = () => screen.getByRole<HTMLTextAreaElement>('textbox', { name: /訂正の理由/ })

describe('#1363・HZ-110 一覧から始めた訂正：保存できていない入力がある間だけ、ブラウザの確かめが出る', () => {
  it('開いただけでは出ない。訂正の理由だけを書いた間は出て、保存すると出ない。確定して一覧へ移った後も出ない', async () => {
    const c = await correcting()
    await expectNoAsk('訂正の下書きを開いただけ')
    type(reason(), '目標の誤記のため')
    await expectAsks('訂正の理由を書いた直後')
    c.answer(savePut, server500)
    fireEvent.click(saveButton())
    await waitFor(() => expect(c.of(savePut)).toHaveLength(1))
    await pause()
    await expectAsks('保存に失敗した後')
    fireEvent.click(saveButton())
    await waitFor(() => expect(c.of(savePut)).toHaveLength(2))
    await expectNoAsk('保存した後')
    fireEvent.click(checkButton())
    await waitFor(() => expect(win(/の訂正を確定する/)).not.toBeNull())
    await tap(inWin(win(/の訂正を確定する/), '確定する'))
    await waitPage(`${TITLE} 第2版を確定しました`)
    await expectNoAsk('確定して一覧へ移った後')
  })

  it('NFR-012 書きかけのまま［ロック］：確かめはロックより先に外れ、直前の保存の失敗が解いた後に分かっても出ない。消えたことは知らせる', async () => {
    const c = await correcting()
    type(reason(), 'ロックの直前の理由')
    await expectAsks('ロックの前')
    const held = c.hold(savePut)
    press('ロック')
    const lock = await screen.findByRole('dialog', { name: '画面ロック' })
    await expectNoAsk('ロック画面')
    await waitFor(() => expect(held.arrived(), 'ロックの直前の保存を送っていない').toBe(true))
    fireEvent.change(within(lock).getByLabelText('パスワード'), { target: { value: '架空の値' } })
    fireEvent.change(within(lock).getByLabelText('ワンタイムコード'), { target: { value: '000000' } })
    fireEvent.click(within(lock).getByRole('button', { name: '再認証' }))
    await screen.findByRole('navigation', { name: '業務の行き先' })
    await held.answer(server500())
    await waitPage('保存していない入力がありました')
    expect(page()).not.toContain('ロックの直前の理由')
    await expectNoAsk('ロックを解いた後')
  })
})

describe('#1363 閉じる前に確かめない窓：画面の中で止めない入力には、ブラウザの確かめも出さない（web-shell.md 2.2）', () => {
  it('取消の理由を書いた窓：ブラウザの確かめは出ず、［やめる］は確かめなしに閉じる', async () => {
    await start()
    const d = await openWin('取消にする', () => win(/を取消にする/))
    type(within(d).getByRole<HTMLTextAreaElement>('textbox'), '誤って作ったため')
    await expectNoAsk('取消の理由を書いた窓')
    await shut(d)
    expect(screen.queryAllByRole('dialog')).toHaveLength(0)
  })
  it('渡し方を選んだ交付の窓：同じ', async () => {
    await start(clerk)
    const d = await openHandover()
    choose(d, '窓口で手渡し')
    await expectNoAsk('渡し方を選んだ窓')
    await shut(d)
    expect(screen.queryAllByRole('dialog')).toHaveLength(0)
  })
})

describe('#1363・HZ-015 文書の一覧から受付一覧へ戻る', () => {
  it('会計連携で開いていた受付（一覧の2行目）だけが選ばれている。先頭の行を選ばない', async () => {
    const c = open([], clerk, (x) => x.put(withValues('doc-2', { patient: haruko2, encounterId: 'e-2' }), { title: TITLE }))
    await openSelected(c, TITLE, haruko2)
    fireEvent.click(within(nav()).getByRole('button', { name: '受付一覧' }))
    await waitFor(() => expect(screen.queryAllByRole('row', { selected: true })).toHaveLength(1))
    const chosen = screen.getAllByRole('row', { selected: true })[0]!
    expect(chosen.textContent).toContain(haruko2.patientNumber.padStart(7, '0'))
    expect(screen.getAllByRole('row').indexOf(chosen), '1行目の受付で試している').toBeGreaterThan(1)
  })
})
