// #1475（リスクA）の受入テスト（実装前。テスト担当）の受入条件2：処方の薬の欄と同じ形の「病名」の欄（付ける・訂正）でも、
// 候補から選んでいない文字が残っている間は確定へ進めない（チケットのコメントの【画面の設計】2節・3節）。処方は prescriptions/drugText.acceptance.test.tsx。
// 守りたいこと：欄に見えている病名・確かめの窓に出る病名・確定の要求の病名が、いつも同じ。打っただけの文字を、マスタにない病名としても付けない（HZ-128）。
// 確かめていないこと（画面の設計 4節の表で開発担当の受け持ち）：打っただけの文字を「入れかけの病名」に数えて、閉じる・離れる前に知らせること。
// 偽のサーバーの応答の形は diseases.test.tsx と同じ。架空の患者・架空のマスタだけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { PatientDetail } from '../patients/api'
import { DiseasePanel } from './DiseasePanel'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })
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
/** 1つの病名だけが候補に出る文字と、どの候補も出ない文字。 */
const onlyA = '架空の糖'
const onlyB = '架空の圧'
const noHit = '打っただけの病名'
const uncoded = '架空の自由記述の病名'

/** 今の病名の行（病名A、開始日 2026/10/09）。 */
const row = (versionNumber = 1): Json => ({
  diseaseId: 'dz-1', versionId: `v-${versionNumber}`, versionNumber, changeKind: 'added', correctionReason: null, name: { coded: true, ...A }, modifiers: [], displayName: A.name,
  startedOn: '2026-10-09', suspected: false, primary: false, outcome: 'none', outcomeOn: null, finalizedBy: { staffId: 'd-1', displayName: '架空 一郎' }, finalizedAt: '2026-10-09T01:12:00Z',
  encounterId: 'e-0', availability: 'ok', changedInThisEncounter: false, lastCorrectedVersionNumber: null,
})

type Post = { url: string; body: Json }
function serve(current: () => Json[], reply?: () => Response | undefined) {
  const posts: Post[] = []
  const searches: string[] = []
  /** 次の検索1つの答えを差し替える。 */
  const next: { search: ((go: () => Response) => Response | Promise<Response>) | null } = { search: null }
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      if ((init?.method ?? 'GET') === 'POST') {
        posts.push({ url, body: JSON.parse(String(init?.body)) as Json })
        return reply?.() ?? json({ diseaseId: 'dz-new', versionId: 'v-new', versionNumber: 1, finalizedAt: '2026-12-10T01:40:00Z' }, 201)
      }
      if (url === '/api/encounters/e-1/diseases') return json({ encounterId: 'e-1', patientId: 'p-1', current: current() })
      if (url.startsWith('/api/order-masters/diseases?')) {
        const q = new URL(url, 'http://localhost').searchParams.get('q') ?? ''
        searches.push(q)
        const go = () => json({ items: [A, B].filter((d) => d.name.includes(q)) })
        const { search } = next
        next.search = null
        return search === null ? go() : search(go)
      }
      return json({ type: 'about:blank', status: 404 }, 404)
    }),
  )
  return { posts, searches, next }
}

const box = () => screen.getByRole<HTMLInputElement>('combobox', { name: '病名' })
const form = () => box().closest('section') as HTMLElement
const text = () => (form().textContent ?? '').replace(/\s+/g, '')
const toConfirm = () => within(form()).getByRole<HTMLButtonElement>('button', { name: '内容を確かめて確定する' })
const type = (value: string) => fireEvent.change(box(), { target: { value } })
const option = (name: string) => within(form()).queryByRole('option', { name: new RegExp(`^${name}`) })
const button = (name: string) => within(form()).getByRole<HTMLButtonElement>('button', { name })
const pause = (ms: number) => act(async () => void (await new Promise((r) => setTimeout(r, ms))))
async function choose(name: string, q: string, how: 'Enter で選ぶ' | '押す' = '押す') {
  type(q)
  await waitFor(() => expect(option(name)).not.toBeNull())
  if (how === '押す') fireEvent.click(option(name)!)
  else fireEvent.keyDown(box(), { key: 'Enter' })
}

