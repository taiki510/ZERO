// 共通部品の試験（#664）：状態ごとの表示、キーボード操作、状態の印は文字で出ること。架空の値だけを使う。
// 決まり：docs/specs/visual-design.md 5節、docs/specs/ui-guidelines.md 4節（UI-4-1）・6節（UI-6-9・6-10）・7節（UI-7-1・7-6・7-8）。
import { act, cleanup, fireEvent, render, screen, within } from '@testing-library/react'
import { useState } from 'react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { UiBook } from './book/UiBook'
import { Button } from './Button'
import { Candidates, type CandidatesStatus } from './Candidates'
import { Dialog, DialogActions, DialogCannot, DialogPatient } from './Dialog'
import { Notice } from './Notice'
import { Panel } from './Panel'
import { PatientNumber } from './PatientNumber'
import { Mark, StateLabel, type StateKind } from './StateLabel'
import { Table, type Column } from './Table'
import { Tabs } from './Tabs'
import { TextField } from './TextField'
import { ZeroLook } from './ZeroLook'

afterEach(() => cleanup())

describe('UI-4-1：状態のラベルは文字で出す（色・形だけにしない）', () => {
  const kinds: [StateKind, string | undefined, string][] = [
    ['draft', undefined, '下書き'],
    ['confirmed', undefined, '確定'],
    ['acknowledged', undefined, '確認済み'],
    ['voided', undefined, '取消'],
    ['unconfirmed', undefined, '未確認'],
    ['corrected', '訂正あり（第2版）', '訂正あり（第2版）'],
    ['superseded', '訂正済み（第2版に置き換え）', '訂正済み（第2版に置き換え）'],
    ['proxy', '代行入力・未確定（入力：架空 看子、指示：架空 一郎 医師）', '代行入力・未確定（入力：架空 看子、指示：架空 一郎 医師）'],
    ['verbal', '口頭指示・未追認（指示：架空 一郎 医師、実施：架空 看子）', '口頭指示・未追認（指示：架空 一郎 医師、実施：架空 看子）'],
    ['plain', '受付済み', '受付済み'],
  ]
  it.each(kinds)('UI-4-1：%s は「%s」を渡すと、文字を HTML の中に出す（::before にしない）', (kind, text, expected) => {
    const { container } = render(
      // 種類ごとに文字を渡す・省く（省けるのは ui-guidelines.md 4節の決まった文字を持つ種類だけ）。
      text === undefined ? <StateLabel kind={kind as 'draft'} /> : <StateLabel kind={kind as 'plain'}>{text}</StateLabel>,
    )
    const label = container.querySelector(`[data-state="${kind}"]`)
    expect(label?.textContent).toBe(expected)
  })

  it('UI-4-2：同じ状態は同じ文字と同じ形（下書き系・取消系はそれぞれ同じ形のクラス）', () => {
    const { container } = render(
      <>
        <StateLabel kind="draft" />
        <StateLabel kind="proxy">代行入力・未確定</StateLabel>
        <StateLabel kind="verbal">口頭指示・未追認</StateLabel>
        <StateLabel kind="voided" />
        <StateLabel kind="superseded">置き換え済み（第2版）</StateLabel>
      </>,
    )
    const cls = (k: string) => container.querySelector(`[data-state="${k}"]`)?.className
    expect(cls('proxy')).toBe(cls('draft'))
    expect(cls('verbal')).toBe(cls('draft'))
    expect(cls('superseded')).toBe(cls('voided'))
    expect(cls('draft')).not.toBe(cls('voided'))
  })

  it('UI-4-1：文字が空でも、色・形だけの印にせず「不明な状態」「不明な印」と文字で出す', () => {
    const { container } = render(
      <>
        <StateLabel kind="plain">{'  '}</StateLabel>
        <Mark kind="neutral">{''}</Mark>
      </>,
    )
    expect(container.querySelector('[data-state="plain"]')?.textContent).toBe('不明な状態')
    expect(container.querySelector('[data-mark="neutral"]')?.textContent).toBe('不明な印')
  })

  it('UI-3-4・3-5：印は文字で出し、アレルギーの3つ（あり・未確認・なし）と同姓同名の印は、それぞれ別の形', () => {
    const { container } = render(
      <>
        <Mark kind="identity">同じ読みの患者あり</Mark>
        <Mark kind="allergy">アレルギー：あり（薬 1件）</Mark>
        <Mark kind="caution">アレルギー：未確認</Mark>
        <Mark kind="neutral">アレルギー：なし（確認済み）</Mark>
      </>,
    )
    const marks = [...container.querySelectorAll('[data-mark]')]
    expect(marks.map((m) => m.textContent)).toEqual(['同じ読みの患者あり', 'アレルギー：あり（薬 1件）', 'アレルギー：未確認', 'アレルギー：なし（確認済み）'])
    expect(new Set(marks.map((m) => m.className)).size).toBe(4)
  })
})

