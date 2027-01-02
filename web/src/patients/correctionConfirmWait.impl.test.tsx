// #1486 の実装の試験（受入は correctionConfirmWait.acceptance.test.tsx）：基本情報の訂正で、確かめの準備（同じ患者を探す検索）を待つ間の見せ方と、
// 応答が届いたときに、ほかの窓に重ねて確かめの窓を開かないこと（UI-5-11。HZ-191）。架空の患者・職員だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

configure({ asyncUtilTimeout: 5000 })

const me = { staffId: 's-me', displayName: '架空 事務' }
const taro = { name: '架空　太郎', nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', sex: 'male', postalCode: '1000001', address: '架空県架空市1-2-3', phone: '000-0000-0000' }
const hanako = { ...taro, name: '試験　花子', nameKana: 'シケン　ハナコ', birthDate: '1975-05-05', sex: 'female' }
type Demo = typeof taro
type Body = { patientNumber?: string; nameKanaExact?: string }

const reply = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })

/** 太郎（12340）と花子（23457）。確かめの準備の検索（訂正後のカナでの検索）だけを、release まで止める。 */
function serve() {
  const state = { taro: taro as Demo, version: 1, corrections: 0, waiting: [] as (() => void)[] }
  const row = (id: string, number: string, d: Demo) => ({ patientId: id, patientNumber: number, name: d.name, nameKana: d.nameKana, birthDate: d.birthDate, age: 46, sex: d.sex, hasSameKana: false, hasActiveIdentityLink: false })
  const detail = () => {
    const meta = { versionId: `v-${state.version}`, version: state.version, changeKind: 'registration', recordedAt: '2026-12-01T00:00:00Z', recordedBy: me }
    return {
      ...row('p-1', '12340', state.taro),
      ...state.taro,
      demographicsVersion: meta,
      registeredAt: '2026-12-01T00:00:00Z',
      registeredBy: me,
      identityLinks: [],
      pendingCorrectionReview: false,
      visitInfoAvailable: false,
      lastVisitDate: null,
      versions: [{ ...state.taro, ...meta, changedFields: [], reason: null, duplicateCheck: { result: 'no_candidates', dismissedCandidates: [] } }],
      identityLinkHistory: [],
    }
  }
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Body) : {}
      if (url === '/api/patients/correction-reviews/count') return reply({ count: 0 })
      if (url === '/api/patients/search') {
        if (body.nameKanaExact === 'カクウ　サブロウ') await new Promise<void>((resolve) => state.waiting.push(resolve))
        return reply({ results: [row('p-1', '12340', state.taro), row('p-2', '23457', hanako)].filter((r) => Number(r.patientNumber) === Number(body.patientNumber)), truncated: false })
      }
      if (url.startsWith('/api/patients/p-1?')) return reply(detail())
      if (url === '/api/patients/p-1/identity-links') return reply({}, 201)
      if (url === '/api/patients/p-1/demographics-versions') state.corrections += 1
      return new Response('', { status: 404 })
    }),
  )
  return state
}

const settle = () => act(async () => void (await new Promise((r) => setTimeout(r, 10))))
let server: ReturnType<typeof serve>
beforeEach(() => {
  server = serve()
})
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})
const release = async () => {
  for (const go of server.waiting.splice(0)) go()
  await settle()
}

const session: Session = {
  userId: 'dev-clerk',
  displayName: '架空 事務',
  roles: ['clerk'],
  permissions: ['patient.basic.read', 'patient.register', 'patient.register.view', 'patient.duplicate_flag', 'patient.duplicate_flag.view'],
  idleTimeoutSeconds: 600, environment: null,
}
const form = () => screen.getByRole('form', { name: '氏名・生年月日・性別の訂正', hidden: true })
const field = (label: string) => within(form()).getByLabelText<HTMLInputElement>(label)
const button = () => within(form()).getByRole<HTMLButtonElement>('button', { name: '訂正の内容を確かめる', hidden: true })
const dialogs = () => screen.queryAllByRole('dialog').map((d) => within(d).getAllByRole('heading')[0]?.textContent)
const CONFIRM = '訂正の内容を確かめてください'
const LINK = '同一人物の疑いの印を付ける'
const NOT_OPENED = '訂正の確かめへ進んでいません。訂正するときは、もう一度［訂正の内容を確かめる］を押してください。'
const WAITING = '同じ患者を探しています。終わるまで書き換えられません。'

