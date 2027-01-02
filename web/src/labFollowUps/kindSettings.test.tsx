// 検査結果への対応の設定（#1670）の画面の試験。職員・対応の種類はすべて架空。
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { FollowUpKindSettingsScreen } from './FollowUpKindSettingsScreen'

type Row = { kindId: string; code: string; name: string; handling: string; assigneeRole: string; active: boolean; displayOrder: number }
type Sent = { method: string; body: Record<string, unknown> }

const row = (kindId: string, name: string, displayOrder: number, active = true): Row => ({ kindId, code: `k_${kindId}`, name, handling: 'contact', assigneeRole: 'nurse', active, displayOrder })
const reply = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string, errors?: Record<string, string[]>) => reply({ type: `urn:zero:problem:${type}`, title: 'x', status, ...(errors && { errors }) }, status)

/** 偽のサーバー。本物と同じく、符号の重なりと、変える前の値の違いを 409 で断る。answer が応答を返せば、そちらを使う。 */
function serve(start: Row[], answer: (sent: Sent) => Response | undefined = () => undefined) {
  const server = { rows: start, sent: [] as Sent[] }
  vi.stubGlobal('fetch', async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input)
    const method = init?.method ?? 'GET'
    if (!url.startsWith('/api/admin/lab-followup-kinds')) return reply({ token: 'test', headerName: 'X-Test' })
    if (method === 'GET') return reply({ items: server.rows })
    const sent = { method, body: JSON.parse(String(init?.body)) as Record<string, unknown> }
    server.sent.push(sent)
    const other = answer(sent)
    if (other !== undefined) return other
    const b = sent.body as Partial<Row> & { expected?: Pick<Row, 'name' | 'active' | 'displayOrder'> }
    if (method === 'POST') {
      if (server.rows.some((k) => k.code === b.code)) return problem(409, 'lab-followup-kind-code-taken')
      const made: Row = { kindId: `id-${server.rows.length + 1}`, code: b.code!, name: b.name!, handling: b.handling!, assigneeRole: b.assigneeRole!, active: b.active!, displayOrder: b.displayOrder! }
      server.rows = [...server.rows, made]
      return reply(made, 201)
    }
    const found = server.rows.find((k) => k.kindId === url.split('/').pop())!
    if (found.name !== b.expected?.name || found.active !== b.expected.active || found.displayOrder !== b.expected.displayOrder) return problem(409, 'lab-followup-kind-changed')
    const next = { ...found, name: b.name!, active: b.active!, displayOrder: b.displayOrder! }
    server.rows = server.rows.map((k) => (k === found ? next : k))
    return reply(next)
  })
  return server
}

