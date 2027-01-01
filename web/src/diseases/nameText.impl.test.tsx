// #1475 の実装者の試験（受入テストは nameText.acceptance.test.tsx）。病名の欄に候補から選んでいない文字があるまま、確定の窓へ進む道が残らないこと。
// 409 の後の［今の版をもとにやり直す］は、版を置き直した後に続けて確定の窓を開くので、打った文字を消すと、元の病名の窓が同じ1回の押しで開く。
// 架空の患者・架空のマスタだけを使う。
import { cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { DiseasePanel } from './DiseasePanel'

configure({ asyncUtilTimeout: 5000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

type Json = Record<string, unknown>
const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const patient = { patientId: 'p-1', patientNumber: '12340', name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male', age: 46 } as unknown as PatientDetail
const release = { releaseId: 'rel-cur', source: 'ZERO架空マスタ', version: '2026.12.1' }
const A = { ...release, code: 'ZD9001', name: '架空の糖の病名', claimCode: '9000001' }
const B = { ...release, code: 'ZD9002', name: '架空の圧の病名', claimCode: '9000002' }
const row = (versionNumber: number, name = A, startedOn = '2026-10-09'): Json => ({
  diseaseId: 'dz-1', versionId: `v-${versionNumber}`, versionNumber, changeKind: 'added', correctionReason: null, name: { coded: true, ...name }, modifiers: [], displayName: name.name,
  startedOn, suspected: false, primary: false, outcome: 'none', outcomeOn: null, finalizedBy: { staffId: 'd-1', displayName: '架空 一郎' }, finalizedAt: '2026-10-09T01:12:00Z',
  encounterId: 'e-0', availability: 'ok', changedInThisEncounter: false, lastCorrectedVersionNumber: null,
})

/** 確定の要求の答え（replies）を順に返す。尽きた後は 201。 */
function serve(current: () => Json[], replies: (() => Response)[]) {
  const posts: Json[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      if ((init?.method ?? 'GET') === 'POST') {
        posts.push(JSON.parse(String(init?.body)) as Json)
        return replies.shift()?.() ?? json({ diseaseId: 'dz-1', versionId: 'v-9', versionNumber: 9, finalizedAt: '2026-12-10T01:40:00Z' }, 201)
      }
      if (url === '/api/encounters/e-1/diseases') return json({ encounterId: 'e-1', patientId: 'p-1', current: current() })
      if (url.startsWith('/api/order-masters/diseases?')) {
        const q = new URL(url, 'http://localhost').searchParams.get('q') ?? ''
        return json({ items: [A, B].filter((d) => d.name.includes(q)) })
      }
      return json({ type: 'about:blank', status: 404 }, 404)
    }),
  )
  render(
    <DiseasePanel
      encounterId="e-1" patient={patient} encounterStatus="in_examination" serviceDate="2026-12-10" encounterLine="本日 09:02 受付　内科" accessReason={null}
      onSummary={() => undefined} onDirtyChange={() => undefined}
    />,
  )
  return posts
}

const box = () => screen.getByRole<HTMLInputElement>('combobox', { name: '病名' })
const form = () => box().closest('section') as HTMLElement
const toConfirm = () => within(form()).getByRole<HTMLButtonElement>('button', { name: '内容を確かめて確定する' })
const type = (value: string) => fireEvent.change(box(), { target: { value } })

/** 開始日だけを直した訂正を送り、409（別の画面で変えられた）で段に戻ったところ。latest は読み直した今の版。 */
async function conflicted(latest = row(2)) {
  let version = 1
  const posts = serve(
    () => [version === 1 ? row(1) : latest],
    [
      () => {
        version = 2
        return json({ type: 'urn:zero:problem:disease-version-conflict', title: 't', status: 409, currentVersionId: 'v-2', currentVersionNumber: 2 }, 409)
      },
    ],
  )
  fireEvent.click(await screen.findByRole('button', { name: '訂正する' }))
  fireEvent.change(screen.getByLabelText('開始日'), { target: { value: '2026-10-01' } })
  fireEvent.change(screen.getByLabelText('訂正の理由'), { target: { value: '架空の理由：開始日の誤り' } })
  fireEvent.click(toConfirm())
  fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: '確定する' }))
  const redo = await screen.findByRole('button', { name: '今の版をもとにやり直す' })
  await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
  return { posts, redo }
}

function expectKept(typed: string, now: string) {
  expect(screen.queryByRole('dialog'), '元の病名の確定の窓が開いた').toBeNull()
  expect(box().value, '打った文字が知らせなしに消えた').toBe(typed)
  expect(form().textContent).toContain(`候補から選んでいません。今の病名は「${now}」のままです。`)
  expect(form().textContent).toContain('病名を候補から選んでいません')
  expect(toConfirm().disabled).toBe(true)
  expect(document.activeElement, '押したボタンが消えた後のフォーカス').toBe(box())
  expect(screen.queryByRole('button', { name: '今の版をもとにやり直す' }), '版は置き直した').toBeNull()
}