/** 太郎の訂正の欄にカナを直して入れ、［訂正の内容を確かめる］を押し、検索の応答を待つ。 */
async function pressAndWait() {
  render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: /患者を探す/ }))
  fireEvent.change(screen.getByLabelText('患者ID'), { target: { value: '12340' } })
  fireEvent.click(screen.getByRole('button', { name: '探す' }))
  fireEvent.keyDown(await screen.findByRole('row', { name: /患者ID 0012340/ }), { key: 'Enter' })
  fireEvent.click(await screen.findByRole('button', { name: '氏名・生年月日・性別を訂正する' }))
  fireEvent.change(field('カナ'), { target: { value: 'カクウ サブロウ' } })
  fireEvent.change(field('訂正の理由*'), { target: { value: '試験：登録時の誤り' } })
  button().focus()
  fireEvent.click(button())
  await settle()
  expect(server.waiting).toHaveLength(1)
  expect(dialogs()).toEqual([])
}
/** 窓を開かずに終わった後：書いた中身が残り、また書けて、もう一度押すと確かめの窓が1つだけ開く。 */
async function expectHeldThenOpens() {
  expect(within(form()).getByText(NOT_OPENED)).toBeTruthy()
  expect(field('カナ').value).toBe('カクウ サブロウ')
  expect(field('カナ').readOnly).toBe(false)
  expect(server.corrections).toBe(0)
  fireEvent.click(button())
  await settle()
  expect(within(form()).getByText(NOT_OPENED), '押しただけで知らせが消えると、ボタンが動き、2度押しの2回目がほかの所に当たる').toBeTruthy()
  await release()
  expect(dialogs()).toEqual([CONFIRM])
  expect(within(form()).queryByText(NOT_OPENED)).toBeNull()
}

describe('UI-5-10 の(3)・UI-7-9（#1486）：確かめの準備を待つ間の見せ方', () => {
  it('待つ間は、確かめていることを文字で出し、どの欄も読むだけにする。押したボタンのフォーカスは残り、押せない形になり、続けて押しても検索しない。窓が開いて閉じると元に戻る', async () => {
    await pressAndWait()
    expect(within(form()).getByRole('status').textContent).toBe(WAITING)
    expect(['氏名', 'カナ', '生年月日', '訂正の理由*'].map((l) => field(l).readOnly)).toEqual([true, true, true, true])
    expect(within(form()).getAllByRole<HTMLInputElement>('radio').every((r) => r.disabled)).toBe(true)
    expect(document.activeElement).toBe(button())
    expect(button().disabled).toBe(false)
    expect(button().getAttribute('aria-disabled')).toBe('true')
    fireEvent.click(button())
    await settle()
    expect(server.waiting, '待つ間に続けて押した分も検索している').toHaveLength(1)
    await release()
    expect(dialogs()).toEqual([CONFIRM])
    expect(form().textContent).not.toContain('同じ患者を探しています')
    expect(within(form()).queryByText(NOT_OPENED)).toBeNull()
    fireEvent.keyDown(document.activeElement as HTMLElement, { key: 'Escape' })
    expect(field('カナ').readOnly).toBe(false)
    expect(button().getAttribute('aria-disabled')).toBeNull()
  })
})

describe('HZ-191・UI-5-11（#1486）：確かめの準備を待つ間に、ほかの窓を開いた・今の版が替わった', () => {
  it('待つ間に［同一人物の疑いの印を付ける］の窓を開いた：応答が届いても確かめの窓を重ねない。閉じても開かず、進んでいないことを知らせ、もう一度押すと開く', async () => {
    await pressAndWait()
    fireEvent.click(screen.getByRole('button', { name: LINK }))
    await settle()
    await release()
    expect(dialogs()).toEqual([LINK])
    expect(document.activeElement).toBe(screen.getByLabelText('相手の患者ID'))
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: 'やめる' }))
    await settle()
    expect(dialogs()).toEqual([])
    await expectHeldThenOpens()
  })

  it('待つ間に別の画面へ移ろうとして、離れる前の確かめが出た：確かめの窓を重ねない。残っても開かず、もう一度押すと開く', async () => {
    await pressAndWait()
    fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: /患者を探す/ }))
    await settle()
    const [leaving] = dialogs()
    await release()
    expect(dialogs()).toEqual([leaving])
    expect(leaving).not.toBe(CONFIRM)
    fireEvent.click(screen.getByRole('button', { name: 'この画面に残る' }))
    await settle()
    expect(dialogs()).toEqual([])
    await expectHeldThenOpens()
  })

  it('待つ間に印を付け終え、その後の読み直しで、別の職員が直した版に替わった：前の版をもとにした窓を開かない。もう一度押すと、今の内容からの「前 → 後」で開く', async () => {
    await pressAndWait()
    server.taro = { ...taro, nameKana: 'カクウ　タロ' }
    server.version = 2
    fireEvent.click(screen.getByRole('button', { name: LINK }))
    fireEvent.change(screen.getByLabelText('相手の患者ID'), { target: { value: '23457' } })
    fireEvent.click(screen.getByRole('button', { name: '表示する' }))
    fireEvent.change(await screen.findByLabelText('理由*'), { target: { value: '試験：似ている' } })
    await settle()
    fireEvent.click(screen.getByRole('button', { name: '印を付ける' }))
    await screen.findByText(/^同一人物の疑いの印を付けました/)
    await settle()
    expect(within(form()).getByRole('row', { name: /^カナ/ }).textContent).toContain('カクウ　タロ')
    await release()
    expect(dialogs()).toEqual([])
    await expectHeldThenOpens()
    expect(within(screen.getByRole('dialog')).getAllByRole('listitem').map((li) => li.textContent)).toEqual(['カナ：カクウ　タロ → カクウ　サブロウ'])
  })
})