describe('知らせ（UI-6-9）', () => {
  it('UI-6-9：今の画面の見た目（既定）は、移す前と同じ形（.notice・role・「エラー：」の見出し）', () => {
    const { container } = render(
      <>
        <Notice kind="error">保存できませんでした。</Notice>
        <Notice kind="info">お知らせの文。</Notice>
      </>,
    )
    expect(container.innerHTML).toBe(
      '<div class="notice notice-error" role="alert"><strong class="notice-label">エラー：</strong>保存できませんでした。</div>' +
        '<div class="notice notice-info" role="status"><strong class="notice-label">お知らせ：</strong>お知らせの文。</div>',
    )
  })

  it('UI-6-9：見た目の決まりの形では、見出しの文字を HTML に置き、誤りは alert・注意と完了は status・お知らせは役割なし', () => {
    render(
      <ZeroLook>
        <Notice kind="error">保存できませんでした。</Notice>
        <Notice kind="warning">保存していない入力があります。</Notice>
        <Notice kind="done">保存しました（10:12）。</Notice>
        <Notice kind="info">まだ診察を始めていません。</Notice>
      </ZeroLook>,
    )
    expect(screen.getByRole('alert').textContent).toBe('エラー保存できませんでした。')
    expect(screen.getAllByRole('status').map((s) => s.querySelector('strong')?.textContent)).toEqual(['注意', '完了'])
    const info = screen.getByText('まだ診察を始めていません。').closest('[data-kind]')
    expect(info?.getAttribute('role')).toBeNull()
    expect(info?.querySelector('strong')?.textContent).toBe('お知らせ')
  })
})

describe('患者IDの表示（UI-3-9・UI-8-5）', () => {
  it('今の画面の見た目（既定）は .patient-number のまま、7桁にそろえる', () => {
    const { container } = render(<PatientNumber value="101" />)
    expect(container.innerHTML).toBe('<span class="patient-number">0000101</span>')
  })
})

