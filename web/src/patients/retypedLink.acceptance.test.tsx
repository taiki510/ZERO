// #1484（リスクA）の実装前の受入テスト：同一人物の疑いの印の窓で、相手の患者IDを打ち直した後に、前の番号の患者へ印が付かない。
// 実装より先に、実装者とは別に qa が書いた。照らしたもの：#1484 の受入条件1・4、patients-ui.md 4.8（「相手の患者IDの欄を変えたら並べた表を消し、［表示する］からやり直させる」）。
// 直す前の動き：1234 を入れて［表示する］を押し、応答の前に 5679 へ打ち直すと、欄は 5679 のまま 1234 の患者が相手に出て、［印を付ける］で 1234 の患者に印が付く。
// 名前の頭の【Pending】は、実装がないと落ちる試験。【回帰】は、実装の前から通る試験（今の約束が崩れないことの確かめ）。
// 直し方は決めない（表を消しても、表を残して印を付けられなくしてもよい）。照らすのは次の2つ：
// - ［印を付ける］を押しても、欄の番号と違う患者に印を付ける要求が出ない。
// - 欄の番号で［表示する］を押し直せば、その番号の患者に印を付けられる。
// 応答は試験が手で返す（時間の長さに頼らない）。架空の患者だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { Workspace } from '../shell/Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

type Json = Record<string, unknown>
type Person = { patientId: string; patientNumber: string; name: string; nameKana: string; birthDate: string; age: number; sex: 'male' | 'female' }

// 開いている患者と、氏名の1字だけが違う同じ読み・同じ生年月日・同じ性別の2人（相手を取り違えやすい組）と、別の読みの1人。
const same = { nameKana: 'カクウ　タロウ', birthDate: '1980-01-01', age: 46, sex: 'male' } as const
const opened: Person = { patientId: 'p-0', patientNumber: '2468', name: '架空　太郎', ...same }
const taro2: Person = { patientId: 'p-1', patientNumber: '1234', name: '架空　太朗', ...same }
const taro3: Person = { patientId: 'p-2', patientNumber: '5679', name: '架空　大郎', ...same }
const hanako: Person = { patientId: 'p-3', patientNumber: '3456', name: '架空　花子', nameKana: 'カクウ　ハナコ', birthDate: '1990-02-02', age: 36, sex: 'female' }
const people = [opened, taro2, taro3, hanako]
const others = [taro2, taro3, hanako]
const no7 = (p: Person) => p.patientNumber.padStart(7, '0')

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const staff = { staffId: 's-1', displayName: '架空 事務' }
const at = '2026-12-01T00:00:00Z'
const identity = (p: Person): Json => ({ ...p, hasSameKana: p.nameKana === same.nameKana, hasActiveIdentityLink: false })
const detail = (p: Person): Json => ({
  ...identity(p),
  demographicsVersion: { versionId: `v-${p.patientId}`, version: 1, changeKind: 'registration', recordedAt: at, recordedBy: staff },
  postalCode: null, address: null, phone: null, registeredAt: at, registeredBy: staff,
  identityLinks: [], identityLinkHistory: [], versions: [], pendingCorrectionReview: false, visitInfoAvailable: false, lastVisitDate: null,
})

/** 相手を患者IDで探す要求の1つ。answer を呼ぶまで応答しない。 */
type Lookup = { readonly number: string; done: boolean; answer: (response?: Response) => Promise<void> }

function serve() {
  const links: Json[] = []
  const lookups: Lookup[] = []
  let holding = false
  const found = (results: readonly Person[]) => json({ results: results.map(identity), truncated: false })
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : {}
      if (url === '/api/patients/correction-reviews/count') return json({ count: 0 })
      if (url === '/api/patients/search') {
        if (body.patientNumber === undefined) return found(people.filter((p) => String(body.nameKanaExact).replaceAll(' ', '　') === p.nameKana && body.birthDate === p.birthDate))
        const number = String(body.patientNumber)
        const right = () => found(people.filter((p) => Number(p.patientNumber) === Number(number)))
        if (!holding) return right()
        return new Promise<Response>((resolve) => {
          const lookup: Lookup = {
            number,
            done: false,
            answer: async (response) => {
              lookup.done = true
              await act(async () => resolve(response ?? right()))
              await settle()
            },
          }
          lookups.push(lookup)
        })
      }
      const [, id, rest] = /^\/api\/patients\/([^/?]+)([^?]*)/.exec(url) ?? []
      if (method === 'POST' && rest === '/identity-links') {
        links.push({ patientId: id, ...body })
        return json({ linkId: 'l-1' }, 201)
      }
      const person = people.find((p) => p.patientId === id)
      if (method === 'GET' && rest === '' && person !== undefined) return json(detail(person))
      return json({}, 404)
    }),
  )
  const waiting = () => lookups.filter((l) => !l.done)
  return { links, lookups, waiting, hold: () => (holding = true) }
}
type Server = ReturnType<typeof serve>