const show = (canUpdate = true, onDirtyChange: (dirty: string | null) => void = () => undefined) => render(<FollowUpKindSettingsScreen canUpdate={canUpdate} onDirtyChange={onDirtyChange} />)
const editOf = async (name: string) => {
  const line = (await screen.findByRole('rowheader', { name })).closest('tr')!
  fireEvent.click(within(line).getByRole('button', { name: '変える' }))
  return screen.getByRole('group', { name: `「${name}」を変える` })
}
const type = (scope: HTMLElement, label: string, value: string) => fireEvent.change(within(scope).getByRole('textbox', { name: new RegExp(`^${label}`) }), { target: { value } })
const saveButton = () => screen.getByRole('button', { name: '保存する' })
const fillAddition = (name: string, how?: string) => {
  fireEvent.change(screen.getByRole('textbox', { name: /^名前/ }), { target: { value: name } })
  if (how !== undefined) fireEvent.change(screen.getByRole('combobox', { name: '対応のしかた' }), { target: { value: how } })
}
const addButton = () => screen.getByRole('button', { name: '対応の種類を足す' })

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('#1670 検査結果への対応の設定', () => {
  it('0件の医療機関では、指示できないことを出し、「受診時に説明」を足せる。並び順の始めの値は10', async () => {
    const server = serve([])
    show()
    await screen.findByText('対応の種類が登録されていません。登録するまで、医師は検査結果への対応を指示できません。')
    fillAddition('受診時に説明', 'explain')
    fireEvent.click(addButton())
    await screen.findByText(/「受診時に説明」（受診のときに医師が説明する）を足しました.*医師が対応を指示するときに選べます。/)
    expect(server.sent[0]?.body).toMatchObject({ name: '受診時に説明', handling: 'explain_at_visit', assigneeRole: 'physician', active: true, displayOrder: 10 })
    expect(server.sent[0]?.body.code).toMatch(/^[a-z][a-z0-9_]{1,31}$/)
    expect(await screen.findByRole('rowheader', { name: '受診時に説明' })).toBeTruthy()
  })

  it('対応のしかたを選ぶまで、足さない（既定を置かない）', async () => {
    const server = serve([])
    show()
    await screen.findByText(/対応の種類が登録されていません/)
    fillAddition('受診時に説明')
    fireEvent.click(addButton())
    expect(screen.getByText('対応のしかたを選んでください。')).toBeTruthy()
    expect(server.sent).toEqual([])
  })

  it.each([
    ['空白だけの名前', '　', '名前を入れてください。'],
    ['31文字の名前', 'あ'.repeat(31), '名前は 30文字までで入れてください（今 31文字）。'],
    ['目に見えない文字', '説明\u200b', '名前に、目に見えない文字が入っています。名前を消して、手で入れ直してください。'],
    ['同じ名前', '電話で連絡', '同じ名前の対応の種類があります。別の名前を入れてください。'],
    ['使わない種類と同じ名前', '手紙', '同じ名前の対応の種類があります（使わない）。その種類を「使う」に戻すか、別の名前を入れてください。'],
  ])('%s は送らずに理由を出す', async (_, name, message) => {
    const server = serve([row('1', '電話で連絡', 10), row('2', '手紙', 20, false)])
    show()
    await screen.findByRole('rowheader', { name: '手紙' })
    fillAddition(name, 'nurse')
    fireEvent.click(addButton())
    expect(screen.getByText(message)).toBeTruthy()
    expect(server.sent).toEqual([])
  })

  it('並び順は1〜9999。9999を超える今の値は、触らなければそのまま送る', async () => {
    const server = serve([row('1', '電話で連絡', 20000)])
    show()
    const edit = await editOf('電話で連絡')
    type(edit, '並び順', '0')
    expect(screen.getByText('並び順は 1〜9999 の数字で入れてください（例：20）。')).toBeTruthy()
    expect(saveButton()).toHaveProperty('disabled', true)
    type(edit, '並び順', '20000')
    fireEvent.change(within(edit).getByRole('combobox', { name: '状態' }), { target: { value: 'off' } })
    expect(within(edit).getByText('使う種類がなくなり、医師は検査結果への対応を指示できなくなります。')).toBeTruthy()
    fireEvent.click(saveButton())
    await screen.findByText(/「電話で連絡」を保存しました/)
    expect(server.sent[0]?.body).toEqual({ name: '電話で連絡', displayOrder: 20000, active: false, expected: { name: '電話で連絡', active: true, displayOrder: 20000 } })
    expect(await screen.findByText('使う対応の種類がありません。医師は検査結果への対応を指示できません。')).toBeTruthy()
  })

  it('名前を変えるときは、今までの記録も変わることを出し、チェックを入れるまで保存できない', async () => {
    const server = serve([row('1', '電話で連絡', 10)])
    show()
    const edit = await editOf('電話で連絡')
    expect(within(edit).getByText('対応のしかた：看護師が連絡する（変えられません）')).toBeTruthy()
    type(edit, '名前', '電話で説明')
    expect(within(edit).getByText('今までの指示と対応の記録も、新しい名前で出ます。')).toBeTruthy()
    expect(saveButton()).toHaveProperty('disabled', true)
    fireEvent.click(within(edit).getByRole('checkbox', { name: '同じ対応で、呼び方だけを直す' }))
    fireEvent.click(saveButton())
    await screen.findByText(/「電話で説明」を保存しました/)
    expect(server.sent[0]?.body).toMatchObject({ name: '電話で説明', expected: { name: '電話で連絡' } })
  })

  it('別の管理者が先に変えていたら、上書きせず、入力を残して今の内容を出す', async () => {
    const server = serve([row('1', '電話で連絡', 10)])
    show()
    const edit = await editOf('電話で連絡')
    type(edit, '名前', '電話で説明')
    fireEvent.click(within(edit).getByRole('checkbox'))
    server.rows = [row('1', '電話で案内', 10)]
    fireEvent.click(saveButton())
    await screen.findByText(/この種類は、開いた後に変更されていました。まだ保存していません。/)
    expect(server.rows[0]?.name).toBe('電話で案内')
    expect(screen.getByDisplayValue('電話で説明')).toBeTruthy()
    expect(screen.getByText('今保存されている内容：電話で案内')).toBeTruthy()
    expect(screen.getByRole('checkbox')).toHaveProperty('checked', false)
    expect(saveButton()).toHaveProperty('disabled', true)
  })

  it('保存の応答がなく、変わっていなければ、入力を残してそう言う', async () => {
    serve([row('1', '電話で連絡', 10)], () => reply({}, 500))
    show()
    const edit = await editOf('電話で連絡')
    type(edit, '並び順', '30')
    fireEvent.click(saveButton())
    await screen.findByText(/保存できたか、確かめられませんでした。対応の種類を読み直したところ、まだ変わっていません。/)
    expect(screen.getByDisplayValue('30')).toBeTruthy()
  })

  it('400 は、API が返した理由を欄の下に出し、入力を残す', async () => {
    serve([row('1', '電話で連絡', 10)], () => problem(400, 'validation', { displayOrder: ['並びの指定が正しくありません'] }))
    show()
    const edit = await editOf('電話で連絡')
    type(edit, '並び順', '30')
    fireEvent.click(saveButton())
    await screen.findByText('保存していません。入力は残っています。')
    expect(screen.getByText('並びの指定が正しくありません')).toBeTruthy()
    expect(screen.getByDisplayValue('30')).toBeTruthy()
  })

  it('足す要求が届いたのに応答がなければ、同じ符号で送り直して、1件だけになる', async () => {
    let lost = true
    const server = serve([], (sent) => {
      if (!lost) return undefined
      lost = false
      server.rows = [{ ...(sent.body as unknown as Row), kindId: 'id-1' }]
      return reply({}, 500)
    })
    show()
    await screen.findByText(/対応の種類が登録されていません/)
    fillAddition('受診時に説明', 'explain')
    fireEvent.click(addButton())
    fireEvent.click(await screen.findByRole('button', { name: 'もう一度送って確かめる' }))
    await screen.findByText(/「受診時に説明」（受診のときに医師が説明する）を足しました/)
    expect(server.sent).toHaveLength(2)
    expect(server.sent[1]?.body).toEqual(server.sent[0]?.body)
    expect(server.rows).toHaveLength(1)
  })

  it('保存していない入力があることを枠に伝える', async () => {
    serve([])
    const dirty = vi.fn()
    show(true, dirty)
    await screen.findByText(/対応の種類が登録されていません/)
    fillAddition('受診時に説明')
    await waitFor(() => expect(dirty).toHaveBeenLastCalledWith('「受診時に説明」に、保存していない入力があります。'))
  })

  it('読めるだけの職員には、変える・足すを出さない（0件でも、誰が登録するかを出す）', async () => {
    serve([])
    show(false)
    await screen.findByText('登録と変更は、設定を変える権限のある管理者が行います。')
    expect(screen.queryByRole('button', { name: '対応の種類を足す' })).toBeNull()
    expect(screen.queryByRole('button', { name: '変える' })).toBeNull()
  })

  it('読み込めないときは、登録がないのと見分けられる', async () => {
    vi.stubGlobal('fetch', async () => reply({}, 500))
    show()
    await screen.findByText(/対応の種類を読み込めませんでした（登録がないのではありません）。/)
    expect(screen.queryByText(/登録されていません/)).toBeNull()
    expect(screen.getByRole('button', { name: 'もう一度読み込む' })).toBeTruthy()
  })
})
