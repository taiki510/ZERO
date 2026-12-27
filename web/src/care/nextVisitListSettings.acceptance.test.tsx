// #561（M5-07「次回の目安」による抽出、リスクA）：対応候補の一覧（K1）と「設定：継続管理」の受入試験。実装より先に、実装者とは別に qa が書いた（実装前の受入テスト）。
// 確かめるもの：【画面の設計】第1版の5節（欄の名前・見出しの下の文・表の上の1行）・6節（設定のカード）と、確かめの推奨 R2・R4・R10。
// 第2版の10節：次回の目安の日数のカードは、K2 の節・管理栄養士への案内・閉じる窓の文と同じ PR かその後で出す。
//   その3つは nextVisitDetail・nextVisitClose の受入試験が確かめるので、カードだけを足した実装は、この3つのファイルをまとめて流すと落ちる。
// 一覧が画面に収まるか（V-15）は web/e2e/next-visit-follow-up.e2e.ts。推測した点（P1〜P4）は nextVisitKit.test.tsx の頭。
import { act, cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { CareSettingsScreen } from './CareSettingsScreen'
import { choose, conditionsOf, deferred, dialogText, json, lost, openClose, openList, labTask, p1, reset, screenText, squeeze, VISIT, visitTask, type Json, type Use } from './nextVisitKit.test'

afterEach(reset)

const OLD_NAME = '条件に当たり続けている患者'
const NEW_NAME = '閉じた後も残っている患者'

// ======================= 5節 K1 =======================

const still = (over: Json = {}): Json => ({
  enrollmentId: 'en-1', patientKey: p1.patientKey, patient: p1, kind: VISIT, closedTaskId: 't-1', closedStatus: 'done', closedOutcome: 'other', closedAt: '2026-11-20T03:00:00Z',
  text: '閉じた後も条件に当たり続けているか、拾った理由が残っている（拾い直しの日数を使っていないか、まだ満たない）', ...over,
})

describe('5節 K1：欄の名前と、担当が付いていないことの知らせ（HZ-244）', () => {
  it('件数の行と見出しが「閉じた後も残っている患者」になり、行の文はサーバーのまま。1件以上のとき、担当がないことと、要るときにすること（R4）を書く', async () => {
    await openList({ tasks: [visitTask()], still: [still()] })
    expect(screenText()).toContain(`${NEW_NAME}1件`)
    const section = screen.getByRole('heading', { name: NEW_NAME }).closest('section')!
    const text = squeeze(section.textContent)
    const base = '担当は付いていません。閉じた作業を開いて、予約や連絡がまだ要るかを確かめてください。'
    expect(text.startsWith(NEW_NAME + base)).toBe(true) // 見出しの下・行の上
    expect(text).toContain(squeeze(still().text as string))
    const lead = text.slice(0, text.indexOf('架空夏男'))
    expect(lead).toMatch(/本体で.*予約/) // R4
    expect(lead).toMatch(/医師に.*目安/) // R4
    expect(within(section).getByRole('button', { name: '閉じた作業を開く' })).toBeTruthy()
    expect(screenText()).not.toContain(OLD_NAME)
  })

  it('0件のときは、名前だけが替わり、知らせの文は出ない', async () => {
    await openList({ tasks: [visitTask()] })
    expect(screenText()).toContain(`${NEW_NAME}0件`)
    expect(screen.getByRole('heading', { name: NEW_NAME })).toBeTruthy()
    expect(screenText()).not.toContain('担当は付いていません')
    expect(screenText()).not.toContain(OLD_NAME)
  })

  it('R10：検査の結果なしの作業を閉じる窓の文も、同じ名前に替わる（同じ欄を2つの名前で呼ばない）', async () => {
    const { dialog } = await openClose({ tasks: [labTask()] })
    choose(dialog, /その他/)
    expect(dialogText(dialog)).toContain(`「${NEW_NAME}」に出ます`)
    expect(dialogText(dialog)).not.toContain(OLD_NAME)
  })
})

describe('5節 K1：表の上の1行（拾えない漏れ。HZ-202）', () => {
  const GUIDE = '次回の目安も予約もない患者、別の用件の予約がある患者'
  const line = async (used: readonly Use[]) => {
    await openList({ tasks: [visitTask()], used })
    return squeeze(screen.getByText(/^ここに出ない漏れもあります/).textContent)
  }
  it.each([
    ['次回の目安＋予定の超過＋検査', ['guide', 'overdue', 'lab'], `${GUIDE}、次の受診がまだない検査の指示`],
    ['次回の目安＋予定の超過', ['guide', 'overdue'], `${GUIDE}、検査の結果がない指示`],
  ] as [string, Use[], string][])('%s：目安の例が出る', async (_label, used, examples) => {
    expect(await line(used)).toBe(squeeze(`ここに出ない漏れもあります（${examples}など）`))
  })

  it.each([
    ['次回の目安だけ', ['guide'], '検査の結果がない指示'],
    ['次回の目安＋検査', ['guide', 'lab'], '次の受診がまだない検査の指示'],
  ] as [string, Use[], string][])('R2：%s（予定の超過を使わない）では、予約したが来院しなかった患者も拾えないと書く', async (_label, used, lab) => {
    const text = await line(used)
    for (const part of ['次回の目安も予約もない患者', '別の用件の予約がある患者', '予約したが来院しなかった患者', lab]) expect(text).toContain(part)
    expect(text).toMatch(/^ここに出ない漏れもあります（.*など）$/)
  })

  it('最終受診からの期間を使うときは、目安の条件を足しても今の文のまま', async () => {
    for (const used of [['guide', 'since', 'overdue', 'lab'], ['guide', 'since']] as Use[][]) {
      const withC4 = await line(used)
      cleanup()
      expect(withC4).toBe(await line(used.filter((u) => u !== 'guide')))
      expect(withC4).toContain('別の用件の受診や予約がある患者')
      cleanup()
    }
  })

  it('次回の目安だけを使う医療機関で、設定が読めないときは「何も拾っていない」と書く', async () => {
    await openList({ tasks: [], conditions: conditionsOf([], 'failsafe') })
    expect(screenText()).toContain('いまは何も拾っていません（抽出の条件の設定が読めないため）。')
  })
})

// ======================= 6節 設定：継続管理 =======================

const GUIDE_KEY = 'care.extraction.next_visit_overdue_days'
const LAB_KEY = 'care.extraction.lab_overdue_days'
const REPICK_KEY = 'care.extraction.repick_after_close_days'
const guideTitle = '次回の目安を過ぎた患者を拾う日数'
const labTitle = '検査の結果がない指示を拾う日数'
const repickTitle = '対応済みにした後の拾い直しの日数'

type Row = { value: number | null; source: string; revision: number }
type Put = { url: string; body: { value: { days?: number; off?: boolean }; expectedRevision: number; reason: string } }
const unset: Row = { value: null, source: 'default', revision: 0 }
const stored = (value: number | null, revision = 1): Row => ({ value, source: 'stored', revision })

/** 偽のサーバー。GET・PUT /api/settings の項目名と符号は、本物の応答（source は stored・default・failSafe）と同じ。 */
function settings(options: { rows?: Record<string, Row>; get?: (nth: number) => Response | Promise<Response> | undefined; put?: (p: Put, apply: () => Response, nth: number) => Response | Promise<Response> } = {}) {
  const rows: Record<string, Row> = { [GUIDE_KEY]: unset, [LAB_KEY]: unset, [REPICK_KEY]: unset, ...options.rows }
  const max: Record<string, number> = { [GUIDE_KEY]: 365, [LAB_KEY]: 180, [REPICK_KEY]: 365 }
  const puts: Put[] = []
  let gets = 0
  const all = () => json(Object.keys(rows).map((key) => ({ key, category: 'clinicalRule', valueType: 'integer', min: 1, max: max[key], unit: 'day', defaultValue: null, ...rows[key] })))
  vi.stubGlobal('fetch', vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input)
    if (url === '/api/settings') return (await options.get?.(++gets)) ?? all()
    if (init?.method !== 'PUT') return json({}, 404)
    const put: Put = { url, body: JSON.parse(String(init.body)) as Put['body'] }
    puts.push(put)
    const key = url.replace('/api/settings/', '')
    const apply = () => {
      if (rows[key].revision !== put.body.expectedRevision) return json({ title: 'x', status: 409, revision: rows[key].revision }, 409)
      rows[key] = stored(put.body.value.days ?? null, rows[key].revision + 1)
      return json({ key, value: put.body.value, revision: rows[key].revision })
    }
    return options.put ? options.put(put, apply, puts.length) : apply()
  }))
  return { rows, puts, all }
}
async function openSettings(canUpdate = true) {
  render(<CareSettingsScreen canUpdate={canUpdate} />)
  await screen.findByRole('region', { name: guideTitle })
}
const card = (title: string) => within(screen.getByRole('region', { name: title }))
const days = (title: string) => card(title).getByLabelText(`${title}（日数）`) as HTMLInputElement
const reason = (title: string) => card(title).getByLabelText(/変える理由/) as HTMLTextAreaElement
const save = (title: string) => card(title).getByRole('button', { name: '内容を確かめて保存する' }) as HTMLButtonElement
const current = (title: string) => card(title).getByText(/今の値：/).textContent
/** next が null なら「使わない」。 */
function enter(title: string, next: string | null, why = '架空の医師が決めた日数') {
  fireEvent.click(card(title).getByLabelText(next === null ? '使わない' : '使う'))
  if (next !== null) fireEvent.change(days(title), { target: { value: next } })
  fireEvent.change(reason(title), { target: { value: why } })
}
async function confirm(title: string) {
  fireEvent.click(save(title))
  return screen.findByRole('dialog', { name: `${title}を保存する` })
}
const send = (dialog: HTMLElement) => fireEvent.click(within(dialog).getByRole('button', { name: '保存する' }))

