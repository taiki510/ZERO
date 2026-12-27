// #1296 実装で決めたことの試験（受入テストは confirmOverlap.acceptance.test.tsx）：確定へ進む保存を待つ間に離れる操作があれば、確定の窓を開かない（ui-guidelines.md UI-5-11）。
// 離れる前の確かめが出ない離れ方（文書を書く画面へ移る、入力の残らない追記から移る、ログアウト）と、離れる操作を先に押した場合を確かめる。架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createPost, Desk, docPane, doctorSession, examBar, openDocTab, openExam as openDeskExam, recordFinalize, recordSave, stop, writing } from '../documents/documentKit.test'
import { LeavingContext, type Leaving } from '../shell/leaving'
import { Workspace } from '../shell/Workspace'
import { addendum, button, correcting, draftCard, field, labQuote, must, newDraft, noDialog, original, patient, press, Server, settle, type, type Addendum } from './addendumTestkit.test'
import { HistoryScreen } from './HistoryScreen'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

/** 出た窓の見出し（すぐ消えた窓も含む）と、同時に出た数。 */
let shown: string[] = []
let most = 0
let observer: MutationObserver | null = null
beforeEach(() => {
  shown = []
  most = 0
  observer = new MutationObserver((records) => {
    for (const r of records)
      for (const n of r.addedNodes) if (n instanceof Element) for (const d of n.matches('[role="dialog"]') ? [n] : n.querySelectorAll('[role="dialog"]')) shown.push(d.querySelector('h2')?.textContent ?? '')
    most = Math.max(most, document.querySelectorAll('[role="dialog"]').length)
  })
  observer.observe(document.body, { childList: true, subtree: true })
})
afterEach(() => {
  observer?.disconnect()
  cleanup()
  stop()
})

describe('#1296 診察の記録の確定：離れる前の確かめが出ない離れ方（UI-5-11）', () => {
  const confirmButton = () => within(examBar()).getByRole<HTMLButtonElement>('button', { name: '内容を確かめて確定する' })
  const box = () => must(document.getElementById('soap-subjective') as HTMLTextAreaElement | null, 'S の欄')

  /** 診察画面を開き、記録を書き足して、その保存を止める。 */
  async function writingExam(onLogout: () => Promise<void> = async () => undefined) {
    const desk = new Desk()
    vi.stubGlobal('fetch', vi.fn(desk.fetch))
    render(<Workspace session={doctorSession} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={onLogout} />)
    await openDeskExam()
    await openDocTab()
    await waitFor(() => expect(box().value).toBe('架空の訴え'))
    await settle()
    const save = desk.hold(recordSave)
    type(box(), '書き足した訴え')
    return { desk, save }
  }
  const expectNoConfirm = (desk: Desk) => {
    expect(shown).toEqual([])
    expect(desk.of(recordFinalize)).toEqual([])
  }

  it('確定へ進んだ後に［療養計画書を作る］を押した：文書を作る応答を待つ間に確定の窓を開かず、文書を書く画面へ移る', async () => {
    const { desk, save } = await writingExam()
    const create = desk.hold(createPost)
    await press(confirmButton())
    await press(button(docPane(), '療養計画書を作る'))
    await save.release()
    await waitFor(() => expect(create.arrived()).toBe(true))
    expectNoConfirm(desk)
    await create.release()
    await waitFor(() => expect(writing()).toBe(true))
    expectNoConfirm(desk)
  })

  it('［療養計画書を作る］を先に押し、その保存を待つ間に確定へ進んだ：同じく確定の窓を開かない。作れずに画面に残ったら、もう一度押せば開く', async () => {
    const { desk, save } = await writingExam()
    const create = desk.hold(createPost, false)
    await press(button(docPane(), '療養計画書を作る'))
    await press(confirmButton())
    await save.release()
    await waitFor(() => expect(create.arrived()).toBe(true))
    expectNoConfirm(desk)
    await create.lose()
    expectNoConfirm(desk)
    expect(box().readOnly).toBe(false)
    await press(confirmButton())
    expect((await screen.findByRole('dialog', { name: '記録を確定する' })).textContent).toContain('書き足した訴え')
  })

  it.each([
    ['確定へ進んだ後にログアウトを押した', ['confirm', 'logout']],
    ['ログアウトを先に押し、その保存を待つ間に確定へ進んだ', ['logout', 'confirm']],
  ] as const)('%s：ログアウトの応答を待つ間に確定の窓を開かない。ログアウトできずに残ったら、もう一度押せば開く', async (_, order) => {
    let fail: () => void = () => undefined
    const onLogout = vi.fn(() => new Promise<void>((_resolve, reject) => (fail = () => reject(new Error('架空の失敗')))))
    const { desk, save } = await writingExam(onLogout)
    for (const what of order) await press(what === 'confirm' ? confirmButton() : screen.getByRole<HTMLButtonElement>('button', { name: 'ログアウト' }))
    await save.release()
    expect(onLogout).toHaveBeenCalledTimes(1)
    expectNoConfirm(desk)
    await act(async () => fail())
    await settle()
    expect(screen.getByText(/ログアウトできませんでした/)).toBeTruthy()
    expectNoConfirm(desk)
    await press(confirmButton())
    expect((await screen.findByRole('dialog', { name: '記録を確定する' })).textContent).toContain('書き足した訴え')
  })
})