const REASON = '確定できない理由：病名を候補から選んでいません'
const keeps = (name: string) => `候補から選んでいません。今の病名は「${name}」のままです。`
const RESTORE = '元の病名に戻す'
const ERASE = '打った文字を消す'

async function expectStopped(posts: Post[]) {
  expect(toConfirm().disabled, '確定へ進むボタンが押せる').toBe(true)
  expect(text()).toContain(REASON)
  expect(text(), '「病名を選んでください」の代わりに出す').not.toContain('病名を選んでください')
  fireEvent.click(toConfirm())
  await pause(20)
  expect(screen.queryByRole('dialog')).toBeNull()
  expect(posts).toEqual([])
}
function expectClear() {
  expect(text()).not.toContain('候補から選んでいません')
  expect(text()).not.toContain('病名の欄が空です')
  expect(within(form()).queryByRole('button', { name: RESTORE })).toBeNull()
  expect(within(form()).queryByRole('button', { name: ERASE })).toBeNull()
}

// ---- 場面：そのまま確定できるところまで入れた段（付ける・マスタにない病名を付ける・訂正） ----

type Scene = { readonly name: string; readonly now: string; readonly sent: Json; readonly fill: () => Promise<void> }
async function openAdd() {
  const add = await screen.findByRole('button', { name: '病名を付ける' })
  await waitFor(() => expect(add.hasAttribute('disabled')).toBe(false))
  fireEvent.click(add)
}
const add: Scene = {
  name: '付ける', now: A.name, sent: { coded: true, releaseId: A.releaseId, code: A.code },
  fill: async () => {
    await openAdd()
    await choose(A.name, onlyA)
  },
}
const free: Scene = {
  name: 'マスタにない病名を選んだ後', now: uncoded, sent: { coded: false, text: uncoded },
  fill: async () => {
    await openAdd()
    await choose('「架空の自由記述の病名」をマスタにない病名として付ける', uncoded)
  },
}
const correct: Scene = {
  name: '訂正', now: A.name, sent: { coded: true, releaseId: A.releaseId, code: A.code },
  fill: async () => {
    fireEvent.click(await screen.findByRole('button', { name: '訂正する' }))
    fireEvent.change(screen.getByLabelText('開始日'), { target: { value: '2026-10-01' } })
    fireEvent.change(screen.getByLabelText('訂正の理由'), { target: { value: '架空の理由：開始日の誤り' } })
  },
}

function show() {
  render(
    <DiseasePanel
      encounterId="e-1" patient={patient} encounterStatus="in_examination" serviceDate="2026-12-10" encounterLine="本日 09:02 受付　内科" accessReason={null}
      onSummary={() => undefined} onDirtyChange={() => undefined}
    />,
  )
}
async function start(scene: Scene) {
  const s = serve(() => (scene === correct ? [row()] : []))
  show()
  await scene.fill()
  await pause(20) // 段を開いたときのフォーカス（段の見出しへ）が済むのを待つ
  expect(box().value).toBe(scene.now)
  expect(toConfirm().disabled, '打ち替える前は確定へ進める').toBe(false)
  return s
}
/** 窓を開いて確定し、欄・窓・確定の要求の病名が同じことを照らす。 */
async function finalizeAs(posts: Post[], name: string, sent: Json) {
  expect(box().value.trim()).toBe(name)
  fireEvent.click(toConfirm())
  const d = screen.getByRole('dialog')
  expect(d.textContent).toContain(name)
  fireEvent.click(within(d).getByRole('button', { name: '確定する' }))
  await waitFor(() => expect(posts).toHaveLength(1))
  await pause(20)
  expect(posts.map((p) => [p.body.patientId, (p.body.disease as Json).name])).toEqual([['p-1', sent]])
}

