// #821 (3) の画面の試験（開発担当）：検査の指示の取消を断られたとき（別のタブで先に取消されていた、など）、答えの知らせにフォーカスが移る（HZ-503、UI-6-9・UI-7-6）。
// 知らせは面の先頭に出るので、見えるまで送られることは本物のブラウザで見る（web/e2e/lab-cancel-refused.e2e.ts）。架空の患者・架空の検査だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { PatientsEnvContext } from '../patients/env'
import { LabOrderPanel } from './LabOrderPanel'

configure({ asyncUtilTimeout: 5000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const at = '2026-12-04T01:30:00Z'
const me = { staffId: 'd-1', displayName: '架空 一郎' }
const taro = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male', age: 46 } as unknown as PatientDetail
const item = (n: number) => ({ itemNo: 1, releaseId: 'rel-1', code: `ZL000${n}`, name: `架空検査${n}`, source: 'ZERO架空マスタ', version: '2026.12.1', specimen: 'blood', availability: 'ok' })
const order = (n: number) => ({ labOrderId: `lo-${n}`, versionId: `lo-${n}-v1`, versionNumber: 1, author: me, finalizedAt: at, progress: 'Ordered', authoredByMe: true, timing: 'next_visit', scheduledOn: null, destination: 'outside', items: [item(n)] })
const reply = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const settle = () => act(async () => void (await new Promise((r) => setTimeout(r, 20))))

/** 指示が2件。1件目の取消は断られる。gone なら、読み直した一覧では1件目が取消されている。 */
async function refuse(status: number, type: string, gone: boolean) {
  let refused = false
  const sent: string[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      if (url === '/api/encounters/e-1/lab-orders' && (init?.method ?? 'GET') === 'GET') {
        const left = refused && gone ? [order(2)] : [order(1), order(2)]
        const cancelled = refused && gone ? [{ ...order(1), cause: 'other', reason: '架空の理由', cancelledBy: me, cancelledAt: at }] : []
        return reply({ encounterId: 'e-1', patientId: 'p-1', otherDrafts: [], myDrafts: [], finalized: left, cancelled, due: [] })
      }
      if (url.endsWith('/cancel')) {
        sent.push(url)
        refused = true
        return reply({ type: `urn:zero:problem:${type}`, title: 'x', status }, status)
      }
      return reply({ sets: [], items: [] })
    }),
  )
  render(
    <PatientsEnvContext value={{ onUnauthorized: () => undefined, onForbidden: () => undefined }}>
      <LabOrderPanel encounterId="e-1" patient={taro} encounterStatus="in_examination" serviceDate="2026-12-04" encounterLine="本日 09:02 受付　内科" onSummary={() => undefined} onDirtyChange={() => undefined} registerFlush={() => undefined} />
    </PatientsEnvContext>,
  )
  await settle()
  const opener = within(screen.getByRole('article', { name: '確定した検査の指示1' })).getByRole('button', { name: '取消にする' })
  opener.focus()
  fireEvent.click(opener)
  await settle()
  const dialog = screen.getByRole('dialog', { name: '検査の指示を取消にする' })
  fireEvent.click(within(dialog).getAllByRole('radio')[1]!)
  fireEvent.change(within(dialog).getByRole('textbox'), { target: { value: '架空の理由' } })
  const send = within(dialog).getByRole('button', { name: '取消にする' })
  send.focus()
  fireEvent.click(send)
  await settle()
  return sent
}

describe('#821・HZ-503：検査の指示の取消を断られたら、窓が閉じ、フォーカスは答えの知らせに移る（body にも、残った別の指示の［取消にする］にも置かない）', () => {
  it.each([
    ['別のタブで先に取消されていた', 409, 'already-cancelled', true, 'この検査の指示は、既に取消されています。'],
    ['別の画面で変わっていた', 409, 'lab-order-version-conflict', false, 'この検査の指示は、別の画面で変わっています。'],
    ['指示した医師でない', 403, 'not-order-author', false, '取消できるのは指示した医師だけです。'],
  ])('%s', async (_, status, type, gone, words) => {
    const sent = await refuse(status, type, gone)
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(sent).toEqual(['/api/lab-orders/lo-1/cancel'])
    expect(document.activeElement).not.toBe(document.body)
    expect(document.activeElement?.tagName).not.toBe('BUTTON')
    expect(document.activeElement?.textContent).toContain(words)
    expect(screen.getAllByRole('button', { name: '取消にする' })).toHaveLength(gone ? 1 : 2)
  })
})