describe('#1296 追記の確定：離れる前の確かめが出ない離れ方と、同時に届いた応答（UI-5-11）', () => {
  /** 画面H を、離れる操作の印を試験が動かす形で開き、追記の下書きの保存を全部止める。 */
  async function open(addenda: Addendum[]) {
    let mark = 0
    let waits = 0
    const leaving: Leaving = {
      mark: () => mark,
      inProgress: () => waits > 0,
      begin: () => {
        mark++
        waits++
        return () => {
          mark++
          waits--
        }
      },
    }
    const server = new Server({ originals: [original('r-1', 'e-1', '2026-11-20T01:00:00Z', '架空の訴え', { addenda })] })
    let release: () => void = () => undefined
    const gate = new Promise<void>((resolve) => (release = resolve))
    server.intercept = async (c) => {
      if (/\/draft$/.test(c.url)) await gate
      return undefined
    }
    render(
      <LeavingContext.Provider value={leaving}>
        <HistoryScreen patient={patient} accessReason={null} canWriteAddendum onDirtyChange={() => undefined} />
      </LeavingContext.Provider>,
    )
    await screen.findByRole('list', { name: /診療の日時の新しい順/ })
    await settle()
    const releaseAll = async () => {
      release()
      await settle()
    }
    return { server, leaving, releaseAll }
  }
  const card = (id: string) => must(draftCard(id), `追記 ${id} の下書き`)

  it('引用だけがあり書き足しのない追記（離れる前の確かめが出ない）で、移った先を読む間に保存が終わった：確定の窓を開かない。移れずに残ったら、もう一度押せば開く', async () => {
    const { server, leaving, releaseAll } = await open([newDraft('a-1', { objective: '前の所見' }, { quotations: [labQuote('1', 'HbA1c', '7.2')] })])
    await press(button(card('a-1'), '確定へ進む'))
    expect(server.posts(/\/a-1\/draft$/)).toHaveLength(1)
    const settled = leaving.begin()
    await releaseAll()
    expect(shown).toEqual([])
    settled()
    await settle()
    expect(shown).toEqual([]) // 後から開き直さない
    expect(field('a-1', 'O').readOnly).toBe(false)
    await press(button(card('a-1'), '確定へ進む'))
    expect((await screen.findByRole('dialog', { name: '追記を確定する' })).textContent).toContain('7.2')
    expect(server.posts(/\/finalize$/)).toEqual([])
  })

  it('2つの追記で確定へ進み、保存の応答が同時に届いた：確定の窓は1つしか開かない。閉じれば、もう1つも押して開ける', async () => {
    const { releaseAll } = await open([newDraft('a-1', { objective: '前の所見' }), correcting(addendum('a-2', { objective: '別の所見' }), { reason: '架空の理由' })])
    type(field('a-1', 'O'), '1つ目に書いた所見')
    type(field('a-2', 'O'), '2つ目に書いた所見')
    await settle()
    await press(button(card('a-1'), '確定へ進む'))
    await press(button(card('a-2'), '内容を確かめて訂正を確定する'))
    await releaseAll()
    expect(shown).toHaveLength(1)
    expect(most).toBe(1)
    const first = screen.getByRole('dialog')
    expect(first.contains(document.activeElement)).toBe(true)
    fireEvent.keyDown(document.activeElement ?? first, { key: 'Escape' })
    await settle()
    noDialog()
    expect([field('a-1', 'O').readOnly, field('a-2', 'O').readOnly]).toEqual([false, false])
    await press(shown[0] === '追記を確定する' ? button(card('a-2'), '内容を確かめて訂正を確定する') : button(card('a-1'), '確定へ進む'))
    expect(shown).toHaveLength(2)
    expect(shown[1]).not.toBe(shown[0])
    expect(most).toBe(1)
  })
})