describe('ボタン（5.1節）', () => {
  it('UI-5-7・VD-5-3：押せないときは、押せない理由を文字で出し、ボタンの説明に結び付ける', () => {
    render(
      <Button variant="heavy" disabled disabledReason="理由を入れると押せます">
        取消にする
      </Button>,
    )
    const button = screen.getByRole('button', { name: '取消にする' })
    expect(button).toHaveProperty('disabled', true)
    expect(button.getAttribute('type')).toBe('button')
    expect(document.getElementById(button.getAttribute('aria-describedby') ?? '')?.textContent).toBe('理由を入れると押せます')
  })

  it('UI-5-6：Enter を押し続けたときの繰り返しは受けない。最初の Enter と、ほかのキーは止めず、画面が渡した onKeyDown も呼ぶ', () => {
    const onKeyDown = vi.fn()
    render(<Button onKeyDown={onKeyDown}>記録する</Button>)
    const button = screen.getByRole('button', { name: '記録する' })
    const passes = (key: string, repeat: boolean) => fireEvent.keyDown(button, { key, repeat })
    expect([passes('Enter', false), passes('Enter', true), passes('ArrowDown', true), passes('Tab', true)]).toEqual([true, false, true, true])
    expect(onKeyDown).toHaveBeenCalledTimes(4)
  })

  it('UI-5-6：送信中は「確定しています…」に変えて押せなくし、二度押しを受けない', () => {
    const onClick = vi.fn()
    render(
      <Button variant="heavy" busy busyText="確定しています…" onClick={onClick}>
        確定する
      </Button>,
    )
    const button = screen.getByRole('button', { name: '確定しています…' })
    expect(button).toHaveProperty('disabled', true)
    fireEvent.click(button)
    expect(onClick).not.toHaveBeenCalled()
  })

  it('VD-5-1：主な操作・通常・控えめ・重い操作は、それぞれ別の形（クラス）', () => {
    render(
      <>
        <Button variant="primary">下書きを保存する</Button>
        <Button>薬を足す</Button>
        <Button variant="quiet">O欄に引用</Button>
        <Button variant="heavy">確定する</Button>
      </>,
    )
    const classes = screen.getAllByRole('button').map((b) => b.className)
    expect(new Set(classes).size).toBe(4)
  })
})

describe('入力欄（5.2節。UI-6-4）', () => {
  it('UI-6-4：ラベル・条件・誤りの文を欄に結び付け、誤りは aria-invalid で示す。単位は欄の外に文字で出す', () => {
    render(<TextField label="日数" unit="日分" hint="半角の数字" error="日数は半角の数字で入れてください（例：28）。" defaultValue="２８日" />)
    const input = screen.getByLabelText('日数')
    expect(input.getAttribute('aria-invalid')).toBe('true')
    const described = (input.getAttribute('aria-describedby') ?? '').split(' ').map((id) => document.getElementById(id)?.textContent)
    expect(described).toEqual(['日数は半角の数字で入れてください（例：28）。', '半角の数字'])
    expect(screen.getByText('日分')).toBeTruthy()
  })

  it('誤りがないときは aria-invalid を付けず、条件だけを結び付ける', () => {
    render(<TextField label="患者ID" hint="7桁の数字" error={null} />)
    const input = screen.getByLabelText('患者ID')
    expect(input.getAttribute('aria-invalid')).toBeNull()
    expect(document.getElementById(input.getAttribute('aria-describedby') ?? '')?.textContent).toBe('7桁の数字')
  })
})

describe('区切りの枠（5.6節）', () => {
  it('UI-4-1：下書きの面は、地の色だけでなく「下書き」の文字を見出しの横に出す', () => {
    render(
      <Panel title="記録（医師）" draft>
        <p>本文</p>
      </Panel>,
    )
    const panel = screen.getByRole('region', { name: '記録（医師）' })
    expect(within(panel).getByText('下書き')).toBeTruthy()
  })
})

type Row = { id: string; name: string; voided?: boolean }
const rows: Row[] = [
  { id: 'a', name: '架空 五月' },
  { id: 'b', name: '架空 春子' },
  { id: 'c', name: '架空 三郎', voided: true },
]
const columns: Column<Row>[] = [
  { key: 'name', header: '氏名', cell: (r) => r.name },
  { key: 'state', header: '状態', cell: (r) => (r.voided === true ? <StateLabel kind="voided" /> : <StateLabel kind="plain">受付済み</StateLabel>) },
]

function TableHarness({ onOpen }: { onOpen: (r: Row) => void }) {
  const [selected, setSelected] = useState<string | null>(null)
  return <Table caption="本日の受付" columns={columns} rows={rows} rowKey={(r) => r.id} rowLabel={(r) => r.name} emptyText="本日の受付はありません（絞り込み：すべて）" selectedKey={selected} isVoided={(r) => r.voided === true} onSelect={(r) => setSelected(r.id)} onOpen={onOpen} />
}

