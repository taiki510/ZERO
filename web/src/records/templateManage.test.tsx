// 画面 TP「記録のテンプレート」の試験（#547。docs/specs/record-templates.md 14.6・14.7節）。偽の API の形は 7.2節。架空の文だけを使う。
import { cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { TemplateManageScreen } from './TemplateManageScreen'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

type Json = Record<string, unknown>
const reply = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string) => reply({ type: `urn:zero:problem:${type}`, title: 'x', status }, status)

const row = (id: string, name: string, over: Json = {}): Json => ({ templateId: id, scope: 'own', target: 'physician_soap', name, displayOrder: 1, active: true, revision: 1, ...over })
const items = [{ section: 'subjective', kind: 'choice', body: null, label: '喫煙', selection: 'single', choices: ['なし', 'あり'], unit: null, decimalPlaces: null }]

function serve(options: { list?: Json[]; post?: ((body: Json) => Response | Promise<Response>)[]; put?: ((body: Json) => Response)[] } = {}) {
  const rows = options.list ?? [row('t-1', '定期受診（架空）'), row('t-2', '検査の説明（架空）'), row('t-3', '共通の型（架空）', { scope: 'tenant' })]
  const sent: { method: string; body: Json }[] = []
  let revision = 1
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : {}
      if (method !== 'GET') sent.push({ method, body })
      if (method === 'POST') {
        const next = options.post?.shift()
        if (next !== undefined) return next(body)
        rows.push(row('t-new', String(body.name)))
        return reply({ templateId: 't-new', revision: 1 }, 201)
      }
      if (method === 'PUT') {
        const next = options.put?.shift()
        if (next !== undefined) return next(body)
        revision++
        return reply({ templateId: 't-1', revision })
      }
      if (url === '/api/record-templates?target=physician_soap&includeInactive=true') return reply({ templates: rows })
      const id = /^\/api\/record-templates\/(t-[a-z0-9]+)$/.exec(url)?.[1]
      const found = rows.find((r) => r.templateId === id)
      if (found !== undefined) return reply({ ...found, revision, items })
      return new Response('', { status: 404 })
    }),
  )
  return { sent }
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

async function open() {
  const onDirty = vi.fn()
  render(<TemplateManageScreen physician preinterview={false} onDirtyChange={onDirty} />)
  await screen.findByRole('textbox', { name: '名前' })
  return onDirty
}
const name = () => screen.getByRole<HTMLInputElement>('textbox', { name: '名前' })
const saveButton = () => screen.getByRole('button', { name: 'テンプレートを保存する' })
const items1 = () => within(screen.getByRole('group', { name: '項目 1' }))

