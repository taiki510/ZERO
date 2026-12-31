// #1492 受入条件3の実装の試験（書き手は開発担当）：同一人物の疑いの印を付ける・外す窓で、送って応答を待つ間に書いた理由が、知らせなしに消えない（HZ-110・UI-5-10）。
// 相手の患者IDは待つ間も打ち直せる（#1484 の決まり。retypedLink.impl.test.tsx）。架空の患者だけを使う。
import { act, cleanup, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { IdentityLink, PatientDetail } from './api'
import { AddLinkDialog, RemoveLinkDialog } from './LinkDialogs'

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const same = { nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male', hasSameKana: true, hasActiveIdentityLink: false }
const opened = { ...same, patientId: 'p-0', patientNumber: '2468', name: '架空　太郎', identityLinks: [] } as unknown as PatientDetail
const taro2 = { ...same, patientId: 'p-1', patientNumber: '1234', name: '架空　太朗' }
const staff = { staffId: 's-1', displayName: '架空 看子' }
const link = { linkId: 'l-1', otherPatient: taro2, createdBy: staff, createdAt: '2026-12-01T09:00:00+09:00', reason: '架空の理由' } as unknown as IdentityLink
const settle = () => act(async () => new Promise<void>((resolve) => setTimeout(resolve, 0)))
const dialog = () => within(screen.getByRole('dialog'))

/** 印の書き込みの応答は、試験が手で返す。相手の番号では1人を返す。 */
function serve() {
  let resolve: (r: Response) => void = () => undefined
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      if (String(input).includes('/identity-links')) return new Promise<Response>((r) => (resolve = r))
      return json({ results: String(init?.body).includes('patientNumber') ? [taro2] : [], truncated: false })
    }),
  )
  return async (r: Response) => {
    await act(async () => resolve(r))
    await settle()
  }
}
const windows = {
  付ける: {
    show: async (onClose: () => void, onDone: (m: string) => void) => {
      render(<AddLinkDialog patient={opened} onClose={onClose} onDone={onDone} />)
      const number = dialog().getByLabelText('相手の患者ID')
      fireEvent.change(number, { target: { value: '1234' } })
      fireEvent.keyDown(number, { key: 'Enter' })
      await settle()
    },
    reason: '理由*',
    run: '印を付ける',
    already: () => json({ type: 'urn:zero:problem:already-linked', status: 409, link: { createdBy: staff, createdAt: '2026-12-01T09:00:00+09:00' } }, 409),
  },
  外す: {
    show: async (onClose: () => void, onDone: (m: string) => void) => {
      render(<RemoveLinkDialog patient={opened} link={link} onClose={onClose} onDone={onDone} />)
      await settle()
    },
    reason: '外す理由*',
    run: '印を外す',
    already: () => json({ type: 'urn:zero:problem:already-removed', status: 409, removal: { removedBy: staff, removedAt: '2026-12-01T09:00:00+09:00' } }, 409),
  },
}

describe('#1492 受入条件3：同一人物の疑いの印の窓で、待つ間に書いた理由が消えない', () => {
  it.each(Object.keys(windows) as (keyof typeof windows)[])('印を%s：応答を待つ間は理由を変えられず、［やめる］でも Esc でも閉じない。失敗したら理由が残り、また書ける', async (name) => {
    const w = windows[name]
    const release = serve()
    const onClose = vi.fn()
    const onDone = vi.fn()
    await w.show(onClose, onDone)
    const reason = dialog().getByLabelText<HTMLTextAreaElement>(w.reason)
    fireEvent.change(reason, { target: { value: '架空の理由その2' } })
    fireEvent.click(dialog().getByRole('button', { name: w.run }))
    await settle()
    expect(reason.readOnly).toBe(true)
    expect(dialog().getByRole<HTMLButtonElement>('button', { name: 'やめる' }).disabled).toBe(true)
    fireEvent.keyDown(screen.getByRole('dialog'), { key: 'Escape' })
    expect(onClose).not.toHaveBeenCalled()
    await release(json({ type: 'about:blank', status: 500 }, 500))
    expect(reason).toMatchObject({ readOnly: false, value: '架空の理由その2' })
    expect(onDone).not.toHaveBeenCalled()
    fireEvent.click(dialog().getByRole('button', { name: 'やめる' }))
    expect(onClose).toHaveBeenCalledTimes(1)
  })

  it.each(Object.keys(windows) as (keyof typeof windows)[])('印を%s：ほかの職員が先に済ませていたら（409）、いま送った理由は記録していないと書く', async (name) => {
    const w = windows[name]
    const release = serve()
    const onDone = vi.fn()
    await w.show(() => undefined, onDone)
    fireEvent.change(dialog().getByLabelText(w.reason), { target: { value: '架空の理由その2' } })
    fireEvent.click(dialog().getByRole('button', { name: w.run }))
    await settle()
    await release(w.already())
    expect(onDone).toHaveBeenCalledTimes(1)
    expect(String(onDone.mock.calls[0]![0])).toMatch(/いま送った理由は記録していません。$/)
  })
})