describe('表（5.5節。UI-7-1）', () => {
  it('UI-7-1：表に1回の Tab で入り（止まりは1行だけ）、↑↓・Home・End で行を移る', () => {
    render(<TableHarness onOpen={() => undefined} />)
    const [first, second, third] = screen.getAllByRole('row').slice(1)
    expect([first, second, third].map((r) => r?.tabIndex)).toEqual([0, -1, -1])
    first?.focus()
    fireEvent.keyDown(first!, { key: 'ArrowDown' })
    expect(document.activeElement).toBe(second)
    fireEvent.keyDown(second!, { key: 'End' })
    expect(document.activeElement).toBe(third)
    fireEvent.keyDown(third!, { key: 'ArrowDown' })
    expect(document.activeElement).toBe(third)
    fireEvent.keyDown(third!, { key: 'Home' })
    expect(document.activeElement).toBe(first)
  })

  it('5.5節：Space で選ぶと、選んだ行に「選択中」の文字と aria-selected が付く（色だけにしない）。Enter で開く', () => {
    const onOpen = vi.fn()
    render(<TableHarness onOpen={onOpen} />)
    const row = screen.getByRole('row', { name: '架空 春子' })
    row.focus()
    fireEvent.keyDown(row, { key: ' ' })
    expect(row.getAttribute('aria-selected')).toBe('true')
    expect(within(row).getByText('選択中')).toBeTruthy()
    expect(screen.getAllByText('選択中')).toHaveLength(1)
    fireEvent.keyDown(row, { key: 'Enter' })
    expect(onOpen).toHaveBeenCalledWith(rows[1])
  })

  it('5.5節・#1310：「選択中」は、指定のない表では先頭の列に、showsSelected の列がある表ではその列に、ますの中身の後で1つだけ出る', () => {
    const cellsOf = (shown: Column<Row>[]) => {
      render(<Table caption="本日の受付" columns={shown} rows={rows} rowKey={(r) => r.id} rowLabel={(r) => r.name} emptyText="なし" selectedKey="b" onSelect={() => undefined} />)
      const texts = screen.getAllByRole('row').slice(1).map((r) => within(r).getAllByRole('cell').map((c) => c.textContent))
      cleanup()
      return texts
    }
    expect(cellsOf(columns)).toEqual([['架空 五月', '受付済み'], ['架空 春子選択中', '受付済み'], ['架空 三郎', '取消']])
    expect(cellsOf(columns.map((c) => (c.key === 'state' ? { ...c, showsSelected: true } : c)))).toEqual([['架空 五月', '受付済み'], ['架空 春子', '受付済み選択中'], ['架空 三郎', '取消']])
  })

  it('UI-4-3：取消の行は、地の色に加えて状態の列に「取消」の文字が出る', () => {
    render(<TableHarness onOpen={() => undefined} />)
    expect(within(screen.getByRole('row', { name: '架空 三郎' })).getByText('取消')).toBeTruthy()
  })

  it('UI-6-10：空のときは、空であることと絞り込みの条件を文字で出す', () => {
    render(<Table caption="本日の受付" columns={columns} rows={[]} rowKey={(r) => r.id} rowLabel={(r) => r.name} emptyText="本日の受付はありません（絞り込み：診察待ち）" />)
    expect(screen.getByText('本日の受付はありません（絞り込み：診察待ち）')).toBeTruthy()
  })
})