const settle = () => act(async () => new Promise<void>((resolve) => setTimeout(resolve, 0)))
const session: Session = {
  userId: 'dev-clerk', displayName: '架空 事務', roles: ['clerk'], idleTimeoutSeconds: 600,
  permissions: ['patient.basic.read', 'patient.register', 'patient.register.view', 'patient.duplicate_flag', 'patient.duplicate_flag.view'],
}

const title = '同一人物の疑いの印を付ける'
const reason = '架空の理由：受付で別の診察券を出した'
const dialog = () => screen.getByRole('dialog', { name: title })
const field = () => within(dialog()).getByLabelText<HTMLInputElement>('相手の患者ID')
const addButton = () => within(dialog()).getByRole<HTMLButtonElement>('button', { name: '印を付ける' })
const type = (value: string) => fireEvent.change(field(), { target: { value } })
const showByEnter = () => fireEvent.keyDown(field(), { key: 'Enter' })
const showByButton = () => fireEvent.click(within(dialog()).getByRole('button', { name: '表示する' }))
const giveReason = () => fireEvent.change(within(dialog()).getByLabelText('理由*'), { target: { value: reason } })

async function openDialog() {
  fireEvent.click(await screen.findByRole('button', { name: title }))
  await screen.findByRole('dialog', { name: title })
  await settle()
}
/** 開いている患者の基本情報から、理由まで入れた窓を開く（印を付けられない理由が「相手」だけになるようにする）。 */
async function open(): Promise<Server> {
  const server = serve()
  render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
  fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: /患者を探す/ }))
  fireEvent.change(screen.getByLabelText('患者ID'), { target: { value: opened.patientNumber } })
  fireEvent.click(screen.getByRole('button', { name: '探す' }))
  fireEvent.keyDown(await screen.findByRole('row', { name: new RegExp(`患者ID ${no7(opened)}`) }), { key: 'Enter' })
  await screen.findByRole('heading', { name: new RegExp(`基本情報：${opened.name}`) })
  await openDialog()
  giveReason()
  server.hold()
  return server
}

/** 押せるかどうかによらず［印を付ける］を押し、印を付ける要求が出ないことを照らす（押せない理由の見せ方は決めない）。 */
async function expectCannotAdd(server: Server, when: string) {
  const typed = field().value
  fireEvent.click(addButton())
  await settle()
  expect(server.links, `${when}：印を付ける要求が出た（欄は「${typed}」）`).toEqual([])
  expect(screen.getByRole('dialog', { name: title })).toBeTruthy()
}
/** 今の欄の番号で［表示する］を押し直して応答を返し、その患者が相手に出て、その患者にだけ印が付くこと。 */
async function expectAddsAfterShowing(server: Server, partner: Person) {
  showByButton()
  await settle()
  const last = server.waiting().at(-1)
  expect(last?.number, '欄の番号で探していない').toBe(partner.patientNumber)
  await last?.answer()
  await expectAdds(server, partner)
}
async function expectAdds(server: Server, partner: Person) {
  expect(shownNumbers(), '相手の患者IDが窓に出ていない').toEqual([no7(partner)])
  expect(within(dialog()).getAllByText(partner.name.replace('　', ' ')).length).toBeGreaterThan(0)
  fireEvent.click(addButton())
  await screen.findByText(new RegExp(`同一人物の疑いの印を付けました（相手：患者ID ${no7(partner)}）`))
  expect(server.links).toEqual([{ patientId: opened.patientId, otherPatientId: partner.patientId, reason }])
}
/** 欄の番号の患者が相手に出ていれば、その患者に付く。出ていなければ印を付けられず、［表示する］を押し直せば付く（どちらの作りでもよい）。 */
async function expectOnlyAdds(server: Server, partner: Person) {
  if (shownNumbers()[0] === no7(partner)) return expectAdds(server, partner)
  await expectCannotAdd(server, '欄の番号の患者が相手に出ていない')
  await expectAddsAfterShowing(server, partner)
}
/** 並べた表の「相手」に出ている患者ID（表がなければ空）。 */
function shownNumbers(): string[] {
  const table = within(dialog()).queryByRole('table')
  if (table === null) return []
  const row = within(table).getAllByRole('row').find((r) => within(r).queryByRole('rowheader', { name: '患者ID' }) !== null)
  const cell = row === undefined ? undefined : within(row).getAllByRole('cell').at(-1)
  return cell === undefined ? [] : [(cell.textContent ?? '').replace(/\D/g, '')]
}

