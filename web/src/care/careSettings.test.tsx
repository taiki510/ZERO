// #1057 継続管理の日数の設定の画面（docs/specs/missed-lab-follow-up.md 12.8 の4、#1057 の画面の設計）。
// 偽の API で確かめる（jsdom）。偽の応答の項目名と符号は、本物の GET /api/settings（source は failSafe）に合わせる。
import { act, cleanup, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { PatientsEnvContext } from '../patients/env'
import { Workspace } from '../shell/Workspace'
import { CareSettingsScreen } from './CareSettingsScreen'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })

const GUIDE = 'care.extraction.next_visit_overdue_days'
const LAB = 'care.extraction.lab_overdue_days'
const REPICK = 'care.extraction.repick_after_close_days'
const labTitle = '検査の結果がない指示を拾う日数'
const repickTitle = '対応済みにした後の拾い直しの日数'

type Row = { value: number | null; source: string; revision: number }

function json(body: unknown, status = 200) {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } })
}

const row = (key: string, max: number, r: Row) => ({ key, category: 'clinicalRule', valueType: 'integer', min: 1, max, unit: 'day', defaultValue: null, ...r })

type Put = { url: string; body: { value: { days?: number; off?: boolean }; expectedRevision: number; reason: string } }

/** 偽のサーバー。put が応答を返せばそれを使い、なければ版を照らして保存する。 */
function server(options: { lab?: Row; repick?: Row; get?: () => Response | null; put?: (p: Put, apply: () => Response) => Response | Promise<Response> } = {}) {
  const rows: Record<string, Row> = {
    [GUIDE]: { value: null, source: 'default', revision: 0 }, // 次回の目安の日数（#561）。確かめは nextVisitListSettings.acceptance.test.tsx
    [LAB]: options.lab ?? { value: null, source: 'default', revision: 0 },
    [REPICK]: options.repick ?? { value: null, source: 'default', revision: 0 },
  }
  const puts: Put[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input)
      if (url === '/api/settings') return options.get?.() ?? json([row(GUIDE, 365, rows[GUIDE]), row(LAB, 180, rows[LAB]), row(REPICK, 365, rows[REPICK])])
      if (init?.method !== 'PUT') return json({}, 404)
      const put: Put = { url, body: JSON.parse(String(init.body)) as Put['body'] }
      puts.push(put)
      const key = url.replace('/api/settings/', '')
      const apply = () => {
        const current = rows[key]
        if (current.revision !== put.body.expectedRevision) return json({ title: 'x', status: 409, revision: current.revision }, 409)
        rows[key] = { value: put.body.value.days ?? null, source: 'stored', revision: current.revision + 1 }
        return json({ key, value: put.body.value, revision: rows[key].revision })
      }
      return options.put ? options.put(put, apply) : apply()
    }),
  )
  return { rows, puts }
}

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const card = (title: string) => within(screen.getByRole('region', { name: title }))
const days = (title: string) => card(title).getByLabelText(`${title}（日数）`) as HTMLInputElement
const reasonBox = (title: string) => card(title).getByLabelText(/変える理由/) as HTMLTextAreaElement
const saveButton = (title: string) => card(title).getByRole('button', { name: '内容を確かめて保存する' }) as HTMLButtonElement
const heading = (title: string) => screen.getByRole('heading', { name: title })

function enterDays(title: string, value: string, reason = '架空の医師が決めた日数') {
  fireEvent.click(card(title).getByLabelText('使う'))
  fireEvent.change(days(title), { target: { value } })
  fireEvent.change(reasonBox(title), { target: { value: reason } })
}

async function open(canUpdate = true) {
  render(<CareSettingsScreen canUpdate={canUpdate} />)
  await screen.findByRole('region', { name: labTitle })
}

async function confirm(title: string) {
  fireEvent.click(saveButton(title))
  return await screen.findByRole('dialog', { name: `${title}を保存する` })
}