describe('タブ（5.6節。UI-7-1）', () => {
  function TabsHarness() {
    const [tab, setTab] = useState('rx')
    return (
      <Tabs
        label="指示の面"
        selectedId={tab}
        onSelect={setTab}
        tabs={[
          { id: 'rx', label: '処方（下書き 2）', panel: <p>処方の中身</p> },
          { id: 'lab', label: '検査の指示（0）', panel: <p>検査の中身</p> },
          { id: 'doc', label: '文書', panel: <p>文書の中身</p> },
        ]}
      />
    )
  }

  it('UI-7-1：←→ で移って選び、Home・End で端へ。選んでいるタブだけが Tab の止まりで、中身が入れ替わる', () => {
    render(<TabsHarness />)
    const rx = screen.getByRole('tab', { name: '処方（下書き 2）' })
    expect(rx.getAttribute('aria-selected')).toBe('true')
    expect(screen.getAllByRole('tab').map((t) => t.tabIndex)).toEqual([0, -1, -1])
    rx.focus()
    fireEvent.keyDown(rx, { key: 'ArrowRight' })
    const lab = screen.getByRole('tab', { name: '検査の指示（0）' })
    expect(document.activeElement).toBe(lab)
    expect(lab.getAttribute('aria-selected')).toBe('true')
    expect(screen.getByRole('tabpanel').textContent).toBe('検査の中身')
    fireEvent.keyDown(lab, { key: 'End' })
    expect(screen.getByRole('tab', { name: '文書' }).getAttribute('aria-selected')).toBe('true')
    fireEvent.keyDown(document.activeElement!, { key: 'ArrowRight' })
    expect(document.activeElement).toBe(screen.getByRole('tab', { name: '処方（下書き 2）' }))
    fireEvent.keyDown(document.activeElement!, { key: 'ArrowLeft' })
    expect(screen.getByRole('tabpanel').textContent).toBe('文書の中身')
  })
})

type Drug = { code: string; name: string }
const drugs: Drug[] = [
  { code: 'ZX0001', name: '架空薬A錠' },
  { code: 'ZX0002', name: '架空薬B錠' },
]

function CandidatesHarness({ status = 'ready', items = drugs, onPick }: { status?: CandidatesStatus; items?: Drug[]; onPick: (d: Drug) => void }) {
  const [value, setValue] = useState('架空')
  return (
    <Candidates
      label="薬"
      hint="2文字以上で探します"
      value={value}
      onChange={setValue}
      status={status}
      items={items}
      itemKey={(d) => d.code}
      renderItem={(d) => `${d.name}　${d.code}`}
      onPick={onPick}
      emptyText="該当する薬はありません（「架空」で探しました）"
      loadingText="薬の候補を読み込んでいます…"
      failedText="薬の候補を読み込めませんでした。"
    />
  )
}