describe.each([add, free, correct])('#1475 受入条件2・受入条件1（病名：$name）：選んでいない文字がある間は確定へ進めない', (scene) => {
  it('打ち替えて欄を離れる：打った文字を残したまま、印・理由・［元の病名に戻す］が出て、確定の窓が開かない', async () => {
    const { posts } = await start(scene)
    type(noHit)
    expect(toConfirm().disabled, '打った直後に確定へ進める').toBe(true)
    fireEvent.blur(box())
    await waitFor(() => expect(text()).toContain('該当する病名はありません'))
    expect(box().value).toBe(noHit)
    expect(text()).toContain(keeps(scene.now))
    button(RESTORE)
    const described = (box().getAttribute('aria-describedby') ?? '').split(/\s+/).map((id) => document.getElementById(id)?.textContent?.replace(/\s+/g, '')).join('')
    expect(described).toContain(keeps(scene.now))
    await expectStopped(posts)
  })

  it('文字を全部消したときも、確定へ進めない（「病名の欄が空です」と今の病名を出す）', async () => {
    const { posts } = await start(scene)
    type('')
    expect(text()).toContain(`病名の欄が空です。今の病名は「${scene.now}」のままです。`)
    await expectStopped(posts)
    fireEvent.click(button(RESTORE))
    await finalizeAs(posts, scene.now, scene.sent)
  })

  it.each(['Enter で選ぶ', '押す'] as const)('候補を%sと印と理由が消え、欄・窓・確定の要求が、選んだ病名で同じ', async (how) => {
    const { posts } = await start(scene)
    type(noHit)
    await expectStopped(posts)
    await choose(B.name, onlyB, how)
    expectClear()
    await finalizeAs(posts, B.name, { coded: true, releaseId: B.releaseId, code: B.code })
  })

  const ways: [string, () => void][] = [
    ['［元の病名に戻す］を押す', () => fireEvent.click(button(RESTORE))],
    ['Esc を押す', () => fireEvent.keyDown(box(), { key: 'Escape' })],
    ['元の病名を打ち直す（前後の空白だけの違いは同じ）', () => type(`${scene.now}　`)],
  ]
  it.each(ways)('%s：元の病名に戻り、フォーカスは病名の欄で、元の病名で確定できる', async (_, back) => {
    const { posts } = await start(scene)
    box().focus()
    type(onlyB)
    await waitFor(() => expect(option(B.name)).not.toBeNull())
    await expectStopped(posts)
    back()
    expectClear()
    expect(document.activeElement).toBe(box())
    await finalizeAs(posts, scene.now, scene.sent)
  })
})

describe('#1475 受入条件2：まだ病名を選んでいない段・変換の途中・遅れて届く候補', () => {
  it('まだ選んでいない段で打っただけ：「病名はまだ空です」と出て止まり、マスタにない病名としても付かない（HZ-128 のうち、打っただけでは付けないことだけ）。［打った文字を消す］で空に戻る', async () => {
    const { posts } = serve(() => [])
    show()
    await openAdd()
    expect(text()).toContain('確定できない理由：病名を選んでください')
    type(noHit)
    expect(text()).toContain('候補から選んでいません。病名はまだ空です。')
    expect(within(form()).queryByRole('button', { name: RESTORE })).toBeNull()
    await waitFor(() => expect(text()).toContain('該当する病名はありません'))
    fireEvent.keyDown(box(), { key: 'Enter' })
    fireEvent.blur(box())
    await expectStopped(posts)
    fireEvent.click(button(ERASE))
    expect(box().value).toBe('')
    expect(document.activeElement).toBe(box())
    expectClear()
    expect(text()).toContain('確定できない理由：病名を選んでください')
  })

  it('日本語の変換の途中：止まったままで、変換の Enter では選ばず、変換の Esc では戻さない。変換を終えた Enter で選べる', async () => {
    const { posts } = await start(add)
    fireEvent.compositionStart(box())
    type(onlyB)
    await waitFor(() => expect(option(B.name)).not.toBeNull())
    fireEvent.keyDown(box(), { key: 'Enter', isComposing: true })
    fireEvent.keyDown(box(), { key: 'Escape', isComposing: true })
    fireEvent.compositionEnd(box())
    expect(box().value).toBe(onlyB)
    await expectStopped(posts)
    fireEvent.keyDown(box(), { key: 'Enter' })
    expectClear()
    await finalizeAs(posts, B.name, { coded: true, releaseId: B.releaseId, code: B.code })
  })

  it.each(['［元の病名に戻す］', 'Esc'])('候補を待つ間に%sで戻した後、遅れて届いた候補は出さず、Enter でも病名が替わらない', async (how) => {
    const { posts, searches, next } = await start(add)
    const before = searches.length
    let send: () => void = () => undefined
    next.search = (go) => new Promise<Response>((resolve) => (send = () => resolve(go())))
    type(onlyB)
    await waitFor(() => expect(searches).toHaveLength(before + 1))
    if (how === 'Esc') fireEvent.keyDown(box(), { key: 'Escape' })
    else fireEvent.click(button(RESTORE))
    send()
    await pause(300)
    expect(within(form()).queryAllByRole('option')).toEqual([])
    fireEvent.keyDown(box(), { key: 'Enter' })
    await finalizeAs(posts, add.now, add.sent)
  })

  it('打ち直した直後と応答を待つ間に、前の文字の候補は出ず、Enter でも選ばれない。探すのに失敗したら「病名を探せませんでした」と出し、「該当する病名はありません」と書かない', async () => {
    const { posts, next } = await start(add)
    type(onlyB)
    await waitFor(() => expect(option(B.name)).not.toBeNull())
    let fail: () => void = () => undefined
    next.search = () => new Promise<Response>((resolve) => (fail = () => resolve(json({ type: 'about:blank', status: 500 }, 500))))
    type(noHit)
    expect(option(B.name)).toBeNull()
    fireEvent.keyDown(box(), { key: 'Enter' })
    await pause(300)
    expect(option(B.name)).toBeNull()
    fireEvent.keyDown(box(), { key: 'Enter' })
    expect(box().value).toBe(noHit)
    fail()
    await waitFor(() => expect(text()).toContain('病名を探せませんでした'))
    expect(text()).not.toContain('該当する病名はありません')
    await expectStopped(posts)
  })
})