describe('REQ-304・#547：自分のテンプレートの管理', () => {
  it('自分のものだけを一覧に出し、案内の3行をいつも出す。直して保存すると、読んだ版を付けて送る', async () => {
    const { sent } = serve()
    const onDirty = await open()
    expect(screen.queryByText('共通の型（架空）')).toBeNull()
    expect(screen.getByText(/患者の氏名・患者ID や、実際の記録の文を書かないでください。/)).toBeTruthy()
    expect(screen.getByText(/決まった文でなく、選択肢の項目にしてください。/)).toBeTruthy()
    expect(screen.getByText(/予診の測定値と検査の値は、診察画面の［O欄に引用］で入れてください。/)).toBeTruthy()
    expect(name().value).toBe('定期受診（架空）')
    fireEvent.change(name(), { target: { value: '定期受診2（架空）' } })
    expect(onDirty).toHaveBeenLastCalledWith(true)
    fireEvent.click(saveButton())
    await screen.findByText(/^保存しました（/)
    expect(sent).toEqual([{ method: 'PUT', body: { name: '定期受診2（架空）', displayOrder: 1, active: true, expectedRevision: 1, items: [{ section: 'subjective', kind: 'choice', label: '喫煙', selection: 'single', choices: ['なし', 'あり'] }] } }])
  })

  it('新しく作る：誤りは送る前に欄の下に出し、通信に失敗した送り直しは同じ requestId', async () => {
    const { sent } = serve({ post: [() => Promise.reject(new TypeError('network'))] })
    await open()
    fireEvent.click(screen.getByRole('button', { name: '新しいテンプレートを作る' }))
    fireEvent.click(saveButton())
    expect(screen.getByText('名前を入れてください。')).toBeTruthy()
    expect(sent).toEqual([])
    fireEvent.change(name(), { target: { value: '新しい型（架空）' } })
    fireEvent.click(screen.getByRole('button', { name: '数値の項目を足す' }))
    fireEvent.change(items1().getByRole('textbox', { name: '見出し' }), { target: { value: '歩数' } })
    fireEvent.click(saveButton())
    expect(screen.getByText('単位を選んでください。')).toBeTruthy()
    fireEvent.change(items1().getByRole('combobox', { name: '単位' }), { target: { value: '{steps}/d' } })
    fireEvent.click(saveButton())
    await screen.findByText(/保存できたかどうか確かめられませんでした。/)
    fireEvent.click(saveButton())
    await screen.findByText(/^保存しました（/)
    expect(sent).toHaveLength(2)
    expect(sent[1].body).toEqual(sent[0].body)
    expect(sent[0].body.target).toBe('physician_soap')
  })

  it('版の衝突では入力を残し、保存されている内容を見比べてから送る。同じ名前は名前の欄の下に出す', async () => {
    const { sent } = serve({ put: [() => problem(409, 'record-template-revision-conflict'), () => problem(409, 'record-template-name-in-use')] })
    await open()
    fireEvent.change(name(), { target: { value: '直した型（架空）' } })
    fireEvent.click(saveButton())
    await screen.findByText(/別の画面で先に保存されています。入力は残っています。/)
    expect(name().value).toBe('直した型（架空）')
    fireEvent.click(screen.getByRole('button', { name: '保存されている内容を見る' }))
    await screen.findByRole('region', { name: '保存されている内容' })
    fireEvent.click(screen.getByRole('button', { name: 'この入力で保存する' }))
    await screen.findByText('同じ名前のテンプレートがあります。別の名前を入れてください。')
    expect(sent).toHaveLength(2)
    expect(name().value).toBe('直した型（架空）')
  })

  it('UI-7-6：保存できた・通信の失敗・衝突・直し始めるの後、フォーカスは body でなく次の操作にある', async () => {
    serve({ put: [() => reply({ templateId: 't-1', revision: 2 }), () => problem(409, 'record-template-revision-conflict'), () => problem(409, 'record-template-revision-conflict')] })
    await open()
    fireEvent.change(name(), { target: { value: '直した型（架空）' } })
    fireEvent.click(saveButton())
    await screen.findByText(/^保存しました（/)
    await waitFor(() => expect(document.activeElement).toBe(saveButton()))

    fireEvent.change(name(), { target: { value: '直した型2（架空）' } })
    fireEvent.click(saveButton())
    const view = await screen.findByRole('button', { name: '保存されている内容を見る' })
    await waitFor(() => expect(document.activeElement).toBe(view))

    fireEvent.click(view)
    const heading = await screen.findByRole('heading', { name: '保存されている内容' })
    await waitFor(() => expect(document.activeElement).toBe(heading))
    // ［見る］は同じ要素のまま残る。続けて押しても、入力は変わらない。
    expect(screen.getByRole('button', { name: '保存されている内容を見る' })).toBe(view)
    fireEvent.click(view)
    expect(name().value).toBe('直した型2（架空）')

    fireEvent.click(screen.getByRole('button', { name: '保存されている内容で直し始める' }))
    await waitFor(() => expect(document.activeElement).toBe(name()))
  })

  it('UI-7-6：通信に失敗した後、フォーカスは［テンプレートを保存する］にある', async () => {
    serve({ put: [() => { throw new TypeError('network') }] })
    await open()
    fireEvent.change(name(), { target: { value: '直した型（架空）' } })
    fireEvent.click(saveButton())
    await screen.findByText(/保存できたかどうか確かめられませんでした。/)
    await waitFor(() => expect(document.activeElement).toBe(saveButton()))
  })

  it('保存していない入力があるまま別の行を選ぶと確かめる', async () => {
    serve()
    await open()
    fireEvent.change(name(), { target: { value: '直しかけ（架空）' } })
    fireEvent.click(screen.getByRole('row', { name: '検査の説明（架空）' }))
    const dialog = within(screen.getByRole('dialog'))
    expect(dialog.getByText('保存していない入力があります。入力を捨てて「検査の説明（架空）」を開きますか。')).toBeTruthy()
    fireEvent.click(dialog.getByRole('button', { name: 'この画面に残る' }))
    expect(name().value).toBe('直しかけ（架空）')
    fireEvent.click(screen.getByRole('row', { name: '検査の説明（架空）' }))
    fireEvent.click(screen.getByRole('button', { name: '入力を捨てて開く' }))
    await waitFor(() => expect(name().value).toBe('検査の説明（架空）'))
  })

  it('1件もなければ、その旨と案内だけを出し、保存は押せない', async () => {
    serve({ list: [] })
    render(<TemplateManageScreen physician preinterview={false} onDirtyChange={() => undefined} />)
    expect(await screen.findByText('自分のテンプレートはまだありません。')).toBeTruthy()
    expect(screen.queryByRole('textbox', { name: '名前' })).toBeNull()
    expect(screen.getByText(/患者の氏名・患者ID や/)).toBeTruthy()
    expect((saveButton() as HTMLButtonElement).disabled).toBe(true)
  })
})

