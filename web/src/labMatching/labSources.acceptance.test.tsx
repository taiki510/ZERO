// 検査会社の設定 LA1（管理者。#713。docs/specs/lab-results-import.md 13.10・7.8）と、検査の指示の進み具合の言葉（13.11）の受入テスト。
// 実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。架空の検査会社だけを使う。
// 推測した点（合わせ込んでよい）：左の列の行き先の名前は画面の名前「検査会社」。「使う／使わない」は選び肢の欄かラジオ（setActive が両方に当たる）。
import { cleanup, configure, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { progressText } from '../labOrders/format'
import * as kit from './testkit.test'
import { admin, button, clerk, json, main, nav, navText, press, problem, rows, screenText, seen, settle, show, squeeze, world, type Call, type Json, type World } from './testkit.test'

configure({ asyncUtilTimeout: 3000 })
vi.setConfig({ testTimeout: 20000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const source = (over: Json = {}): Json => ({ sourceId: 'src-1', code: 'KKC', name: '架空検査センター', format: 'zero-fictional-v1', active: true, updatedAt: '2026-12-01T00:30:00Z', ...over })
const path = '/api/admin/lab-result-sources'
const writes = (calls: Call[]) => calls.filter((c) => c.path.startsWith(path) && c.method !== 'GET')

async function open(w: World, session = admin) {
  const { calls } = show(w, session)
  fireEvent.click(await within(nav()).findByRole('button', { name: /^検査会社/ }))
  await screen.findByRole('heading', { name: /^検査会社/, level: 1 })
  await settle()
  return calls
}
const textField = (name: RegExp, where: HTMLElement = main()) => within(where).getByRole<HTMLInputElement>('textbox', { name })
/** 行の中の「使う／使わない」を替える。 */
function setActive(row: HTMLElement, label: '使う' | '使わない') {
  const radio = within(row).queryByRole('radio', { name: label })
  if (radio !== null) return void fireEvent.click(radio)
  const list = within(row).getByRole('combobox')
  fireEvent.change(list, { target: { value: within(list).getByRole<HTMLOptionElement>('option', { name: label }).value } })
}

describe('REQ-601：検査会社の登録（管理者）', () => {
  it('登録した検査会社の符号・名前・使う／使わない・変えた日時を出し、符号と形式は後から変えられないことを先に書く', async () => {
    await open(world({ sources: [source(), source({ sourceId: 'src-2', code: 'KRK', name: '架空臨床検査', active: false })] }))
    await waitFor(() => expect(rows()).toHaveLength(2))
    const [a, b] = rows().map((r) => squeeze(r.textContent))
    for (const part of ['KKC', '架空検査センター', '使う', '2026/12/01', '09:30']) expect(a).toContain(part)
    for (const part of ['KRK', '架空臨床検査', '使わない']) expect(b).toContain(part)
    await seen('符号と形式は、登録した後は変えられません。')
  })

  it('1件もなければ、登録するまで取り込めないことを出す。読めないときに、登録がないと読ませない', async () => {
    const text = '検査会社が登録されていません。登録するまで、検査結果のファイルを取り込めません。'
    await open(world())
    await seen(text)
    cleanup()
    await open(world({ on: (c) => (c.path === path ? problem(500, 'x') : undefined) }))
    await waitFor(() => expect(screenText()).toMatch(/読み込めませんでした/))
    expect(screenText()).not.toContain(squeeze(text))
  })

  it('登録すると、符号・名前・形式と「使う」を送り、一覧に出す', async () => {
    const w = world()
    w.on = (c) => {
      if (c.path !== path || c.method !== 'POST') return undefined
      w.sources = [source({ code: 'KKC2', name: '架空第二検査' })]
      return json({ sourceId: 'src-1' }, 201)
    }
    const calls = await open(w)
    fireEvent.change(textField(/符号/), { target: { value: 'KKC2' } })
    fireEvent.change(textField(/名前/), { target: { value: '架空第二検査' } })
    await press('登録する', main())
    await waitFor(() => expect(rows().some((r) => r.textContent.includes('KKC2'))).toBe(true))
    expect(writes(calls)).toHaveLength(1)
    expect(writes(calls)[0]!.body).toEqual({ code: 'KKC2', name: '架空第二検査', format: 'zero-fictional-v1', active: true })
  })

  it('409 lab-result-source-code-taken：符号の欄に「この符号は、もう使われています。」を結び付けて出し、入れた値を残す', async () => {
    await open(world({ sources: [source()], on: (c) => (c.path === path && c.method === 'POST' ? problem(409, 'lab-result-source-code-taken') : undefined) }))
    fireEvent.change(textField(/符号/), { target: { value: 'KKC' } })
    fireEvent.change(textField(/名前/), { target: { value: '架空の別の検査会社' } })
    await press('登録する', main())
    await seen('この符号は、もう使われています。')
    expect(textField(/符号/).value).toBe('KKC')
    expect(textField(/名前/).value).toBe('架空の別の検査会社')
  })

  it('［変える］は行の中で名前と「使う／使わない」だけを直す。「使わない」を選ぶと起きることを出し、確かめの窓なしで送る', async () => {
    const w = world({ sources: [source(), source({ sourceId: 'src-2', code: 'KRK', name: '架空臨床検査' })] })
    w.on = (c) => {
      if (c.method !== 'PUT') return undefined
      w.sources = [w.sources[0]!, source({ sourceId: 'src-2', code: 'KRK', name: '架空臨床', active: false })]
      return new Response(null, { status: 204 })
    }
    const calls = await open(w)
    await waitFor(() => expect(rows()).toHaveLength(2))
    await press('変える', rows()[1])
    const row = () => button('保存', main()).closest('tr') ?? main()
    fireEvent.change(textField(/名前/, row()), { target: { value: '架空臨床' } })
    setActive(row(), '使わない')
    await seen('この検査会社のファイルは、取り込めなくなります。取り込んだ結果は残ります。')
    await press('保存', main())
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(writes(calls).map((c) => [c.method, c.path, c.body])).toEqual([['PUT', `${path}/src-2`, { name: '架空臨床', active: false }]])
    await waitFor(() => expect(squeeze(rows()[1]?.textContent)).toContain('使わない'))
  })

  it('設定を変える権限のない職員には、登録・変更の操作を出さない。医事職員には行き先も出さない', async () => {
    await open(world({ sources: [source()] }), { ...admin, permissions: ['settings.read'] })
    await waitFor(() => expect(rows()).toHaveLength(1))
    for (const name of ['登録する', '変える']) {
      const b = within(main()).queryByRole<HTMLButtonElement>('button', { name })
      expect(b === null || b.disabled, name).toBe(true)
    }
    cleanup()
    const { calls } = show(world(), clerk)
    await kit.settle(80)
    expect(navText()).not.toContain('検査会社')
    expect(calls.some((c) => c.path.startsWith(path))).toBe(false)
  })
})

describe('13.11：検査の指示の進み具合', () => {
  it('結果が結び付いた指示は「結果あり」。指示済み・知らない値は今のまま', () => {
    expect(progressText('ResultAvailable')).toBe('結果あり')
    expect(progressText('Ordered')).toBe('指示済み')
    expect(progressText('Shinki')).toBe('不明な状態（Shinki）')
  })
})