describe('6節 設定：次回の目安の日数のカード', () => {
  it('並びは 次回の目安 → 検査の結果 → 拾い直し。保存したことがなければ「使わない」で、勧める日数・例を出さない（ADR-0014）', async () => {
    settings()
    await openSettings()
    const titles = screen.getAllByRole('heading').map((h) => h.textContent)
    expect(titles.filter((t) => [guideTitle, labTitle, repickTitle].includes(t ?? ''))).toEqual([guideTitle, labTitle, repickTitle])
    expect(current(guideTitle)).toBe('今の値：使わない（まだ変更していません）')
    expect((card(guideTitle).getByLabelText('使わない') as HTMLInputElement).checked).toBe(true)
    expect(days(guideTitle).value).toBe('')
    expect(days(guideTitle).placeholder).toBe('')
    for (const text of [
      '医師が記録した次回の目安の日から、この日数以上たっても、目安の後の予約がない患者を拾います。日数は医師が決めてください。1〜365日。使わないときは「使わない」を選びます。',
      '継続管理の台帳の患者だけに効きます。本体の「次回の目安・予約なし」の一覧の印には効きません。',
    ])
      expect(card(guideTitle).getByText(text)).toBeTruthy()
    expect(screen.getByText('受診中断を拾うほかの日数（予定の超過、最終受診からの期間）は、この画面ではまだ変えられません。')).toBeTruthy()
    expect(screenText()).not.toContain('受診中断を拾う日数は、この画面ではまだ変えられません。')
    expect(screenText()).toContain(`「${NEW_NAME}」に出ます。`) // 拾い直しのカードの文（R10）
    expect(screenText()).not.toContain(OLD_NAME)
  })

  it('範囲（1〜365）の外と整数でない値は送らない', async () => {
    const { puts } = settings()
    await openSettings()
    for (const bad of ['0', '366', '1.5', '-1', '']) {
      enter(guideTitle, bad)
      expect(save(guideTitle).disabled).toBe(true)
    }
    for (const good of ['1', '365']) {
      enter(guideTitle, good)
      expect(save(guideTitle).disabled).toBe(false)
    }
    expect(puts).toHaveLength(0)
  })

  const picks = (n: number) => `次の抽出から、次回の目安の日から${n}日以上たっても、目安の後の予約がない患者を拾います。`
  const MORE = 'すでにその日数を過ぎている患者も拾うので、作業が増えることがあります。'
  const KEPT = '開いている作業は消えません。'
  it.each([
    ['使わない → 14日', unset, '14', '使わない', '14日', picks(14) + MORE, { days: 14 }, 0],
    ['14日 → 7日', stored(14), '7', '14日', '7日', picks(7) + MORE, { days: 7 }, 1],
    ['14日 → 28日', stored(14), '28', '14日', '28日', picks(28) + KEPT, { days: 28 }, 1],
    ['14日 → 使わない', stored(14), null, '14日', '使わない', `次の抽出から、次回の目安では患者を拾いません。${KEPT}`, { off: true }, 1],
    ['読めない → 14日', { value: null, source: 'failSafe', revision: 3 }, '14', '読めません', '14日', picks(14) + MORE, { days: 14 }, 3],
  ] as [string, Row, string | null, string, string, string, Json, number][])('確かめの窓：%s', async (_label, before, next, was, will, effect, value, revision) => {
    const { puts } = settings({ rows: { [GUIDE_KEY]: before } })
    await openSettings()
    enter(guideTitle, next)
    const dialog = await confirm(guideTitle)
    const text = squeeze(dialog.textContent)
    expect(text).toContain(`今の値：${was}`)
    expect(text).toContain(`新しい値：${will}`)
    expect(text).toContain(squeeze(`保存すると：${effect}`))
    expect(text.includes(MORE)).toBe(effect.includes(MORE))
    expect(text.includes(KEPT)).toBe(effect.includes(KEPT))
    send(dialog)
    await waitFor(() => expect(puts).toHaveLength(1))
    expect(puts[0]).toEqual({ url: `/api/settings/${GUIDE_KEY}`, body: { value, expectedRevision: revision, reason: '架空の医師が決めた日数' } })
  })

  it('保存しても、ほかのカードの書きかけの日数・理由・版は変わらない。ほかのカードの保存でも、目安の書きかけは消えない', async () => {
    const { rows, puts } = settings()
    await openSettings()
    enter(guideTitle, '14')
    enter(labTitle, '21', '架空の理由（検査）')
    enter(repickTitle, '60', '架空の理由（拾い直し）')
    rows[REPICK_KEY] = stored(90, 5) // ほかの管理者が、拾い直しを先に変えていた
    send(await confirm(guideTitle))
    await card(guideTitle).findByText(/^保存しました（\d\d:\d\d）。次の抽出から効きます。$/)
    expect(current(guideTitle)).toBe('今の値：14日（第1版）')
    expect([days(labTitle).value, reason(labTitle).value]).toEqual(['21', '架空の理由（検査）'])
    expect([days(repickTitle).value, reason(repickTitle).value]).toEqual(['60', '架空の理由（拾い直し）'])
    enter(guideTitle, '28', '架空の2回目の理由')
    send(await confirm(labTitle))
    await card(labTitle).findByText(/^保存しました/)
    expect([days(guideTitle).value, reason(guideTitle).value]).toEqual(['28', '架空の2回目の理由'])
    // 目安の保存で拾い直しの版だけが新しくなっていない（なっていると、ほかの管理者の変更を 409 なしで上書きする）
    send(await confirm(repickTitle))
    await waitFor(() => expect(puts).toHaveLength(3))
    expect(puts[2].body.expectedRevision).toBe(0)
    await card(repickTitle).findByText(/この設定は、先に変更されています/)
  })

  it('409 の後の読み直しを待つ間：古い値を出さず、検査のカードへ移ってもフォーカスを奪わない。終わると今の値と入力が並ぶ', async () => {
    const slow = deferred<undefined>()
    const s = settings({ rows: { [GUIDE_KEY]: stored(14) }, get: (nth) => (nth === 2 ? slow.promise.then(() => s.all()) : undefined) })
    await openSettings()
    enter(guideTitle, '28')
    s.rows[GUIDE_KEY] = stored(21, 2)
    send(await confirm(guideTitle))
    await card(guideTitle).findByText('今の値を読み込んでいます…')
    expect(card(guideTitle).queryByText(/今の値：/)).toBeNull()
    expect(save(guideTitle).disabled).toBe(true)
    // 窓を閉じた後の見出しへの移動は、描画の後の効果で起きる。済む前に別の欄へ移ると、後から見出しに戻る（#714）
    await waitFor(() => expect(document.activeElement).toBe(card(guideTitle).getByRole('heading', { name: guideTitle })))
    reason(labTitle).focus()
    await act(async () => slow.resolve(undefined))
    await card(guideTitle).findByText(/この設定は、先に変更されています/)
    // 読み直しの後の効果まで流してから、フォーカスを奪っていないことを確かめる
    await act(async () => {})
    expect(current(guideTitle)).toBe('今の値：21日（第2版）')
    expect(days(guideTitle).value).toBe('28')
    expect(document.activeElement).toBe(reason(labTitle))
  })

  it.each([
    ['応答が届かない', lost],
    ['500', () => json({}, 500)],
  ])('結果が分からない（%s。前の保存は届いていた）：言い切らず、送り直しの 409 で今の値を出す', async (_label, answer) => {
    const { puts } = settings({
      put: (_p, apply, nth) => {
        const applied = apply()
        return nth === 1 ? answer() : applied
      },
    })
    await openSettings()
    enter(guideTitle, '14')
    const dialog = await confirm(guideTitle)
    send(dialog)
    await within(dialog).findByText('保存できたかどうか確かめられませんでした。入力は残っています。もう一度［保存する］を押してください。')
    send(dialog)
    await card(guideTitle).findByText(/ほかの管理者か、あなたの前の保存/)
    expect(current(guideTitle)).toBe('今の値：14日（第1版）')
    expect(puts.map((p) => p.body)).toEqual([puts[0].body, puts[0].body])
  })

  it('二度押しでも1回だけ送る', async () => {
    const slow = deferred<undefined>()
    const { puts } = settings({ put: (_p, apply) => slow.promise.then(() => apply()) })
    await openSettings()
    enter(guideTitle, '14')
    const dialog = await confirm(guideTitle)
    const button = within(dialog).getByRole('button', { name: '保存する' })
    fireEvent.click(button)
    fireEvent.click(button)
    await act(async () => slow.resolve(undefined))
    await card(guideTitle).findByText(/^保存しました/)
    expect(puts).toHaveLength(1)
  })

  it('設定を変える権限がなければ、今の値と説明だけを出し、保存の操作を出さない', async () => {
    settings({ rows: { [GUIDE_KEY]: stored(14, 3) } })
    await openSettings(false)
    expect(current(guideTitle)).toBe('今の値：14日（第3版）')
    expect(card(guideTitle).getByText('設定を変える権限が要ります')).toBeTruthy()
    expect(card(guideTitle).queryByRole('button')).toBeNull()
    expect(card(guideTitle).queryByRole('radio')).toBeNull()
  })
})