describe('REQ-304・#993：予診の聞き取りのテンプレートの管理（TV-17 の出し分け）', () => {
  const soapUrl = '/api/record-templates?target=physician_soap&includeInactive=true'
  const interviewUrl = '/api/record-templates?target=preinterview_interview&includeInactive=true'
  const interviewItems = [{ section: 'interview', kind: 'text', body: '足の状態を聞いた（架空）', label: null, selection: null, choices: [], unit: null, decimalPlaces: null }]

  function serveBoth(options: { interviewStatus?: number; calls?: string[] } = {}) {
    const posts: Json[] = []
    const interviewRows: Json[] = [row('t-9', '予診の型（架空）', { target: 'preinterview_interview' })]
    vi.stubGlobal(
      'fetch',
      vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input)
        options.calls?.push(url)
        if (init?.method === 'POST') {
          const body = JSON.parse(String(init.body)) as Json
          posts.push(body)
          interviewRows.push(row('t-new', String(body.name), { target: 'preinterview_interview' }))
          return reply({ templateId: 't-new', revision: 1 }, 201)
        }
        if (url === soapUrl) return reply({ templates: [row('t-1', '定期受診（架空）')] })
        if (url === interviewUrl) return options.interviewStatus === undefined ? reply({ templates: interviewRows }) : new Response('', { status: options.interviewStatus })
        if (url === '/api/record-templates/t-1') return reply({ ...row('t-1', '定期受診（架空）'), items })
        return reply({ ...row(url.split('/').pop()!, '予診の型（架空）'), items: interviewItems })
      }),
    )
    return { posts }
  }
  const screenFor = (physician: boolean) => render(<TemplateManageScreen physician={physician} preinterview onDirtyChange={() => undefined} />)

  it('医師：一覧に使う場所の列を出し、医師の記録・予診の順に並べる。新しく作るときは使う場所を選ぶまで項目を足せず、項目を足すと変えられない', async () => {
    const { posts } = serveBoth()
    screenFor(true)
    await screen.findByRole('textbox', { name: '名前' })
    const rows = within(screen.getByRole('table', { name: '自分のテンプレート' })).getAllByRole('row').slice(1)
    expect(rows.map((r) => r.textContent?.replace('選択中', ''))).toEqual(['定期受診（架空）医師の記録使う', '予診の型（架空）予診使う'])

    fireEvent.click(screen.getByRole('button', { name: '新しいテンプレートを作る' }))
    const select = screen.getByRole<HTMLSelectElement>('combobox', { name: '使う場所' })
    await waitFor(() => expect(document.activeElement).toBe(select))
    expect(select.value).toBe('')
    const add = () => screen.getByRole<HTMLButtonElement>('button', { name: '決まった文を足す' })
    expect(add().disabled).toBe(true)
    expect(screen.getByText('使う場所を選ぶと、項目を足せます。')).toBeTruthy()
    fireEvent.change(name(), { target: { value: '予診の型2（架空）' } })
    fireEvent.click(saveButton())
    expect(screen.getByText('使う場所を選んでください。')).toBeTruthy()
    expect(posts).toEqual([])

    fireEvent.change(select, { target: { value: 'preinterview_interview' } })
    fireEvent.click(add())
    expect(select.disabled).toBe(true)
    expect(screen.getByText('使う場所を変えるときは、項目をすべて外してください。')).toBeTruthy()
    expect(screen.queryByRole('combobox', { name: '入れる欄' })).toBeNull()
    expect(screen.getByRole('checkbox', { name: '予診で使う' })).toBeTruthy()
    expect(screen.getByText('血圧・体重などの測定値は、テンプレートに入れず、予診の測定値の欄に入れてください。')).toBeTruthy()
    fireEvent.change(items1().getByRole('textbox', { name: '文' }), { target: { value: '足の状態を聞いた（架空）' } })
    fireEvent.click(saveButton())
    await screen.findByText(/^保存しました（/)
    expect(posts).toHaveLength(1)
    expect(posts[0]).toMatchObject({ target: 'preinterview_interview', items: [{ section: 'interview', kind: 'text', body: '足の状態を聞いた（架空）' }] })
  })

  it('看護師：予診の聞き取りだけを読み、使う場所は選ばせず列も出さない', async () => {
    const calls: string[] = []
    serveBoth({ calls })
    screenFor(false)
    await screen.findByRole('textbox', { name: '名前' })
    expect(calls).not.toContain(soapUrl)
    expect(screen.getByText(/使う場所：予診の聞き取り/)).toBeTruthy()
    expect(screen.queryByRole('columnheader', { name: '使う場所' })).toBeNull()
    fireEvent.click(screen.getByRole('button', { name: '新しいテンプレートを作る' }))
    expect(screen.queryByRole('combobox', { name: '使う場所' })).toBeNull()
    expect(screen.getByRole<HTMLButtonElement>('button', { name: '決まった文を足す' }).disabled).toBe(false)
  })

  it('片方の使う場所の一覧が読めないときは、読めた分だけを出さず、失敗にする（UI-6-10）', async () => {
    serveBoth({ interviewStatus: 500 })
    screenFor(true)
    expect(await screen.findByText('テンプレートの一覧を読み込めませんでした。')).toBeTruthy()
    expect(screen.queryByText('定期受診（架空）')).toBeNull()
  })
})
