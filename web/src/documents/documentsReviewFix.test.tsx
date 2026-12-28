// 文書を書く画面（#550 の E2a、PR #1318）の、レビューの必須の指摘の直しを守る試験。実装者が書いた。架空のデータだけを使う。
// 写した選択の欄（HZ-593）、届いた文字のままの検査値（HZ-587・HZ-597・HZ-110）、403 を受けたらセッションを問い直す（UI-6-6）。
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import {
  anyCounts, box, candidatesRead, checkButton, copyCheck, copyPost, copySourcesRead, createPost, dateBox, discardPost, documentRead, earlier, finalizeDialog, finalizePost, insert, json, listRead, openDocTab, openExam, openFinalize, openRef, openWriting, page, pause, plan, press, problem,
  refPane, row, saveButton, savePut, sentField, sheet, squeeze, start, stop, tabText, type, unmount, type Call, type Cell, type Desk, type Doc, type Held, type Json,
} from './documentKit.test'
import type { DocumentField, FieldSource } from './api'
import { inputOf, inputOrigin, sentField as fieldToSend, valueError } from './draftInput'

vi.setConfig({ testTimeout: 30000 })
afterEach(stop)

const mine = (cells: Record<string, Cell> = {}): Doc => plan('doc-1', { cells: { main_disease: { selected: ['diabetes'] }, goal: { text: '架空の今回の目標' }, ...cells } })
const line = (label: string) => squeeze(row(label).textContent)
const UNCHANGED = squeeze('前回から写したまま')
const EDITED = squeeze('写した後に直した')
const UNKNOWN = squeeze('前回から写した（直したか確かめられない）')

async function copy(...labels: string[]): Promise<void> {
  await openRef(/^前回の計画/)
  await waitFor(() => expect(copyCheck(labels[0]!)).not.toBeNull())
  for (const l of labels) fireEvent.click(copyCheck(l)!)
  press(/^選んだ欄を写す/, refPane())
}

describe('HZ-593 写した選択の欄（重点を置く領域）は、写したままか直したかを取り違えずに出す', () => {
  async function copied(prepare: (d: Desk) => void = () => undefined): Promise<Desk> {
    const desk = start([mine(), earlier()], prepare)
    await openWriting()
    await copy('重点を置く領域', '指導の内容')
    await waitFor(() => expect(desk.find('doc-1').cells.focus?.selected).toEqual(['diet']))
    await waitFor(() => expect((box('指導の内容') as HTMLTextAreaElement).value).toBe('前回の指導の文'))
    return desk
  }

  it('写した直後：「前回から写したまま」と出て、確定の窓の「前回から写したままの欄」にも載る', async () => {
    await copied()
    for (const label of ['重点を置く領域', '指導の内容']) {
      expect(line(label), label).toContain(UNCHANGED)
      expect(line(label), label).not.toContain(EDITED)
    }
    const dialog = await openFinalize()
    expect(squeeze(dialog.textContent)).toContain(squeeze('前回から写したままの欄：重点を置く領域、指導の内容'))
  })

  it('選択を直した後：保存の前も後も「写した後に直した」と出て、確定の窓には直していない欄だけが載る', async () => {
    const desk = await copied()
    fireEvent.click(within(row('重点を置く領域')).getByRole('checkbox', { name: /^運動/ }))
    await waitFor(() => expect(line('重点を置く領域')).toContain(EDITED))
    fireEvent.click(saveButton())
    await waitFor(() => expect(desk.find('doc-1').cells.focus?.selected).toEqual(['diet', 'exercise']))
    await pause()
    expect(line('重点を置く領域')).toContain(EDITED)
    expect(line('重点を置く領域')).not.toContain(UNCHANGED)
    const text = squeeze((await openFinalize()).textContent)
    expect(text).toContain(squeeze('前回から写したままの欄：指導の内容'))
    expect(text).not.toContain(squeeze('前回から写したままの欄：重点'))
  })

  it('サーバーが比べられなかった（null）：「直した」とも「写したまま」とも言い切らず、確定の窓にも確かめられない欄として出す', async () => {
    await copied((d) =>
      d.answer(documentRead, () => {
        const body = d.document(d.find('doc-1'))
        const draft = body.draft as Json
        return json({ ...body, draft: { ...draft, fields: (draft.fields as Json[]).map((f) => (f.fieldKey === 'focus' && 'copiedUnchanged' in f ? { ...f, copiedUnchanged: null } : f)) } })
      }, true),
    )
    expect(line('重点を置く領域')).toContain(UNKNOWN)
    expect(line('重点を置く領域')).not.toContain(EDITED)
    expect(line('重点を置く領域')).not.toContain(UNCHANGED)
    const text = squeeze((await openFinalize()).textContent)
    expect(text).toContain(squeeze('前回から写したままの欄：指導の内容'))
    expect(text).toContain(squeeze('前回から写した欄のうち、直したか確かめられない欄：重点を置く領域'))
  })
})

