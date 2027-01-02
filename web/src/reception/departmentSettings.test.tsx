// 診療科の設定（#1635）の画面の試験。職員・診療科はすべて架空。
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { DepartmentSettingsScreen } from './DepartmentSettingsScreen'

type Row = { departmentId: string; name: string; displayOrder: number; active: boolean; revision: number; lastChange: null }
type Sent = { method: string; body: Record<string, unknown> }

const row = (departmentId: string, name: string, displayOrder: number, active = true): Row => ({ departmentId, name, displayOrder, active, revision: 1, lastChange: null })
const reply = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (status: number, type: string) => reply({ type: `urn:zero:problem:${type}`, title: 'x', status }, status)

/** 偽のサーバー。answer が返す応答があれば、書き込みにはそれを使う。 */
function serve(start: Row[], answer: (sent: Sent) => Response | undefined = () => undefined) {
  const server = { rows: start, sent: [] as Sent[] }
  vi.stubGlobal('fetch', async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input)
    const method = init?.method ?? 'GET'
    if (!url.startsWith('/api/admin/departments')) return reply({ token: 'test', headerName: 'X-Test' })
    if (method === 'GET') return reply({ departments: server.rows })
    const sent = { method, body: JSON.parse(String(init?.body)) as Record<string, unknown> }
    server.sent.push(sent)
    const other = answer(sent)
    if (other !== undefined) return other
    if (method === 'POST') {
      const made = row(`d-${server.rows.length + 1}`, String(sent.body.name), Number(sent.body.displayOrder))
      server.rows = [...server.rows, made]
      return reply(made, 201)
    }
    const id = url.split('/').pop()
    server.rows = server.rows.map((d) => (d.departmentId === id ? { ...d, name: String(sent.body.name), displayOrder: Number(sent.body.displayOrder), active: sent.body.active === true, revision: d.revision + 1 } : d))
    return reply(server.rows.find((d) => d.departmentId === id))
  })
  return server
}

const show = (canUpdate = true) => render(<DepartmentSettingsScreen canUpdate={canUpdate} onDirtyChange={() => undefined} />)
const editOf = async (name: string) => {
  const line = (await screen.findByRole('rowheader', { name })).closest('tr')!
  fireEvent.click(within(line).getByRole('button', { name: '変える' }))
  return screen.getByRole('group', { name: `「${name}」を変える` })
}
const type = (scope: HTMLElement, label: string, value: string) => fireEvent.change(within(scope).getByRole('textbox', { name: new RegExp(`^${label}`) }), { target: { value } })
const saveButton = () => screen.getByRole('button', { name: '保存する' })

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('#1635 診療科の設定', () => {
  it('名前を変えるときは、過去の分も変わることを出し、チェックを入れるまで保存できない。書き直すとチェックは外れる', async () => {
    const server = serve([row('d-1', '内科', 10), row('d-2', '糖尿病内科', 20)])
    show()
    const edit = await editOf('内科')
    type(edit, '名前', '小児科')
    expect(within(edit).getByText('今までの受付と予約も、新しい名前で出ます。')).toBeTruthy()
    expect(saveButton()).toHaveProperty('disabled', true)
    const check = within(edit).getByRole('checkbox', { name: '同じ診療科で、呼び方だけを直す' })
    fireEvent.click(check)
    expect(saveButton()).toHaveProperty('disabled', false)
    type(edit, '名前', '内科（一般）')
    expect(check).toHaveProperty('checked', false)
    expect(saveButton()).toHaveProperty('disabled', true)
    fireEvent.click(check)
    fireEvent.click(saveButton())
    await screen.findByText(/「内科（一般）」を保存しました/)
    expect(server.sent).toEqual([{ method: 'PUT', body: { name: '内科（一般）', displayOrder: 10, active: true, expectedRevision: 1 } }])
  })

  it('先に変えられていた（409）ときは、入力を残し、今の内容を出して、名前のチェックを外す', async () => {
    const server = serve([row('d-1', '内科', 10)], () => {
      server.rows = [{ ...row('d-1', '一般内科', 10), revision: 2 }]
      return problem(409, 'department-revision-conflict')
    })
    show()
    const edit = await editOf('内科')
    type(edit, '名前', '総合内科')
    fireEvent.click(within(edit).getByRole('checkbox'))
    fireEvent.click(saveButton())
    await screen.findByText(/この診療科は、開いた後に変更されていました。まだ保存していません。/)
    expect(screen.getByRole('checkbox')).toHaveProperty('checked', false)
    expect(screen.getByDisplayValue('総合内科')).toBeTruthy()
    expect(screen.getByText('今保存されている内容：一般内科')).toBeTruthy()
  })

  it('使う診療科が1つもなくなる変更は止める。使わないものと同じ名前は足せない', async () => {
    const server = serve([row('d-1', '内科', 10), row('d-2', '皮膚科', 20, false)])
    show()
    const edit = await editOf('内科')
    fireEvent.change(within(edit).getByRole('combobox', { name: '状態' }), { target: { value: 'off' } })
    expect(within(edit).getByText(/使う診療科がなくなると、受付も予約も作れません/)).toBeTruthy()
    expect(saveButton()).toHaveProperty('disabled', true)
    fireEvent.click(screen.getByRole('button', { name: 'やめる' }))
    fireEvent.change(screen.getByRole('textbox', { name: /^名前/ }), { target: { value: '皮膚科' } })
    fireEvent.click(screen.getByRole('button', { name: '診療科を足す' }))
    expect(screen.getByText('同じ名前の診療科があります（使わない）。その診療科を「使う」に戻すか、別の名前を入れてください。')).toBeTruthy()
    expect(server.sent).toEqual([])
  })

  it('診療科がない状態から足せる。並び順の始めの値は10', async () => {
    const server = serve([])
    show()
    await screen.findByText('診療科がありません。足すまで、受付も予約も作れません。')
    fireEvent.change(screen.getByRole('textbox', { name: /^名前/ }), { target: { value: '内科' } })
    fireEvent.click(screen.getByRole('button', { name: '診療科を足す' }))
    await screen.findByText(/「内科」を足しました.*レセコンの診療科コードの対応づけが要ります/)
    expect(server.sent[0]?.body).toMatchObject({ name: '内科', displayOrder: 10 })
    expect(await screen.findByRole('rowheader', { name: '内科' })).toBeTruthy()
  })

  it('足せたか分からないときは、同じ本文で送り直す', async () => {
    let lost = true
    const server = serve([], () => {
      if (!lost) return undefined
      lost = false
      return reply({}, 500)
    })
    show()
    await screen.findByText(/診療科がありません/)
    fireEvent.change(screen.getByRole('textbox', { name: /^名前/ }), { target: { value: '内科' } })
    fireEvent.click(screen.getByRole('button', { name: '診療科を足す' }))
    fireEvent.click(await screen.findByRole('button', { name: 'もう一度送って確かめる' }))
    await screen.findByText(/「内科」を足しました/)
    await waitFor(() => expect(server.sent).toHaveLength(2))
    expect(server.sent[1]?.body).toEqual(server.sent[0]?.body)
  })

  it('変える権限がなければ、変える・足すを出さない', async () => {
    serve([row('d-1', '内科', 10)])
    show(false)
    await screen.findByText('変えられるのは、設定を変える権限のある管理者です。')
    expect(screen.queryByRole('button', { name: '変える' })).toBeNull()
    expect(screen.queryByRole('button', { name: '診療科を足す' })).toBeNull()
  })
})
