// 画面「医療機関のテンプレート」の試験と、画面 TP の申し送りの直し（#992。docs/specs/record-templates.md 14.12 の TV-20・22・23・25・27）。
// 偽の API の項目名と符号はサーバー（RecordTemplatesEndpoints.cs）から写した。架空の文だけを使う。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { TemplateManageScreen } from './TemplateManageScreen'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

type Json = Record<string, unknown>
const reply = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (type: string, status = 409) => reply({ type: `urn:zero:problem:${type}`, title: 'x', status }, status)

const admin = '/api/admin/record-templates'
const row = (id: string, target: string, name: string, over: Json = {}): Json => ({ templateId: id, scope: 'tenant', target, name, displayOrder: 1, active: true, revision: 1, ...over })
const itemsOf = (target: string) => [
  { section: target === 'preinterview_interview' ? 'interview' : 'subjective', kind: 'text', body: '架空の文', label: null, selection: null, choices: [], unit: null, decimalPlaces: null },
]

type Call = { method: string; url: string; body: Json }

function serve(
  options: {
    list?: Json[]
    post?: ((body: Json) => Response | Promise<Response>)[]
    put?: ((body: Json) => Response | Promise<Response>)[]
    /** 一覧の2回目以降の読みを失敗させる。 */
    listFailsAfterFirst?: boolean
    /** 中身の読みの n 回目（1から）を差し替える。 */
    detail?: (n: number) => Promise<Response> | undefined
  } = {},
) {
  // API の順（使う場所の符号の順）。画面は医師・栄養指導・予診の順にまとめ直す。
  const rows = options.list ?? [
    row('n-1', 'nutrition_guidance', '栄養の型（架空）'),
    row('d-1', 'physician_soap', '医師の型（架空）'),
    row('d-2', 'physician_soap', '使わない型（架空）', { active: false }),
    row('y-1', 'preinterview_interview', '予診の型（架空）'),
  ]
  const calls: Call[] = []
  let lists = 0
  let details = 0
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      const method = init?.method ?? 'GET'
      const body = typeof init?.body === 'string' ? (JSON.parse(init.body) as Json) : {}
      calls.push({ method, url, body })
      if (method === 'POST') {
        const next = options.post?.shift()
        if (next !== undefined) return next(body)
        rows.push(row('new-1', String(body.target), String(body.name)))
        return reply({ templateId: 'new-1', revision: 1 }, 201)
      }
      if (method === 'PUT') {
        const next = options.put?.shift()
        if (next !== undefined) return next(body)
        return reply({ templateId: url.split('/').pop(), revision: 2 })
      }
      if (url === admin) return ++lists > 1 && options.listFailsAfterFirst === true ? new Response('', { status: 500 }) : reply({ templates: rows })
      const found = rows.find((r) => url === `${admin}/${String(r.templateId)}`)
      if (found === undefined) return new Response('', { status: 404 })
      return options.detail?.(++details) ?? reply({ ...found, items: itemsOf(String(found.target)) })
    }),
  )
  return { calls, sent: () => calls.filter((c) => c.method !== 'GET') }
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

async function open(canUpdate = true) {
  render(<TemplateManageScreen scope="tenant" canUpdate={canUpdate} onDirtyChange={() => undefined} />)
  await screen.findByRole('textbox', { name: '名前' })
}
const name = () => screen.getByRole<HTMLInputElement>('textbox', { name: '名前' })
const saveButton = () => screen.getByRole<HTMLButtonElement>('button', { name: 'テンプレートを保存する' })
const button = (label: string) => screen.getByRole<HTMLButtonElement>('button', { name: label })
const startNew = () => fireEvent.click(button('新しいテンプレートを作る'))
const place = () => screen.getByRole<HTMLSelectElement>('combobox', { name: '使う場所' })
const item = (n: number) => within(screen.getByRole('group', { name: `項目 ${n}` }))
const save = () => fireEvent.click(saveButton())