describe('#1475 病名：409 の後に打ち替えて［今の版をもとにやり直す］', () => {
  it('窓は開かず、打った文字と印が残る。候補を選ぶと、選んだ病名と直した開始日が、今の版の訂正として送られる', async () => {
    const { posts, redo } = await conflicted()
    type('架空の圧')
    fireEvent.click(redo)
    expectKept('架空の圧', A.name)
    fireEvent.click(await screen.findByRole('option', { name: new RegExp(`^${B.name}`) }))
    fireEvent.click(toConfirm())
    const dialog = screen.getByRole('dialog')
    expect(dialog.textContent).toContain(B.name)
    fireEvent.click(within(dialog).getByRole('button', { name: '確定する' }))
    await waitFor(() => expect(posts).toHaveLength(2))
    expect(posts[1].expectedVersionId).toBe('v-2')
    expect(posts[1].disease).toMatchObject({ name: { coded: true, code: B.code }, startedOn: '2026-10-01' })
  })

  it('全部消した欄でも窓は開かない。［元の病名に戻す］の後は、ふつうに確定へ進める', async () => {
    const { posts, redo } = await conflicted()
    type('')
    fireEvent.click(redo)
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(form().textContent).toContain(`病名の欄が空です。今の病名は「${A.name}」のままです。`)
    fireEvent.click(screen.getByRole('button', { name: '元の病名に戻す' }))
    fireEvent.click(toConfirm())
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: '確定する' }))
    await waitFor(() => expect(posts).toHaveLength(2))
    expect(posts[1].expectedVersionId).toBe('v-2')
    expect(posts[1].disease).toMatchObject({ name: { coded: true, code: A.code } })
  })

  it('別の画面で病名も変えられていたときは、欄の文字を今の版の病名と比べる（元の病名と同じ文字を打っていても、窓は開かない）', async () => {
    const { redo } = await conflicted(row(2, B))
    type('架空の') // 1文字ずつ打ち直した形にする（同じ文字への変更は、欄の変更として届かない）
    type(A.name)
    expect(form().textContent).not.toContain('候補から選んでいません')
    fireEvent.click(redo)
    expectKept(A.name, B.name)
  })

  it('打ち替えていなければ、今までどおり続けて確定の窓が開く', async () => {
    const { redo } = await conflicted()
    fireEvent.click(redo)
    expect(screen.getByRole('dialog').textContent).toContain(A.name)
  })
})

it('#1475 病名：結果が分からないまま窓を閉じた後は、出したままの候補を押しても病名が替わらない', async () => {
  serve(() => [], [() => json({ type: 'urn:zero:problem:commit-outcome-unknown', status: 503 }, 503)])
  const add = await screen.findByRole('button', { name: '病名を付ける' })
  await waitFor(() => expect(add.hasAttribute('disabled')).toBe(false))
  fireEvent.click(add)
  type(A.name)
  fireEvent.click(await screen.findByRole('option', { name: new RegExp(`^${A.name}`) }))
  type(`${A.name}　`) // 選んだ病名と、後ろの空白だけが違う文字。止まらず、候補は出たまま
  const uncoded = await screen.findByRole('option', { name: /をマスタにない病名として付ける/ })
  fireEvent.click(toConfirm())
  const dialog = screen.getByRole('dialog')
  fireEvent.click(within(dialog).getByRole('button', { name: '確定する' }))
  await waitFor(() => expect(screen.getByRole('dialog').textContent).toContain('確定できたかどうか確かめられませんでした'))
  fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'やめる' }))
  await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
  expect(box().readOnly).toBe(true)
  expect(uncoded.getAttribute('aria-disabled')).toBe('true')
  fireEvent.click(uncoded)
  expect(form().textContent, '読むだけの段で、マスタにない病名に替わった').toContain(`傷病名コード ${A.claimCode}`)
})

it('#1475 病名：候補の一覧は欄のすぐ下、印はその下（間に印を置くと、低い画面で候補が面の外へ出る）', async () => {
  serve(() => [], [])
  const add = await screen.findByRole('button', { name: '病名を付ける' })
  await waitFor(() => expect(add.hasAttribute('disabled')).toBe(false))
  fireEvent.click(add)
  type('架空')
  const list = await screen.findByRole('listbox')
  // 欄は共通の入力欄（TextField）の枠の中にあり、枠の中では欄が最後（#821）。枠のすぐ次が候補の一覧
  expect(box().nextElementSibling).toBeNull()
  expect(list.previousElementSibling?.contains(box())).toBe(true)
  expect(list.nextElementSibling?.textContent).toContain('候補から選んでいません。病名はまだ空です。')
})