describe('HZ-587・HZ-597・HZ-110 検査会社から届いた文字のままの値は、触らなければ差し込んだまま保存・確定できる', () => {
  async function inserted(value: string): Promise<Desk> {
    const desk = start([mine()], (d) => {
      const nov = d.sources.find((s) => s.sourceId === 'a-nov')!
      d.sources.push({ ...nov, sourceId: 'a-zen', reportId: 'rep-a-zen', value, date: '2026-12-01' })
    })
    await openWriting()
    await insert(value)
    await waitFor(() => expect(desk.find('doc-1').cells.hba1c?.source).toBe('a-zen'))
    await waitFor(() => expect(box('HbA1c').value).toBe(value))
    return desk
  }

  it.each(['＜０．５', '（－）'])('%s を差し込み、別の欄を書いて保存し、確定する：「差し込み」のまま、日付も失わない', async (value) => {
    const desk = await inserted(value)
    const still = () => {
      expect(line('HbA1c')).toContain('差し込み：')
      expect(line('HbA1c')).toContain('2026/12/01')
      expect(line('HbA1c')).not.toContain('手で直した')
      expect(line('HbA1c')).not.toContain('入れてください')
      expect(dateBox('HbA1c')).toBeNull()
    }
    still()
    type(box('行動の目標'), '別の欄に打った文')
    fireEvent.click(saveButton())
    await waitFor(() => expect(desk.find('doc-1').cells.behavior_goal?.text).toBe('別の欄に打った文'))
    await pause()
    expect(sentField(desk.of(savePut).at(-1), 'hba1c')).toMatchObject({ value, value2: null, valueDate: null, source: { sourceId: 'a-zen' } })
    still()
    const dialog = await openFinalize()
    expect(squeeze(dialog.textContent)).not.toContain('日付なしの値')
    press('確定する', dialog)
    await waitFor(() => expect(desk.find('doc-1').status).toBe('finalized'))
    expect(desk.find('doc-1').cells.hba1c).toMatchObject({ value, source: 'a-zen' })
  })

  it('手で打った全角の数字は直して送り、「手で直した」と出す。届いた文字に戻せば、差し込みに戻る', async () => {
    const desk = await inserted('＜０．５')
    type(box('HbA1c'), '７．９')
    expect(line('HbA1c')).toContain('手で直した')
    fireEvent.click(saveButton())
    await waitFor(() => expect(desk.find('doc-1').cells.hba1c?.value).toBe('7.9'))
    await pause()
    type(box('HbA1c'), '＜０．５')
    expect(line('HbA1c')).toContain('差し込み：')
    fireEvent.click(saveButton())
    await waitFor(() => expect(desk.find('doc-1').cells.hba1c?.value).toBe('＜０．５'))
  })

  it('血圧は上と下の組で比べる：片方だけ直したら、両方を手で打った値として直して送る', () => {
    const source = { sourceKind: 'preinterview', sourceId: 'bp', source2Id: 'bp2', value: '１２８', value2: '７６' } as unknown as FieldSource
    const f = { fieldKey: 'bp', kind: 'blood_pressure', label: '血圧', value: '１２８', value2: '７６', valueDate: null, source, selected: [], choices: [], sources: [], text: null, checked: false } as unknown as DocumentField
    const as = inputOf(f)
    expect([inputOrigin(f, as), valueError(f, as)]).toEqual(['inserted', null])
    expect(fieldToSend(f, as, null)).toMatchObject({ value: '１２８', value2: '７６' })
    const one = { ...as, value: '１３０' }
    expect([inputOrigin(f, one), valueError(f, one)]).toEqual(['edited', null])
    expect(fieldToSend(f, one, null)).toMatchObject({ value: '130', value2: '76' })
  })
})