describe('候補の一覧（UI-7-1・UI-7-8・UI-6-10）', () => {
  it('UI-7-1：↓↑ で候補を移り（aria-activedescendant と aria-selected）、Enter で選ぶ', () => {
    const onPick = vi.fn()
    render(<CandidatesHarness onPick={onPick} />)
    const input = screen.getByRole('combobox', { name: '薬' })
    const options = screen.getAllByRole('option')
    expect(input.getAttribute('aria-activedescendant')).toBe(options[0]?.id)
    fireEvent.keyDown(input, { key: 'ArrowDown' })
    expect(input.getAttribute('aria-activedescendant')).toBe(options[1]?.id)
    expect(options[1]?.getAttribute('aria-selected')).toBe('true')
    fireEvent.keyDown(input, { key: 'ArrowDown' })
    expect(input.getAttribute('aria-activedescendant')).toBe(options[1]?.id)
    fireEvent.keyDown(input, { key: 'ArrowUp' })
    fireEvent.keyDown(input, { key: 'Enter' })
    expect(onPick).toHaveBeenCalledWith(drugs[0])
  })

  it('UI-7-8：日本語の変換を確定する Enter では選ばない', () => {
    const onPick = vi.fn()
    render(<CandidatesHarness onPick={onPick} />)
    const input = screen.getByRole('combobox', { name: '薬' })
    fireEvent.keyDown(input, { key: 'Enter', isComposing: true })
    fireEvent.keyDown(input, { key: 'Enter', keyCode: 229 })
    expect(onPick).not.toHaveBeenCalled()
  })

  it('Esc で一覧を閉じ、入力が変わったらまた出す', () => {
    render(<CandidatesHarness onPick={() => undefined} />)
    const input = screen.getByRole('combobox', { name: '薬' })
    fireEvent.keyDown(input, { key: 'Escape' })
    expect(screen.queryByRole('listbox')).toBeNull()
    expect(input.getAttribute('aria-expanded')).toBe('false')
    fireEvent.change(input, { target: { value: '架空薬' } })
    expect(screen.getByRole('listbox')).toBeTruthy()
  })

  it('マウスで押した候補を選ぶ', () => {
    const onPick = vi.fn()
    render(<CandidatesHarness onPick={onPick} />)
    fireEvent.click(screen.getByRole('option', { name: '架空薬B錠　ZX0002' }))
    expect(onPick).toHaveBeenCalledWith(drugs[1])
  })

  it.each([
    ['loading', [], '薬の候補を読み込んでいます…'],
    ['failed', [], '薬の候補を読み込めませんでした。'],
    ['ready', [], '該当する薬はありません（「架空」で探しました）'],
  ] as const)('UI-6-10：%s のときは、それぞれ別の文を出し、Enter で何も選ばない', (status, items, text) => {
    const onPick = vi.fn()
    render(<CandidatesHarness status={status} items={[...items]} onPick={onPick} />)
    expect(within(screen.getByRole('listbox')).getByText(text)).toBeTruthy()
    expect(screen.queryAllByRole('option')).toHaveLength(0)
    fireEvent.keyDown(screen.getByRole('combobox', { name: '薬' }), { key: 'Enter' })
    expect(onPick).not.toHaveBeenCalled()
  })

  it('UI-7-1：呼ぶ側が中身の同じ新しい配列を渡して描き直しても、選んでいる候補は先頭に戻らない', () => {
    const onPick = vi.fn()
    const { rerender } = render(<CandidatesHarness items={[...drugs]} onPick={onPick} />)
    const input = screen.getByRole('combobox', { name: '薬' })
    fireEvent.keyDown(input, { key: 'ArrowDown' })
    rerender(<CandidatesHarness items={[...drugs]} onPick={onPick} />)
    fireEvent.keyDown(input, { key: 'Enter' })
    expect(onPick).toHaveBeenCalledWith(drugs[1])
  })

  it('UI-7-1：候補の中身が入れ替わったら、先頭から選び直す', () => {
    const onPick = vi.fn()
    const others: Drug[] = [
      { code: 'ZX0003', name: '架空薬C錠' },
      { code: 'ZX0004', name: '架空薬D錠' },
    ]
    const { rerender } = render(<CandidatesHarness items={[...drugs]} onPick={onPick} />)
    const input = screen.getByRole('combobox', { name: '薬' })
    fireEvent.keyDown(input, { key: 'ArrowDown' })
    rerender(<CandidatesHarness items={others} onPick={onPick} />)
    fireEvent.keyDown(input, { key: 'Enter' })
    expect(onPick).toHaveBeenCalledWith(others[0])
  })

  it('idle のときは一覧を出さない', () => {
    render(<CandidatesHarness status="idle" onPick={() => undefined} />)
    expect(screen.queryByRole('listbox')).toBeNull()
  })
})

