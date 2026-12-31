// #821 (3) の画面の試験（開発担当）：診察画面の参照の面で、読み直して予診の札の順が変わっても、札の中のボタンに置いたフォーカスが body に落ちない（画面の設計の追補1節・5節、UI-7-9、HZ-131・HZ-133）。
// 取消された札では［古い版を見る］の置き場が変わるので、同じ札の［取消した内容を開く］へ移る。
// 並びの順そのものは recordPanes.acceptance.test.tsx が見る。架空の患者・架空の値だけを使う。
import { cleanup, configure, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { PreinterviewPanel } from './PreinterviewPanel'
import { at, nurse, people, preinterview, serve, type Enc, type Json } from './recordPanesKit.test'

configure({ asyncUtilTimeout: 5000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const patient = people['e-1'] as unknown as PatientDetail
const panel = (reloadToken: number) => (
  <PatientsEnvContext value={{ onUnauthorized: () => undefined, onForbidden: () => undefined }}>
    <PreinterviewPanel encounterId="e-1" patientId={people['e-1'].patientId} accessReason={null} canRecord={false} quotable reloadToken={reloadToken} operations={{ patient, editable: false, askReason: async () => null }} />
  </PatientsEnvContext>
)
const cards = () => [...document.querySelectorAll<HTMLElement>('article[data-preinterview-id]')]
const order = () => cards().map((c) => c.dataset.preinterviewId)
const second = { versionNumber: 2 }

const early = preinterview('early', '09:50', { systolic_bp: '138', diastolic_bp: '82' }, null, second)
const late = preinterview('late', '10:10', { systolic_bp: '126', diastolic_bp: '74' }, null, second)
const voided: Json = { voiding: { voidedBy: nurse, voidedAt: at('10:30'), reason: '架空の測り違い' } }

describe('#821 (3) 予診の札が動いても、フォーカスは同じ札に残る（body に落ちない）', () => {
  it.each([
    ['上の予診が取消されて、下の予診が上がる：下の札のボタン', 'early', { ...late, ...voided }, early, ['early', 'late'], '古い版を見る'],
    ['上の予診が取消されて、最後へ下がる：取消された札の［取消した内容を開く］', 'late', { ...late, ...voided }, early, ['early', 'late'], '取消した内容を開く'],
    ['下の予診の測った日時が訂正されて、いちばん上に上がる：上がった札のボタン', 'early', late, { ...early, versionNumber: 3, measuredAt: at('10:20') }, ['early', 'late'], '古い版を見る'],
    ['下の予診の測った日時が訂正されて、いちばん上に上がる：下がった札のボタン', 'late', late, { ...early, versionNumber: 3, measuredAt: at('10:20') }, ['early', 'late'], '古い版を見る'],
  ])('%s', async (_, focused, nextLate, nextEarly, expected, button) => {
    const lists: Partial<Record<Enc, Json[]>> = { 'e-1': [early, late] }
    serve({ preinterviews: lists })
    const { rerender } = render(panel(0))
    await waitFor(() => expect(order()).toEqual(['late', 'early']))
    const cardOf = (id: string) => cards().find((c) => c.dataset.preinterviewId === id)!
    const target = within(cardOf(focused)).getByRole('button', { name: '古い版を見る' })
    target.focus()
    expect(document.activeElement).toBe(target)
    lists['e-1'] = [nextEarly, nextLate]
    rerender(panel(1))
    await waitFor(() => expect(order()).toEqual(expected))
    expect(document.activeElement).not.toBe(document.body)
    expect(document.activeElement).toBe(within(cardOf(focused)).getByRole('button', { name: button }))
    expect(screen.queryByRole('dialog')).toBeNull()
  })
})