const retypes: readonly { how: string; retype: () => void }[] = [
  { how: '別の患者の番号（5679）に打ち直した', retype: () => type('5679') },
  { how: '1字を消した（123）', retype: () => type('123') },
  { how: '1字を足した（12345）', retype: () => type('12345') },
  { how: '空にした', retype: () => type('') },
  { how: '数字でない文字に打ち直した', retype: () => type('かくう') },
  {
    how: '「同じカナ・生年月日の患者」の別の1人を入れた',
    retype: () => fireEvent.click(within(dialog()).getByRole('button', { name: `患者ID ${no7(taro3)}（${taro3.name}）を入れる` })),
  },
]

describe('#1484 受入条件1・REQ-209-1（patients-ui.md 4.8）：相手の応答を待つ間に患者IDを打ち直したら、前の番号の患者に印を付けられない', () => {
  it.each(retypes)('【Pending】打ち直し方：「$how」。その後に前の番号（1234）の応答が届いても、［印を付ける］から要求が出ない', async ({ retype }) => {
    const server = await open()
    type('1234')
    showByEnter()
    await settle()
    expect(server.waiting().map((l) => l.number)).toEqual(['1234'])
    retype()
    const typed = field().value
    expect(typed).not.toBe('1234')
    await expectCannotAdd(server, '応答の前')
    await server.lookups[0].answer()
    expect(field().value, '打ち直した文字が消えた').toBe(typed)
    await expectCannotAdd(server, '応答の後')
  })

  it('【Pending】［表示する］をボタンで押した場合も同じ。打ち直した番号（5679）で［表示する］を押し直すと、その患者にだけ印が付く', async () => {
    const server = await open()
    type('1234')
    showByButton()
    await settle()
    type('5679')
    await server.lookups[0].answer()
    await expectCannotAdd(server, '前の番号の応答の後')
    await expectAddsAfterShowing(server, taro3)
  })

  it('【Pending】理由を後から入れても、欄の番号と違う患者には印が付かない', async () => {
    const server = await open()
    fireEvent.change(within(dialog()).getByLabelText('理由*'), { target: { value: '' } })
    type('1234')
    showByEnter()
    await settle()
    type('5679')
    await server.lookups[0].answer()
    giveReason()
    await expectCannotAdd(server, '理由を入れた後')
  })

  it('【Pending】1234 と 5679 を続けて表示し、5679・1234 の順に届いても、印が付くのは欄の番号（5679）の患者だけ', async () => {
    const server = await open()
    type('1234')
    showByEnter()
    await settle()
    type('5679')
    showByEnter()
    await settle()
    // 待つ間の2つ目の［表示する］を受けない作りでもよい（そのときは、下で押し直して確かめる）
    for (const lookup of server.waiting().reverse()) await lookup.answer()
    await expectOnlyAdds(server, taro3)
  })

  it('【回帰】1234 と 5679 を続けて表示した：どちらも届く前は印を付けられない。1234・5679 の順に両方届いた後に付くのは、5679 の患者だけ', async () => {
    const server = await open()
    type('1234')
    showByEnter()
    await settle()
    type('5679')
    await expectCannotAdd(server, 'どちらも届く前')
    showByEnter()
    await settle()
    await expectCannotAdd(server, 'どちらも届く前（2つ目を頼んだ後）')
    for (const lookup of server.waiting()) await lookup.answer()
    await expectOnlyAdds(server, taro3)
  })

  it('【Pending】1234 と 5679 を続けて表示し、先に頼んだ 1234 だけが届いた時点で、1234 の患者に印を付けられない', async () => {
    const server = await open()
    type('1234')
    showByEnter()
    await settle()
    type('5679')
    showByEnter()
    await settle()
    await server.lookups[0].answer()
    await expectCannotAdd(server, '1234 だけが届いた後')
  })

  it('【Pending】打ち直した後に、前の番号の「見つかりません」が届いても、打ち直した番号の答えとして出さない', async () => {
    const server = await open()
    type('12')
    showByEnter()
    await settle()
    type('5679')
    await server.lookups[0].answer()
    expect(within(dialog()).queryByText(/この患者IDの患者は見つかりません/), '5679 の欄に、12 の答えが出た').toBeNull()
    await expectAddsAfterShowing(server, taro3)
  })

  it('【回帰】窓を閉じて開き直した後に、前の窓で頼んだ相手の応答が届いても、相手に出ず、印を付けられない', async () => {
    const server = await open()
    type('1234')
    showByEnter()
    await settle()
    fireEvent.click(within(dialog()).getByRole('button', { name: 'やめる' }))
    await openDialog()
    giveReason()
    await server.lookups[0].answer()
    expect(shownNumbers()).toEqual([])
    await expectCannotAdd(server, '開き直した窓に、前の窓の応答が届いた後')
  })
})