describe('確かめのダイアログ（5.9節。UI-5-1・5-3・5-4・7-6）', () => {
  function ConfirmHarness({ onCancel, onRun }: { onCancel: () => void; onRun: () => void }) {
    return (
      <ZeroLook>
        <button type="button">後ろの画面のボタン</button>
        <Dialog title="処方を確定する" focusTitle onCancel={onCancel}>
          <DialogPatient name="架空 春子" patientNumber={<PatientNumber value="101" />} birth="1958/03/14（満68歳）" sex="女" />
          <DialogCannot>確定できない理由：行 2 の補足の量を確かめていません</DialogCannot>
          <DialogActions
            cancel={<Button onClick={onCancel}>やめる</Button>}
            action={
              <Button variant="heavy" disabled onClick={onRun}>
                確定する
              </Button>
            }
          />
        </Dialog>
      </ZeroLook>
    )
  }

  it('UI-5-1・5-4：対象の患者（氏名・患者ID・生年月日・性別）を出し、最初のフォーカスは見出し（実行のボタンに置かない）', async () => {
    render(<ConfirmHarness onCancel={() => undefined} onRun={() => undefined} />)
    await act(async () => {})
    const dialog = screen.getByRole('dialog', { name: '処方を確定する' })
    expect(document.activeElement).toBe(within(dialog).getByRole('heading', { name: '処方を確定する' }))
    const patient = dialog.querySelector('[data-part="dialog-patient"]')
    expect(patient?.textContent).toContain('架空 春子')
    expect(patient?.textContent).toContain('0000101')
    expect(patient?.textContent).toContain('1958/03/14（満68歳）')
  })

  it('UI-5-3・UI-5-7：「やめる」が先（左）、実行のボタンが後（右）。押せない理由を文字で出す', () => {
    render(<ConfirmHarness onCancel={() => undefined} onRun={() => undefined} />)
    const buttons = within(screen.getByRole('dialog')).getAllByRole('button').map((b) => b.textContent)
    expect(buttons).toEqual(['やめる', '確定する'])
    expect(screen.getByText('確定できない理由：行 2 の補足の量を確かめていません')).toBeTruthy()
  })

  it('UI-7-6：Esc でやめる。Tab は後ろの画面へ出ない', () => {
    const onCancel = vi.fn()
    render(<ConfirmHarness onCancel={onCancel} onRun={() => undefined} />)
    const dialog = screen.getByRole('dialog')
    const cancel = within(dialog).getByRole('button', { name: 'やめる' })
    cancel.focus()
    // 押せるのは「やめる」だけ（確定するは押せない）なので、Tab も Shift+Tab も「やめる」に留まる。
    expect(fireEvent.keyDown(dialog, { key: 'Tab' })).toBe(false)
    expect(document.activeElement).toBe(cancel)
    fireEvent.keyDown(dialog, { key: 'Escape' })
    expect(onCancel).toHaveBeenCalledTimes(1)
  })
})

describe('部品の見本帳（開発用）', () => {
  it('部品の見本帳に、すべての部品の節が出る', () => {
    render(<UiBook />)
    for (const name of ['ボタン（5.1節）', '入力欄（5.2節）', '状態のラベルと印（5.3節・5.4節）', '知らせ（5.8節）', '表（5.5節）', 'タブ（5.6節）', '候補の一覧（5.2節・5.5節）', '区切りの枠（5.6節・6節）', '日時と数の書式（UI-8-5・UI-8-7）', '確かめのダイアログ（5.9節）']) {
      expect(screen.getByRole('heading', { name })).toBeTruthy()
    }
  })

  it('確かめのダイアログを開いて、確かめのチェックを入れると押せない理由が消え、［確定する］が押せる', async () => {
    render(<UiBook />)
    fireEvent.click(screen.getByRole('button', { name: '確かめのダイアログを開く' }))
    await act(async () => {})
    const dialog = screen.getByRole('dialog', { name: '処方を確定する' })
    expect(within(dialog).getByRole('button', { name: '確定する' })).toHaveProperty('disabled', true)
    fireEvent.click(within(dialog).getByRole('checkbox'))
    expect(within(dialog).queryByText(/確定できない理由/)).toBeNull()
    expect(within(dialog).getByRole('button', { name: '確定する' })).toHaveProperty('disabled', false)
  })
})
