// 医療機関の情報の設定（docs/specs/prescription-slips.md 17.10。#996）。偽の API で確かめる。値はすべて架空。
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { FacilityProfileScreen } from './FacilityProfileScreen'

const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
const problem = (type: string, status: number, more: object = {}) => json({ type: `urn:zero:problem:${type}`, status, title: 'x', ...more }, status)
const profile = (version: number, over: object = {}) => ({
  id: `f-${version}`, version, name: '架空内科クリニック', address: '架空県架空市架空町1-1', phone: '000-0000-0000', prefectureCode: '13', institutionCode: '0000000',
  recordedAt: '2026-12-01T01:00:00Z', recordedBy: { staffId: 's-1', displayName: '架空 管理子' }, ...over,
})

function serve(get: () => Response, post: (body: Record<string, unknown>) => Response = () => problem('unexpected', 500)) {
  const posts: Record<string, unknown>[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      if (init?.method === 'POST') {
        expect(String(input)).toBe('/api/facility-profile/versions')
        const body = JSON.parse(String(init.body)) as Record<string, unknown>
        posts.push(body)
        return post(body)
      }
      expect(String(input)).toBe('/api/facility-profile')
      return get()
    }),
  )
  return posts
}

const field = (name: string) => screen.getByRole('textbox', { name }) as HTMLInputElement
const save = () => screen.getByRole('button', { name: '医療機関の情報を保存する' }) as HTMLButtonElement

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

describe('REQ-511 #996 医療機関の情報（17.10）', () => {
  it('まだ登録されていなければ、処方箋を印刷できないと知らせ、必要な欄を入れるまで保存できない。保存すると第1版になる', async () => {
    const posts = serve(() => problem('facility-profile-not-found', 404), (body) => json(profile(1, { ...body, recordedAt: '2026-12-15T01:12:00Z' }), 201))
    render(<FacilityProfileScreen canUpdate />)
    expect(await screen.findByText('まだ登録されていません。登録するまで処方箋を印刷できません。')).toBeTruthy()
    expect(save().disabled).toBe(true)
    for (const [name, value] of [['名称', '架空内科'], ['所在地', '架空県架空市1-1'], ['都道府県番号', '13'], ['医療機関コード', '0000001']]) fireEvent.change(field(name), { target: { value } })
    fireEvent.click(save())
    expect(await screen.findByText('医療機関の情報を保存しました（第1版、10:12）。これから刷る処方箋に使います。刷った処方箋は変わりません。')).toBeTruthy()
    expect(posts).toHaveLength(1)
    expect(posts[0]).toMatchObject({ expectedVersion: 0, name: '架空内科', address: '架空県架空市1-1', phone: null, prefectureCode: '13', institutionCode: '0000001' })
  })

  it('変えた欄にだけ「変更あり」と今の内容を出し、別の職員が先に変えたら、入力を残したまま今の版を読み直す', async () => {
    let version = 1
    const posts = serve(() => json(profile(version, version === 2 ? { name: '架空中央クリニック' } : {})), () => problem('facility-profile-version-conflict', 409))
    render(<FacilityProfileScreen canUpdate />)
    await screen.findByText(/第1版/)
    expect(save().disabled).toBe(true)
    fireEvent.change(field('電話番号'), { target: { value: '000-0000-0001' } })
    expect(screen.getAllByText('変更あり')).toHaveLength(1)
    expect(screen.getByText('今の内容：000-0000-0000')).toBeTruthy()
    version = 2
    fireEvent.click(save())
    expect(await screen.findByText(/別の職員が先に変更しました。あなたの入力は残っています。/)).toBeTruthy()
    await screen.findByText(/第2版/)
    expect(field('電話番号').value).toBe('000-0000-0001')
    expect(await screen.findByText('今の内容：架空中央クリニック')).toBeTruthy()
    fireEvent.click(save())
    await waitFor(() => expect(posts).toHaveLength(2))
    expect(posts[1].expectedVersion).toBe(2)
    expect(posts[1].requestId).not.toBe(posts[0].requestId)
  })

  it('結果が分からないときは、同じ要求の ID で送り直す。入力の誤りは欄の下に出す', async () => {
    let answers = [problem('commit-outcome-unknown', 503), problem('facility-profile-invalid', 400, { errors: { institutionCode: ['7桁の数字で入力してください'] } })]
    const posts = serve(() => json(profile(1)), () => {
      const [next, ...rest] = answers
      answers = rest
      return next
    })
    render(<FacilityProfileScreen canUpdate />)
    await screen.findByText(/第1版/)
    fireEvent.change(field('医療機関コード'), { target: { value: '12' } })
    fireEvent.click(save())
    await screen.findByText(/保存できたかどうか確かめられませんでした。/)
    fireEvent.click(save())
    expect(await screen.findByText('7桁の数字で入力してください')).toBeTruthy()
    expect(posts[1].requestId).toBe(posts[0].requestId)
  })

  it('変える権限がなければ、読むだけの欄にし、保存のボタンを出さない', async () => {
    serve(() => json(profile(1)))
    render(<FacilityProfileScreen canUpdate={false} />)
    await screen.findByText(/第1版/)
    expect(field('名称').readOnly).toBe(true)
    expect(screen.queryByRole('button', { name: '医療機関の情報を保存する' })).toBeNull()
  })
})