// ---- 403 ----

const refused = () => json({ status: 403 }, 403)
const reasonAsked = () => problem(403, 'access-reason-required')
const templatesRead = (c: Call) => c.path === '/api/document-templates'
const versionsRead = (c: Call) => c.method === 'GET' && c.path.endsWith('/versions')

type Refusal = { name: string; match: (c: Call) => boolean; go: (d: Desk) => Promise<void> }
const inExam = async () => { await openExam() }
const inTab = async () => { await openExam(); await openDocTab() }
const make = async () => { await inTab(); press('療養計画書を作る') }
const change = () => type(box('行動の目標'), '架空の行動の文')
const refusals: Refusal[] = [
  { name: '件数の読み', match: anyCounts, go: inExam },
  { name: '一覧の読み', match: listRead, go: inTab },
  { name: '様式の読み', match: templatesRead, go: make },
  { name: '作成', match: createPost, go: make },
  { name: '下書きの読み', match: documentRead, go: async () => { await openWriting().catch(() => undefined) } },
  { name: '候補の読み', match: candidatesRead, go: async () => { await openWriting(); await openRef(/^差し込む値/) } },
  { name: '写す元の読み', match: copySourcesRead, go: async () => { await openWriting(); await openRef(/^前回の計画/) } },
  { name: '下書きの保存', match: savePut, go: async () => { await openWriting(); change(); fireEvent.click(saveButton()) } },
  { name: '確定の窓を開く前の保存', match: savePut, go: async () => { await openWriting(); change(); fireEvent.click(checkButton()) } },
  { name: '差し込み', match: savePut, go: async () => { await openWriting(); await insert('58.4') } },
  { name: '写し', match: copyPost, go: async () => { await openWriting(); await copy('指導の内容') } },
  { name: '確定', match: finalizePost, go: async () => { await openWriting(); await openFinalize(); press('確定する', finalizeDialog()!) } },
  { name: '破棄', match: discardPost, go: async () => {
    await openWriting()
    press('下書きを破棄する')
    const dialog = await screen.findByRole('dialog')
    type(within(dialog).getByRole('textbox'), '架空の理由')
    fireEvent.click(within(dialog).getByRole('button', { name: /破棄する$/ }))
  } },
  { name: '下書きが終わっていたときの、版の一覧の読み', match: versionsRead, go: async (d) => {
    await openWriting()
    d.finalizedElsewhere('doc-1')
    d.find('doc-1').number = 2 // 別の画面で確定され、訂正も確定されている
    change()
    fireEvent.click(saveButton())
  } },
]
const without = refusals.map((r) => [r.name, r] as const)
/** 作成の試験だけは、下書きのない受付から始める。 */
const docsFor = (r: Refusal) => (r.match === createPost ? [earlier()] : [mine(), earlier()])
function watched(r: Refusal, prepare: (d: Desk) => void) {
  const onForbidden = vi.fn()
  const onUnauthorized = vi.fn()
  return { onForbidden, onUnauthorized, desk: start(docsFor(r), prepare, undefined, { onForbidden, onUnauthorized }) }
}