/**
 * カードの見出しへフォーカスが移るまで待つ。画面は描画の後の効果で移すので、知らせの文が出た直後（findBy* が戻った時点）は、
 * まだ移っていないことがある（#714）。
 */
const headingFocused = (title: string) => waitFor(() => expect(document.activeElement).toBe(heading(title)))

const send = (dialog: HTMLElement) => fireEvent.click(within(dialog).getByRole('button', { name: '保存する' }))

describe('#1057 継続管理の日数の設定', () => {
  it('保存したことがなければ2つとも「使わない」で、日数の欄は空・押せず、例の日数を出さない。説明を畳まずに出す', async () => {
    server()
    await open()
    for (const title of [labTitle, repickTitle]) {
      expect(card(title).getByText(/今の値：/).textContent).toBe('今の値：使わない（まだ変更していません）')
      expect((card(title).getByLabelText('使わない') as HTMLInputElement).checked).toBe(true)
      expect(days(title).value).toBe('')
      expect(days(title).disabled).toBe(true)
      expect(days(title).placeholder).toBe('')
      expect(saveButton(title).disabled).toBe(true)
    }
    for (const text of [
      '検査会社から結果が届くまでの日数より短くすると、結果を待っている指示も拾います。日数は医師が決めてください。1〜180日。使わないときは「使わない」を選びます。',
      '検査が済んでいても、結果が「照合できなかった結果」に残っている患者は拾います。患者に連絡する前に、その一覧を確かめる必要があります。',
    ])
      expect(card(labTitle).getByText(text)).toBeTruthy()
    expect(card(repickTitle).getByText(/受診中断と検査の結果なしの両方に効きます。/)).toBeTruthy()
    expect(screen.getByText('受診中断を拾うほかの日数（予定の超過、最終受診からの期間）は、この画面ではまだ変えられません。')).toBeTruthy()
  })

  it.each([
    [labTitle, ['0', '181', '366', '1.5', '1e2'], '1〜180の整数で入れてください。'],
    [repickTitle, ['0', '366', '1.5'], '1〜365の整数で入れてください。'],
  ])('%s：範囲の外と整数でない値は送らない。空も送らない', async (title, bad, error) => {
    const { puts } = server()
    await open()
    enterDays(title, '')
    expect(card(title).getByText('保存できない理由：日数を入れると保存できます')).toBeTruthy()
    for (const value of bad) {
      fireEvent.change(days(title), { target: { value } })
      expect(card(title).getByText(error)).toBeTruthy()
      expect(saveButton(title).disabled).toBe(true)
    }
    expect(puts).toHaveLength(0)
  })

  it('確かめの窓は［やめる］にフォーカスを置き、今の値・新しい値・理由・効き方を出す。保存したら版を替え、理由を空にし、見出しへ移る', async () => {
    const { puts } = server()
    await open()
    enterDays(labTitle, '14')
    let dialog = await confirm(labTitle)
    await waitFor(() => expect(document.activeElement).toBe(within(dialog).getByRole('button', { name: 'やめる' })))
    expect(dialog.textContent).toContain('今の値：使わない → 新しい値：14日')
    expect(dialog.textContent).toContain('架空の医師が決めた日数')
    expect(dialog.textContent).toContain('結果を待っている指示や、結果が「照合できなかった結果」に残っている指示も拾うことがあります。')
    send(dialog)
    await card(labTitle).findByText(/^保存しました（\d\d:\d\d）。次の抽出から効きます。$/)
    expect(puts[0]).toEqual({ url: `/api/settings/${LAB}`, body: { value: { days: 14 }, expectedRevision: 0, reason: '架空の医師が決めた日数' } })
    expect(card(labTitle).getByText(/今の値：/).textContent).toBe('今の値：14日（第1版）')
    expect(reasonBox(labTitle).value).toBe('')
    await headingFocused(labTitle)

    fireEvent.change(days(labTitle), { target: { value: '30' } })
    fireEvent.change(reasonBox(labTitle), { target: { value: '架空の理由' } })
    dialog = await confirm(labTitle)
    expect(dialog.textContent).toContain('開いている作業は消えませんが、結果がないまま条件から外れることがあります。')
    fireEvent.click(within(dialog).getByRole('button', { name: 'やめる' }))
    fireEvent.click(card(labTitle).getByLabelText('使わない'))
    dialog = await confirm(labTitle)
    expect(dialog.textContent).toContain('次の抽出から、検査の結果がない指示を拾いません。')
    send(dialog)
    await waitFor(() => expect(puts).toHaveLength(2))
    expect(puts[1].body).toMatchObject({ value: { off: true }, expectedRevision: 1 })
  })

  it('409：置き換えず、入力と理由を残して今の値を読み直す。もう一方のカードの値・版・入力は替えない', async () => {
    const s = server()
    await open()
    enterDays(labTitle, '14')
    enterDays(repickTitle, '60', '架空の理由2')
    s.rows[LAB] = { value: 21, source: 'stored', revision: 1 }
    s.rows[REPICK] = { value: 90, source: 'stored', revision: 5 }
    send(await confirm(labTitle))
    await card(labTitle).findByText(/この設定は、先に変更されています（ほかの管理者か、あなたの前の保存）。あなたの入力は、まだ保存していません。/)
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(card(labTitle).getByText(/今の値：/).textContent).toBe('今の値：21日（第1版）')
    expect(days(labTitle).value).toBe('14')
    expect(reasonBox(labTitle).value).toBe('架空の医師が決めた日数')
    await headingFocused(labTitle)
    expect(card(repickTitle).getByText(/今の値：/).textContent).toBe('今の値：使わない（まだ変更していません）')
    expect(days(repickTitle).value).toBe('60')
    send(await confirm(repickTitle))
    await waitFor(() => expect(s.puts).toHaveLength(2))
    expect(s.puts[1].body.expectedRevision).toBe(0)
  })

  it('409 の後の読み直しに失敗したら保存できず、［読み直す］で読めたら保存できる', async () => {
    let fail = false
    const s = server({ get: () => (fail ? json({}, 500) : null), put: (_p, apply) => ((fail = true), apply()) })
    await open()
    enterDays(labTitle, '14')
    s.rows[LAB] = { value: 21, source: 'stored', revision: 1 }
    send(await confirm(labTitle))
    await card(labTitle).findByText('この設定は、先に変更されています。今の値を読み込めませんでした。入力は残っています。')
    expect(saveButton(labTitle).disabled).toBe(true)
    // 古い値と版を「今の値」として出さない。
    expect(card(labTitle).getByText(/今の値：/).textContent).toBe('今の値：読み込めていません')
    fail = false
    fireEvent.click(card(labTitle).getByRole('button', { name: '読み直す' }))
    await waitFor(() => expect(saveButton(labTitle).disabled).toBe(false))
    expect(card(labTitle).getByText(/今の値：/).textContent).toBe('今の値：21日（第1版）')
    await headingFocused(labTitle)
  })

  /** 409 の後の読み直しを、試験が release を呼ぶまで待たせる。 */
  async function conflictWithSlowReread() {
    let release: () => void = () => undefined
    let hold = false
    const gate = new Promise<void>((resolve) => (release = resolve))
    const s = server({
      lab: { value: 14, source: 'stored', revision: 1 },
      put: (_p, apply) => ((hold = true), apply()),
    })
    const plain = globalThis.fetch
    vi.stubGlobal('fetch', async (input: RequestInfo | URL, init?: RequestInit) => {
      if (hold && String(input) === '/api/settings') await gate
      return plain(input, init)
    })
    await open()
    s.rows[LAB] = { value: 21, source: 'stored', revision: 2 }
    enterDays(labTitle, '30')
    enterDays(repickTitle, '60', '架空の理由2')
    send(await confirm(labTitle))
    await card(labTitle).findByText('今の値を読み込んでいます…')
    // 窓を閉じた後の見出しへの移動が済んでから、呼んだ側が次の操作をする。済む前に別の欄へ移ると、後から見出しに戻る。
    await headingFocused(labTitle)
    return async () => {
      await act(async () => release())
      await card(labTitle).findByText(/この設定は、先に変更されています/)
      // 読み直しの後の効果まで流してから、フォーカスを奪っていないことを確かめる。
      await act(async () => {})
    }
  }

  it('409 の後の読み直しの間は古い値を出さない。何も操作しなければ見出しにフォーカスがある', async () => {
    const finish = await conflictWithSlowReread()
    expect(card(labTitle).queryByText(/今の値：/)).toBeNull()
    expect(document.activeElement).toBe(heading(labTitle))
    await finish()
    expect(card(labTitle).getByText(/今の値：/).textContent).toBe('今の値：21日（第2版）')
    expect(document.activeElement).toBe(heading(labTitle))
  })

  it('読み直しの間にもう一方のカードの理由へ移ったら、読み直しが終わってもフォーカスを奪わない', async () => {
    const finish = await conflictWithSlowReread()
    reasonBox(repickTitle).focus()
    await finish()
    expect(document.activeElement).toBe(reasonBox(repickTitle))
  })

  it('読み直しの間にもう一方の確かめの窓を開いたら、読み直しが終わってもフォーカスは窓の中のまま', async () => {
    const finish = await conflictWithSlowReread()
    const dialog = await confirm(repickTitle)
    const cancel = within(dialog).getByRole('button', { name: 'やめる' })
    await waitFor(() => expect(document.activeElement).toBe(cancel))
    await finish()
    expect(document.activeElement).toBe(cancel)
  })

  it('最初の読み込みに失敗して［読み直す］で読めたら、フォーカスは画面の見出しにある', async () => {
    let fail = true
    server({ get: () => (fail ? json({}, 500) : null) })
    render(<CareSettingsScreen canUpdate />)
    const retry = await screen.findByRole('button', { name: '読み直す' })
    retry.focus()
    fail = false
    fireEvent.click(retry)
    await screen.findByRole('region', { name: labTitle })
    expect(document.activeElement).toBe(screen.getByRole('heading', { name: '継続管理の設定' }))
  })

  it('応答がないときは窓を残して言い切らない。前の保存が届いていた送り直しの 409 は、ほかの管理者のせいと言い切らない', async () => {
    let first = true
    server({
      put: (_p, apply) => {
        if (!first) return apply()
        first = false
        apply()
        return Promise.reject(new TypeError('network'))
      },
    })
    await open()
    enterDays(labTitle, '14')
    const dialog = await confirm(labTitle)
    send(dialog)
    await within(dialog).findByText('保存できたかどうか確かめられませんでした。入力は残っています。もう一度［保存する］を押してください。')
    send(dialog)
    await card(labTitle).findByText(/ほかの管理者か、あなたの前の保存/)
    expect(card(labTitle).getByText(/今の値：/).textContent).toBe('今の値：14日（第1版）')
  })

  it('結果が分からないまま［やめる］で閉じたら、今の値を読み直して知らせる', async () => {
    server({ put: (_p, apply) => (apply(), json({}, 500)) })
    await open()
    enterDays(labTitle, '14')
    const dialog = await confirm(labTitle)
    send(dialog)
    await within(dialog).findByText(/確かめられませんでした/)
    fireEvent.click(within(dialog).getByRole('button', { name: 'やめる' }))
    await card(labTitle).findByText('前の保存ができたかどうかは、確かめられていません。今の値を読み直しました。今の値を確かめてください。')
    expect(card(labTitle).getByText(/今の値：/).textContent).toBe('今の値：14日（第1版）')
  })

  it('400：サーバーの形の説明は出さない', async () => {
    server({ put: () => json({ errors: { value: ['{ "days": 1〜180 } の形で指定してください。'] } }, 400) })
    await open()
    enterDays(labTitle, '14')
    send(await confirm(labTitle))
    await card(labTitle).findByText('保存できませんでした。日数と理由を確かめてください。')
    expect(document.body.textContent).not.toContain('の形で指定してください')
  })

  it('403：セッションを問い直し、権限がないと出す', async () => {
    server({ put: () => json({}, 403) })
    const onForbidden = vi.fn()
    render(
      <PatientsEnvContext.Provider value={{ onUnauthorized: () => undefined, onForbidden }}>
        <CareSettingsScreen canUpdate />
      </PatientsEnvContext.Provider>,
    )
    await screen.findByRole('region', { name: labTitle })
    enterDays(labTitle, '14')
    send(await confirm(labTitle))
    await card(labTitle).findByText('この操作の権限がありません。必要なら管理者に頼んでください。')
    expect(onForbidden).toHaveBeenCalled()
  })

  it.each([
    ['500', () => json({}, 500)],
    ['care の行がない', () => json([])],
  ])('読み込めない（%s）ときは「使わない」と出さない', async (_name, get) => {
    server({ get })
    render(<CareSettingsScreen canUpdate />)
    await screen.findByText('継続管理の設定を読み込めませんでした。［読み直す］を押してください。')
    expect(screen.getByRole('button', { name: '読み直す' })).toBeTruthy()
    expect(document.body.textContent).not.toContain('使わない')
  })

  it('読めない保存値（failSafe）は「使わない」と出さず、どちらも選ばずに始め、「使わない」も保存できる', async () => {
    server({ lab: { value: null, source: 'failSafe', revision: 3 } })
    await open()
    expect(card(labTitle).getByText(/今の値：/).textContent).toBe('今の値：読めません（いまは使っていません）')
    expect(card(labTitle).getByText('保存した日数を読めないため、いまは使っていません。日数を確かめて、保存し直してください。')).toBeTruthy()
    expect((card(labTitle).getByLabelText('使わない') as HTMLInputElement).checked).toBe(false)
    expect((card(labTitle).getByLabelText('使う') as HTMLInputElement).checked).toBe(false)
    expect(card(labTitle).getByText('保存できない理由：「使わない」か「使う」を選ぶと保存できます')).toBeTruthy()
    fireEvent.click(card(labTitle).getByLabelText('使わない'))
    fireEvent.change(reasonBox(labTitle), { target: { value: '架空の理由' } })
    const dialog = await confirm(labTitle)
    expect(dialog.textContent).toContain('次の抽出から、検査の結果がない指示を拾いません。')
  })

  it('設定を変える権限がなければ、今の値と説明だけを出す', async () => {
    server({ lab: { value: 14, source: 'stored', revision: 3 } })
    await open(false)
    expect(card(labTitle).getByText(/今の値：/).textContent).toBe('今の値：14日（第3版）')
    expect(card(labTitle).getByText('設定を変える権限が要ります')).toBeTruthy()
    expect(screen.queryByRole('button', { name: '内容を確かめて保存する' })).toBeNull()
    expect(screen.queryByRole('radio')).toBeNull()
    expect(screen.queryByRole('textbox')).toBeNull()
  })

  it.each([
    ['admin', ['settings.read', 'settings.update'], true],
    ['physician', ['patient.basic.read', 'care.task.read', 'care.extraction.run'], false],
    ['nurse', ['patient.basic.read', 'care.task.read', 'care.extraction.run'], false],
    ['clerk', ['patient.basic.read', 'care.task.read', 'care.extraction.run'], false],
    ['dietitian', ['patient.basic.read', 'care.task.read'], false],
  ])('行き先の「継続管理の設定」は settings.read があるときだけ（%s）', async (role, permissions, shown) => {
    server()
    const session = { userId: 'dev-x', displayName: '試験 職員', roles: [role], permissions, idleTimeoutSeconds: 600, environment: null } as Session
    render(<Workspace session={session} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={async () => undefined} />)
    await act(async () => {})
    const nav = within(screen.getByRole('navigation', { name: '業務の行き先' }))
    expect(nav.queryByRole('button', { name: '継続管理の設定' }) !== null).toBe(shown)
  })
})