describe('REQ-304・#992：医療機関のテンプレートの管理', () => {
  it('TV-20：管理者の口だけを呼び、使う場所の順にまとめて出す。見出し・補足・帯の文', async () => {
    const { calls } = serve()
    await open()
    expect(screen.getByRole('heading', { level: 1, name: '医療機関のテンプレート' })).toBeTruthy()
    expect(screen.getByText('書ける職種の全員に見えます')).toBeTruthy()
    expect(screen.getByText('保存すると、次に開いた職員から新しい中身になります。これまでの記録は変わりません。')).toBeTruthy()
    expect(screen.getByRole('heading', { name: '一覧　4件' })).toBeTruthy()
    const rows = within(screen.getByRole('table', { name: '医療機関のテンプレート' })).getAllByRole('row').slice(1)
    expect(rows.map((r) => r.textContent?.replace('選択中', ''))).toEqual([
      '医師の型（架空）医師の記録使う',
      '使わない型（架空）医師の記録使わない',
      '栄養の型（架空）栄養指導の記録使う',
      '予診の型（架空）予診使う',
    ])
    expect(calls.every((c) => c.url === admin || c.url.startsWith(`${admin}/`))).toBe(true)
  })

  it('1件もなければ、その旨を出す', async () => {
    serve({ list: [] })
    render(<TemplateManageScreen scope="tenant" canUpdate onDirtyChange={() => undefined} />)
    expect(await screen.findByText('医療機関のテンプレートはまだありません。')).toBeTruthy()
  })

  const interviewGuide = '血圧・体重などの測定値は、テンプレートに入れず、予診の測定値の欄に入れてください。'
  const otherGuide = '体重などの測定値と検査の値は、テンプレートに入れないでください。'
  const soapGuide = '予診の測定値と検査の値は、診察画面の［O欄に引用］で入れてください。'

  it('TV-22：使う場所を選ぶ前は、既定がなく、チェックは「使う」、案内は栄養指導と同じ文', async () => {
    serve()
    await open()
    startNew()
    expect(place().value).toBe('')
    expect([...place().options].map((o) => o.textContent)).toEqual(['選んでください', '医師の記録', '栄養指導の記録', '予診'])
    expect(screen.getByRole('checkbox', { name: '使う' })).toBeTruthy()
    expect(screen.getByText(otherGuide)).toBeTruthy()
    expect(button('決まった文を足す').disabled).toBe(true)
  })

  it.each([
    ['physician_soap', '診察画面で使う', soapGuide, true, 'subjective', '医師の記録（SOAP）'],
    ['nutrition_guidance', '栄養指導で使う', otherGuide, true, 'subjective', '栄養指導の記録（SOAP）'],
    ['preinterview_interview', '予診で使う', interviewGuide, false, 'interview', '予診の聞き取り'],
  ])('TV-22：%s の入れる欄・チェックの言葉・案内・送る target', async (target, check, guide, hasSection, section, heading) => {
    const { sent } = serve()
    await open()
    startNew()
    fireEvent.change(place(), { target: { value: target } })
    fireEvent.change(name(), { target: { value: '新しい型（架空）' } })
    fireEvent.click(button('決まった文を足す'))
    expect(screen.getByRole('checkbox', { name: check })).toBeTruthy()
    expect(screen.getByText(guide)).toBeTruthy()
    expect(screen.queryByRole('combobox', { name: '入れる欄' }) !== null).toBe(hasSection)
    fireEvent.change(item(1).getByRole('textbox', { name: '文' }), { target: { value: '架空の文' } })
    save()
    await screen.findByText(/^保存しました（/)
    expect(sent()).toHaveLength(1)
    expect(sent()[0]).toMatchObject({ method: 'POST', url: admin, body: { target, items: [{ section, kind: 'text', body: '架空の文' }] } })
    expect(screen.getByText(`使う場所：${heading}`, { exact: false })).toBeTruthy()
  })

  it('TV-23：版の衝突は別の管理者の文を出して入力を残し、管理者の口で読み直した版を送る', async () => {
    const { sent, calls } = serve({ put: [() => problem('record-template-revision-conflict')] })
    await open()
    fireEvent.change(name(), { target: { value: '直した型（架空）' } })
    save()
    await screen.findByText('このテンプレートは、別の画面か、別の管理者が先に保存しました。入力は残っています。')
    expect(name().value).toBe('直した型（架空）')
    fireEvent.click(button('保存されている内容を見る'))
    await screen.findByRole('region', { name: '保存されている内容' })
    fireEvent.click(button('この入力で保存する'))
    await screen.findByText('この入力で保存しました。')
    expect(sent().map((c) => c.url)).toEqual([`${admin}/d-1`, `${admin}/d-1`])
    expect(calls.filter((c) => c.method === 'GET').every((c) => c.url.startsWith(admin))).toBe(true)
  })

  it.each([
    ['record-template-name-in-use', '使う場所が同じで、使っているテンプレートに、同じ名前があります。別の名前を入れてください。'],
    ['record-template-limit-reached', '医療機関のテンプレートは 200件までです。同じ使う場所の使わないものを開いて、中身を書き換えてください。'],
  ])('TV-23：%s の文が出て、入力が残る', async (type, message) => {
    serve({ put: [() => problem(type)] })
    await open()
    fireEvent.change(name(), { target: { value: '直した型（架空）' } })
    save()
    expect(await screen.findByText(message)).toBeTruthy()
    expect(name().value).toBe('直した型（架空）')
  })

  it('TV-25：［この入力で保存する］の後も知らせの枠とボタンは残り、押せない。次に欄を変えると消える', async () => {
    let finish: (r: Response) => void = () => undefined
    const { sent } = serve({
      put: [
        () => problem('record-template-revision-conflict'),
        () =>
          new Promise<Response>((resolve) => {
            finish = resolve
          }),
      ],
    })
    await open()
    fireEvent.change(name(), { target: { value: '直した型（架空）' } })
    save()
    fireEvent.click(await screen.findByRole('button', { name: '保存されている内容を見る' }))
    await screen.findByRole('region', { name: '保存されている内容' })
    const labels = ['保存されている内容を見る', '保存されている内容で直し始める', 'この入力で保存する']
    fireEvent.click(button('この入力で保存する'))
    // 送っている間は押せない。
    for (const label of labels) expect(button(label).disabled, label).toBe(true)
    fireEvent.click(button('この入力で保存する'))
    await act(async () => finish(reply({ templateId: 'd-1', revision: 3 })))
    await screen.findByText('この入力で保存しました。')
    for (const label of labels) expect(button(label).disabled, label).toBe(true)
    expect(sent()).toHaveLength(2)
    fireEvent.change(name(), { target: { value: '直した型2（架空）' } })
    expect(screen.queryByText('この入力で保存しました。')).toBeNull()
    expect(screen.queryByRole('button', { name: 'この入力で保存する' })).toBeNull()
  })

  it('TV-25：［保存されている内容で直し始める］の後も枠は残り、別の行を開くと消える', async () => {
    serve({ put: [() => problem('record-template-revision-conflict')] })
    await open()
    fireEvent.change(name(), { target: { value: '直した型（架空）' } })
    save()
    fireEvent.click(await screen.findByRole('button', { name: '保存されている内容を見る' }))
    await screen.findByRole('region', { name: '保存されている内容' })
    fireEvent.click(button('保存されている内容で直し始める'))
    expect(screen.getByText('保存されている内容を入れました。直してから保存してください。')).toBeTruthy()
    expect(button('この入力で保存する').disabled).toBe(true)
    expect(saveButton().disabled).toBe(false)
    fireEvent.click(screen.getByRole('row', { name: /予診の型（架空）/ }))
    await waitFor(() => expect(name().value).toBe('予診の型（架空）'))
    expect(screen.queryByText('保存されている内容を入れました。直してから保存してください。')).toBeNull()
  })

  it('#1088 コード R5：内容を読んでいる間に2回押しても読みは1回で、別の行を開いた後に届いた応答は捨てる', async () => {
    let finish: (r: Response) => void = () => undefined
    const { calls } = serve({
      put: [() => problem('record-template-revision-conflict')],
      detail: (n) =>
        n === 2
          ? new Promise<Response>((resolve) => {
              finish = resolve
            })
          : undefined,
    })
    await open()
    fireEvent.change(name(), { target: { value: '直した型（架空）' } })
    save()
    const view = await screen.findByRole('button', { name: '保存されている内容を見る' })
    fireEvent.click(view)
    fireEvent.click(view)
    expect(calls.filter((c) => c.url === `${admin}/d-1` && c.method === 'GET')).toHaveLength(2) // 開いたときと、見るの1回。
    fireEvent.click(screen.getByRole('row', { name: /栄養の型（架空）/ }))
    fireEvent.click(button('入力を捨てて開く'))
    await waitFor(() => expect(name().value).toBe('栄養の型（架空）'))
    await act(async () => finish(reply({ ...row('d-1', 'physician_soap', '古い応答（架空）'), items: itemsOf('physician_soap') })))
    expect(screen.queryByRole('region', { name: '保存されている内容' })).toBeNull()
    expect(screen.queryByText(/別の管理者が先に保存しました/)).toBeNull()
  })

  it('#1088 コード R2：保存の後の読み直しに失敗しても「保存しました」と出し、もう一度保存は作り直さず置き換える', async () => {
    const { sent } = serve({ listFailsAfterFirst: true, detail: (n) => (n === 2 ? Promise.resolve(new Response('', { status: 500 })) : undefined) })
    await open()
    startNew()
    fireEvent.change(place(), { target: { value: 'physician_soap' } })
    fireEvent.change(name(), { target: { value: '新しい型（架空）' } })
    fireEvent.click(button('決まった文を足す'))
    fireEvent.change(item(1).getByRole('textbox', { name: '文' }), { target: { value: '架空の文' } })
    save()
    expect(await screen.findByText(/^保存しました（/)).toBeTruthy()
    expect(screen.getByText('テンプレートの一覧を読み込めませんでした。')).toBeTruthy()
    expect(screen.queryByText(/保存できたかどうか/)).toBeNull()
    fireEvent.change(name(), { target: { value: '新しい型2（架空）' } })
    save()
    await waitFor(() => expect(sent()).toHaveLength(2))
    expect(sent()[1]).toMatchObject({ method: 'PUT', url: `${admin}/new-1`, body: { expectedRevision: 1 } })
  })

  it('TV-27：誤りは直す欄の下に出し、直した欄の誤りだけが消える（使う場所・名前・並び順・見出し・選択肢・単位・文）', async () => {
    serve()
    await open()
    startNew()
    fireEvent.change(screen.getByRole('textbox', { name: '並び順' }), { target: { value: 'x' } })
    save()
    const messages = {
      place: '使う場所を選んでください。',
      name: '名前を入れてください。',
      order: '並び順は0以上の半角の整数で入れてください（32767まで）。',
    }
    for (const m of Object.values(messages)) expect(screen.getByText(m)).toBeTruthy()
    // #1146 R1：選んだ時点で、使う場所の誤りだけが消える。
    fireEvent.change(place(), { target: { value: 'physician_soap' } })
    expect(screen.queryByText(messages.place)).toBeNull()
    expect(screen.getByText(messages.name)).toBeTruthy()
    fireEvent.change(name(), { target: { value: '型（架空）' } })
    expect(screen.queryByText(messages.name)).toBeNull()
    expect(screen.getByText(messages.order)).toBeTruthy()
    fireEvent.change(screen.getByRole('textbox', { name: '並び順' }), { target: { value: '1' } })
    expect(screen.queryByText(messages.order)).toBeNull()

    save()
    expect(screen.getByText('項目を1つ以上足してください。')).toBeTruthy()
    fireEvent.click(button('選択肢の項目を足す'))
    expect(screen.queryByText('項目を1つ以上足してください。')).toBeNull()
    fireEvent.click(button('数値の項目を足す'))
    fireEvent.click(button('決まった文を足す'))
    save()
    const choices = '選択肢は、1行に1つずつ、2個から20個まで入れてください。'
    const invalid = (n: number, role: 'textbox' | 'combobox', label: string | RegExp) => item(n).getByRole(role, { name: label }).getAttribute('aria-invalid') === 'true'
    expect([invalid(1, 'textbox', /^見出し/), invalid(1, 'textbox', /^選択肢/), invalid(2, 'textbox', /^見出し/), invalid(2, 'combobox', /^単位/), invalid(3, 'textbox', /^文/)]).toEqual([true, true, true, true, true])
    expect(item(1).getByText(choices)).toBeTruthy()

    fireEvent.change(item(1).getByRole('textbox', { name: /^選択肢/ }), { target: { value: 'なし\nあり' } })
    expect(item(1).queryByText(choices)).toBeNull()
    expect(item(1).getByText('見出しを入れてください。')).toBeTruthy()
    fireEvent.change(item(1).getByRole('textbox', { name: /^見出し/ }), { target: { value: '喫煙' } })
    expect(item(1).queryByText('見出しを入れてください。')).toBeNull()
    fireEvent.change(item(2).getByRole('combobox', { name: /^単位/ }), { target: { value: 'kg' } })
    expect(item(2).queryByText('単位を選んでください。')).toBeNull()
    expect(item(2).getByText('見出しを入れてください。')).toBeTruthy()
    fireEvent.change(item(3).getByRole('textbox', { name: /^文/ }), { target: { value: '架空の文' } })
    expect(item(3).queryByText('文を入れてください。')).toBeNull()
  })

  it('settings.update がなければ、欄は読むだけで、作る・保存する操作を出さない', async () => {
    serve()
    await open(false)
    expect(screen.queryByRole('button', { name: '新しいテンプレートを作る' })).toBeNull()
    expect(screen.queryByRole('button', { name: 'テンプレートを保存する' })).toBeNull()
    expect(screen.queryByRole('button', { name: '決まった文を足す' })).toBeNull()
    expect(screen.queryByRole('button', { name: /項目を外す/ })).toBeNull()
    expect(name().matches(':disabled')).toBe(true)
  })
})