describe('UI-6-6 文書の画面が 403 を受けたら、枠にセッションを問い直させる（別のタブでロックした後に、患者の情報を残さない）', () => {
  it.each(without)('%s が 403：onForbidden を呼び、onUnauthorized は呼ばない', async (_n, r) => {
    const { desk, onForbidden, onUnauthorized } = watched(r, (d) => d.answer(r.match, refused))
    await r.go(desk)
    await waitFor(() => expect(onForbidden).toHaveBeenCalled())
    expect(desk.of(r.match).length).toBeGreaterThan(0)
    expect(onUnauthorized).not.toHaveBeenCalled()
  })

  it.each(without)('%s が 401：onUnauthorized を呼ぶ', async (_n, r) => {
    const { desk, onForbidden, onUnauthorized } = watched(r, (d) => d.answer(r.match, () => json({ status: 401 }, 401)))
    await r.go(desk)
    await waitFor(() => expect(onUnauthorized).toHaveBeenCalled())
    expect(onForbidden).not.toHaveBeenCalled()
  })

  const reads = refusals.filter((r) => ['件数の読み', '一覧の読み', '下書きの読み', '候補の読み', '写す元の読み'].includes(r.name)).map((r) => [r.name, r] as const)
  it.each(reads)('%s が開く理由を求める 403：権限の断りではないので、理由を選ばずに閉じても呼ばない', async (_n, r) => {
    const { desk, onForbidden, onUnauthorized } = watched(r, (d) => d.answer(r.match, reasonAsked))
    void r.go(desk).catch(() => undefined)
    await waitFor(() => expect(desk.of(r.match).length).toBeGreaterThan(0))
    if (r.match === anyCounts) await waitFor(() => expect(tabText()).toBe('文書（読めません）'))
    else {
      const dialog = await screen.findByRole('dialog', { name: /この患者を開く理由/ })
      await pause()
      expect(onForbidden).not.toHaveBeenCalled()
      press('やめる', dialog) // 理由を選ばずに閉じても、権限の断りにはしない
    }
    await pause()
    expect(onForbidden).not.toHaveBeenCalled()
    expect(onUnauthorized).not.toHaveBeenCalled()
  })

  it.each(reads.filter(([n]) => n !== '件数の読み'))('%s で理由を選んだ後の読み直しが 403：呼ぶ', async (_n, r) => {
    const { desk, onForbidden } = watched(r, (d) => { d.answer(r.match, reasonAsked); d.answer(r.match, refused) })
    void r.go(desk).catch(() => undefined)
    const dialog = await screen.findByRole('dialog', { name: /この患者を開く理由/ })
    fireEvent.click(within(dialog).getByRole('radio', { name: '文書の作成' }))
    press('開く', dialog)
    await waitFor(() => expect(onForbidden).toHaveBeenCalled())
    expect(desk.of(r.match).at(-1)!.params.get('accessReason')).toBe('document_preparation')
  })

  it.each(without)('%s の 403 が、画面が消えた後に届いた：呼ばない（次の利用者のセッションを問い直さない）', async (_n, r) => {
    let held: Held | null = null
    const { desk, onForbidden, onUnauthorized } = watched(r, (d) => { held = d.hold(r.match) })
    void r.go(desk).catch(() => undefined)
    await waitFor(() => expect(held!.arrived()).toBe(true))
    await pause()
    unmount()
    await held!.answer(refused())
    await pause(100)
    expect(onForbidden).not.toHaveBeenCalled()
    expect(onUnauthorized).not.toHaveBeenCalled()
    expect(page()).toBe('')
  })

  it('保存の 403 の後も、打った入力は画面に残る（ロックされていなければ、続きを書ける）', async () => {
    const { desk, onForbidden } = watched(refusals[7]!, (d) => d.answer(savePut, refused))
    await refusals[7]!.go(desk)
    await waitFor(() => expect(onForbidden).toHaveBeenCalledTimes(1))
    expect(box('行動の目標').value).toBe('架空の行動の文')
    expect(sheet()).toBeTruthy()
  })
})
