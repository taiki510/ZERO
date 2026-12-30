// #1484 の実装の試験：同一人物の疑いの印の窓で、前の番号の答えを、打ち直した番号の答えとして出さない（patients-ui.md 4.8）。
// 受入テスト（retypedLink.acceptance.test.tsx）にない、次の場面だけを置く：届いた後の打ち直し、［印を付ける］の応答を待つ間の打ち直し、失敗の答え。
// 架空の患者だけを使う。
import { act, cleanup, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from './api'
import { AddLinkDialog } from './LinkDialogs'

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const same = { nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male', hasSameKana: true, hasActiveIdentityLink: false }
const opened = { ...same, patientId: 'p-0', patientNumber: '2468', name: '架空　太郎', identityLinks: [] } as unknown as PatientDetail
const taro2 = { ...same, patientId: 'p-1', patientNumber: '1234', name: '架空　太朗' }

/** 応答は試験が手で返す。候補（同じカナ・生年月日）は0件。 */
function open() {
  const lookups: ((r: Response) => Promise<void>)[] = []
  const links: ((r: Response) => Promise<void>)[] = []
  const held = (list: ((r: Response) => Promise<void>)[]) => new Promise<Response>((resolve) => list.push(async (r) => act(async () => resolve(r))))
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      if (String(input).endsWith('/identity-links')) return held(links)
      return String(init?.body).includes('patientNumber') ? held(lookups) : json({ results: [], truncated: false })
    }),
  )
  const onDone = vi.fn()
  render(<AddLinkDialog patient={opened} onClose={() => undefined} onDone={onDone} />)
  return { lookups, links, onDone }
}
const settle = () => act(async () => new Promise<void>((resolve) => setTimeout(resolve, 0)))
const dialog = () => within(screen.getByRole('dialog'))
const field = () => dialog().getByLabelText<HTMLInputElement>('相手の患者ID')
const type = (value: string) => fireEvent.change(field(), { target: { value } })
const show = async (value: string) => {
  type(value)
  fireEvent.keyDown(field(), { key: 'Enter' })
  await settle()
}

describe('#1484・HZ-002：前の番号の答えを、打ち直した番号の答えとして出さない', () => {
  it('「見つかりません」が出た後に打ち直すと、その文が消える', async () => {
    const { lookups } = open()
    await show('12')
    await lookups[0](json({ results: [], truncated: false }))
    expect(dialog().getByText(/この患者IDの患者は見つかりません/)).toBeTruthy()
    type('5679')
    expect(dialog().queryByText(/この患者IDの患者は見つかりません/)).toBeNull()
  })

  it('打ち直した後に、前の番号の表示の失敗が届いても、出さない', async () => {
    const { lookups } = open()
    await show('1234')
    type('5679')
    await lookups[0](json({ type: 'about:blank', status: 503 }, 503))
    await settle()
    expect(field().value).toBe('5679')
    expect(dialog().queryByText(/見つかりません|表示できませんでした/)).toBeNull()
  })

  it.each([
    { how: '404', response: () => json({ type: 'about:blank', status: 404 }, 404) },
    { how: '400 の otherPatientId', response: () => json({ type: 'validation', status: 400, errors: { otherPatientId: ['相手が見つかりません'] } }, 400) },
  ])('［印を付ける］の応答（$how）を待つ間に打ち直した：送った相手の患者IDを名指して断りを出し、欄の番号の答えにしない', async ({ response }) => {
    const { lookups, links, onDone } = open()
    fireEvent.change(dialog().getByLabelText('理由*'), { target: { value: '架空の理由' } })
    await show('1234')
    await lookups[0](json({ results: [taro2], truncated: false }))
    fireEvent.click(dialog().getByRole('button', { name: '印を付ける' }))
    await settle()
    type('5679')
    await links[0](response())
    await settle()
    expect(dialog().getByText('患者ID 0001234 の患者は見つかりません。印は付けていません。')).toBeTruthy()
    expect(field().getAttribute('aria-invalid')).not.toBe('true')
    expect(onDone).not.toHaveBeenCalled()
  })

  it('［印を付ける］の応答（404）まで打ち直していなければ、今までどおり欄の近くに出し、並べた表を消す', async () => {
    const { lookups, links } = open()
    fireEvent.change(dialog().getByLabelText('理由*'), { target: { value: '架空の理由' } })
    await show('1234')
    await lookups[0](json({ results: [taro2], truncated: false }))
    fireEvent.click(dialog().getByRole('button', { name: '印を付ける' }))
    await settle()
    await links[0](json({ type: 'about:blank', status: 404 }, 404))
    await settle()
    expect(dialog().getByText('この患者IDの患者は見つかりません。番号を確かめてください。')).toBeTruthy()
    expect(field().getAttribute('aria-invalid')).toBe('true')
    expect(dialog().queryByRole('table')).toBeNull()
  })
})