describe('#1475 受入条件2：段の中の「選び直す」では打った文字も消し、「やり直す」では残して止める', () => {
  it('［マスタから選び直す］：打った文字が残らず、欄は空で「病名を選んでください」に戻る', async () => {
    const { posts } = await start(free)
    type(noHit)
    await expectStopped(posts)
    fireEvent.click(button('マスタから選び直す'))
    expect(box().value).toBe('')
    expectClear()
    expect(text()).toContain('確定できない理由：病名を選んでください')
    expect(toConfirm().disabled).toBe(true)
  })

  it('409（別の画面で変えられた）の後に打ち替えて［今の版をもとにやり直す］：打った文字と印を残して止まり、元の病名の確定の窓を開かない。［元の病名に戻す］の後は、今の版の訂正として確定できる', async () => {
    let version = 1
    const { posts } = serve(
      () => [row(version)],
      () => {
        if (version > 1) return undefined
        version = 2
        return json({ type: 'urn:zero:problem:disease-version-conflict', title: 't', status: 409, currentVersionId: 'v-2', currentVersionNumber: 2 }, 409)
      },
    )
    show()
    await correct.fill()
    fireEvent.click(toConfirm())
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: '確定する' }))
    const redo = await screen.findByRole('button', { name: '今の版をもとにやり直す' })
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    type(noHit)
    expect(text()).toContain(keeps(A.name))
    expect(toConfirm().disabled).toBe(true)
    fireEvent.click(redo)
    await pause(20)
    expect(screen.queryByRole('dialog'), '元の病名の確定の窓が開いた').toBeNull()
    expect(box().value, '打った文字が知らせなしに消えた').toBe(noHit)
    expect(text()).toContain(keeps(A.name))
    expect(text()).toContain(REASON)
    expect(toConfirm().disabled, '確定へ進むボタンが押せる').toBe(true)
    fireEvent.click(toConfirm())
    await pause(20)
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(posts, '確定の要求が、409 になった1件より増えた').toHaveLength(1)

    fireEvent.click(button(RESTORE))
    expect(box().value).toBe(A.name)
    expectClear()
    fireEvent.click(toConfirm())
    const d = screen.getByRole('dialog')
    expect(d.textContent).toContain(A.name)
    fireEvent.click(within(d).getByRole('button', { name: '確定する' }))
    await waitFor(() => expect(posts).toHaveLength(2))
    await pause(20)
    expect(posts).toHaveLength(2)
    expect(posts[1].body.patientId).toBe('p-1')
    expect(posts[1].body.disease).toMatchObject({ name: correct.sent, startedOn: '2026-10-01' })
    expect(posts[1].body.expectedVersionId).toBe('v-2')
  })
})