describe('#1484 受入条件1・REQ-209-1：打ち直していなければ、今までどおり印を付けられる', () => {
  it('【回帰】打ち直さずに応答を待てば、表示した患者に印が付く', async () => {
    const server = await open()
    type('1234')
    await expectAddsAfterShowing(server, taro2)
  })

  it('【回帰】相手を表示した後に打ち直すと、印を付けられない。元の番号に戻して表示し直せば付く', async () => {
    const server = await open()
    type('1234')
    showByEnter()
    await settle()
    await server.lookups[0].answer()
    expect(shownNumbers()).toEqual([no7(taro2)])
    type('5679')
    await expectCannotAdd(server, '表示した後に打ち直した')
    type('1234')
    await expectAddsAfterShowing(server, taro2)
  })

  it('【回帰】応答を待つ間に 5679 と打って 1234 に戻した：1234 の患者のほかに印が付くことはない', async () => {
    const server = await open()
    type('1234')
    showByEnter()
    await settle()
    type('5679')
    type('1234')
    await server.lookups[0].answer()
    // 欄は頼んだ番号と同じなので、相手を出しても、［表示する］からやり直させてもよい
    await expectOnlyAdds(server, taro2)
  })
})

describe('#1484 受入条件1・REQ-209-1（順番を変えても成り立つ）', () => {
  it.each([1484, 1476, 20261230])('【Pending】打つ・表示する・応答が届く、をどの順で行っても、印を付けられるのは欄の番号の患者だけ（乱数の種 %i）', async (seed) => {
    const server = await open()
    let state = seed
    const random = (n: number) => {
      state = (Math.imul(state, 1103515245) + 12345) >>> 0
      return (state >>> 16) % n
    }
    const ops: string[] = []
    let addable = 0
    let stale = 0
    for (let i = 0; i < 60; i++) {
      const op = random(3)
      if (op === 0) {
        const p = others[random(others.length)]
        ops.push(`打つ:${p.patientNumber}`)
        type(p.patientNumber)
      } else if (op === 1) {
        ops.push('表示する')
        if (field().value !== '') showByEnter()
      } else {
        const waiting = server.waiting()
        if (waiting.length === 0) continue
        const lookup = waiting[random(waiting.length)]
        ops.push(`届く:${lookup.number}`)
        if (lookup.number !== field().value) stale++
        await lookup.answer()
      }
      await settle()
      const button = addButton()
      if (button.disabled || button.getAttribute('aria-disabled') === 'true') continue
      addable++
      expect(shownNumbers(), `種 ${seed}、操作 ${ops.join(' → ')}：欄（${field().value}）と違う患者に印を付けられる`).toEqual([field().value.padStart(7, '0')])
    }
    // 名乗った場面を1回以上通ったこと（通らずに成り立ったことにしない）
    expect([addable > 0, stale > 0], `種 ${seed}：印を付けられた回数 ${addable}、欄と違う番号の応答が届いた回数 ${stale}`).toEqual([true, true])
    // 最後に、欄の番号で表示し直した相手にだけ付く
    for (const lookup of server.waiting()) await lookup.answer()
    type('')
    type(taro3.patientNumber)
    await expectAddsAfterShowing(server, taro3)
  })
})
