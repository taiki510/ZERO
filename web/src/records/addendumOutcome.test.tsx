// #658 の実装の試験：受入テスト（addendumCorrection・addendumUnsaved の acceptance）が触れていない場合分け。架空の患者だけを使う。
// 結果が分からない保存・破棄・作成、済んだのに一覧を読み直せないとき、第1版の追記の引用の断り、離れる前の窓の文。
// 保存を待つ間の入力と確定の窓の中身、保存できたことの表示、保存を挟む操作の後のフォーカス（PR #1129 のレビュー）。
// 偽のサーバーと探し方は受入テストと同じ addendumTestkit.test.tsx。
import { act, cleanup, configure, fireEvent, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import {
  addendum, bare400, button, correcting, dialog, draftCard, field, finalizedCard, json, labQuote, must, newDraft, noButton, noDialog, noticeWithFocus, openExam, openHistory, original, originalCard, press, problem, reasonOf, settle, type,
  type Addendum, type Server, type World,
} from './addendumTestkit.test'
import { leaveExamLines } from './leaveExam'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 20000 })
afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
})

const label = '診療の日時 2026/11/20 10:00 の記録'
const world = (addenda: Addendum[]): World => ({ originals: [original('r-1', 'e-1', '2026-11-20T01:00:00Z', '架空の訴え', { addenda })] })
const draft = (id: string) => must(draftCard(id), `追記 ${id} の下書き`)
const card = (id: string) => must(finalizedCard(id), `確定した追記 ${id}`)
const record = () => originalCard('r-1')
const isRead = (c: { method: string; url: string }) => c.method === 'GET' && c.url.startsWith('/api/record-history/')

describe('#658 結果が分からない保存・破棄・作成（「できなかった」と言い切らない）', () => {
  it('保存の応答がない：入力を残し、もう一度保存すると同じ revision で送る。1回目が届いていれば「さきほどの保存か、別の画面での保存」と出す', async () => {
    const { server } = await openHistory(world([newDraft('a-9', { subjective: '保存した内容' })]))
    type(field('a-9', 'S'), '新しい内容')
    server.intercept = (c) => (c.url.endsWith('/draft') ? 'lost-after' : undefined)
    await press(button(draft('a-9'), '下書きを保存する'))
    await noticeWithFocus(() => draft('a-9'), '追記の下書きを保存できたかどうか確かめられませんでした。入力は残っています。')
    expect(field('a-9', 'S').value).toBe('新しい内容')
    server.intercept = null
    await press(button(draft('a-9'), '下書きを保存する'))
    expect(server.posts(/\/draft$/).map((c) => c.body.expectedRevision)).toEqual([1, 1])
    await noticeWithFocus(() => draft('a-9'), 'この下書きは、さきほどの保存か、別の画面での保存で、サーバーの内容が変わっています。')
    expect(field('a-9', 'S').value).toBe('新しい内容')
    await press(button(draft('a-9'), '入力を捨てて読み直す'))
    await waitFor(() => expect(document.activeElement).toBe(field('a-9', 'S')))
    expect(field('a-9', 'S').value).toBe('新しい内容') // 1回目の保存がサーバーに届いていた
    expect(button(draft('a-9'), '下書きを保存する').disabled).toBe(true)
  })

  it('［入力を捨てて読み直す］の読み直しが失敗した：入力を残し、書きかけのまま、もう一度押せる', async () => {
    const { server, dirty } = await openHistory(world([newDraft('a-9', { subjective: '保存した内容' })]))
    type(field('a-9', 'S'), 'この画面の内容')
    must(must(server.find('a-9'), 'a-9').a.draft, '下書き').revision = 5
    await press(button(draft('a-9'), '下書きを保存する'))
    server.intercept = (c) => (isRead(c) ? json({}, 500) : undefined)
    await press(button(draft('a-9'), '入力を捨てて読み直す'))
    await noticeWithFocus(() => draft('a-9'), '一覧を読み直せませんでした。入力は残っています。')
    expect(field('a-9', 'S').value).toBe('この画面の内容')
    expect(dirty.at(-1)).toBe(true)
    server.intercept = null
    await press(button(draft('a-9'), '入力を捨てて読み直す'))
    await waitFor(() => expect(field('a-9', 'S').value).toBe('保存した内容'))
    expect(dirty.at(-1)).toBe(false)
  })

  it('もう生きていない下書き（409 draft-discarded）では、保存・確定・破棄の操作を出さない。読み直すと、なくなったことを追記の節に出す', async () => {
    const { server } = await openHistory(world([newDraft('a-9', { subjective: '保存した内容' })]))
    type(field('a-9', 'S'), 'この画面の内容')
    Object.assign(must(server.find('a-9'), 'a-9').a, { draft: null, ended: 'discarded' })
    await press(button(draft('a-9'), '下書きを保存する'))
    for (const name of ['下書きを保存する', '確定へ進む', '追記の下書きを破棄する']) noButton(draft('a-9'), name)
    await press(button(draft('a-9'), '入力を捨てて読み直す'))
    expect(draftCard('a-9')).toBeNull()
    await noticeWithFocus(record, 'この下書きは、もうありません。')
  })

  it.each([['届いた後に切れた', 'lost-after'], ['届く前に切れた', 'lost-before']] as const)('破棄の応答がない（%s）：言い切らず、もう一度破棄すると1回だけ破棄されて完了を出す', async (_, how) => {
    const { server } = await openHistory(world([correcting(addendum('a-1', { objective: '所見' }))]))
    const send = async () => {
      await press(button(draft('a-1'), '訂正の下書きを破棄する'))
      const d = await dialog('訂正の下書きを破棄する')
      type(within(d).getByLabelText(/破棄の理由/), '架空の理由')
      await press(button(d, '破棄する'))
    }
    server.intercept = (c) => (c.url.endsWith('/discard') ? how : undefined)
    await send()
    await noticeWithFocus(() => draft('a-1'), '下書きを破棄できたかどうか確かめられませんでした。')
    server.intercept = null
    await send()
    await noticeWithFocus(record, '訂正の下書きを破棄しました。今の追記は第1版のままです。')
    expect(draftCard('a-1')).toBeNull()
  })

  it.each([['503', () => problem(503, 'commit-outcome-unknown')], ['符号のない 400', bare400]] as const)('［追記する］の結果が分からない（%s）：もう一度押すと同じ requestId で送り、下書きは1つだけ', async (_, how) => {
    const { server } = await openHistory(world([]))
    server.intercept = (c) => (c.url.endsWith('/addenda') ? how() : undefined)
    await press(button(record(), '追記する'))
    await noticeWithFocus(record, '追記を始められたかどうか確かめられませんでした。もう一度［追記する］を押してください')
    server.intercept = null
    await press(button(record(), '追記する'))
    const [first, second] = server.posts(/\/addenda$/)
    expect(second.body).toEqual(first.body)
    expect(document.querySelectorAll('.addendum-draft')).toHaveLength(1)
  })

  it('確定の結果が分からないまま窓を閉じ、開き直して確定しても、同じ requestId で送る', async () => {
    const { server } = await openHistory(world([newDraft('a-9', { subjective: '電話の内容' })]))
    await press(button(draft('a-9'), '確定へ進む'))
    server.intercept = (c) => (c.url.endsWith('/finalize') ? 'lost-before' : undefined)
    await press(button(await dialog('追記を確定する'), '確定する'))
    server.intercept = null
    await press(button(await dialog('追記を確定する'), 'やめる'))
    noDialog()
    await noticeWithFocus(() => draft('a-9'), 'この下書きは、読み直した時点ではまだ確定されていません。')
    await press(button(draft('a-9'), '確定へ進む'))
    await press(button(await dialog('追記を確定する'), '確定する'))
    const [first, second] = server.posts(/\/finalize$/)
    expect(second.body).toEqual(first.body)
    await noticeWithFocus(record, `${label}への追記を確定しました。`)
  })

  it('確かめ直しも分からない（404）：［一覧を読み直す］で、サーバーで済んでいた確定を出し、知らせにフォーカスを移す', async () => {
    const { server } = await openHistory(world([newDraft('a-9', { subjective: '電話の内容' })]))
    await press(button(draft('a-9'), '確定へ進む'))
    server.intercept = (c) => (c.url.endsWith('/finalize') ? 'lost-after' : undefined)
    await press(button(await dialog('追記を確定する'), '確定する'))
    server.intercept = (c) => (c.url.endsWith('/finalize') ? json({}, 404) : undefined)
    await press(button(await dialog('追記を確定する'), '確定されたか確かめる'))
    await press(button(await dialog('追記を確定する'), '一覧を読み直す'))
    noDialog()
    expect(card('a-9').textContent).toContain('電話の内容')
    await noticeWithFocus(record, 'への追記の下書きは、確定されたか破棄されています。')
  })

  /** 追記 a-1 の取消を、how の答えで1回送るところまで。 */
  const voidOnce = async (how: 'lost-after' | (() => Response)) => {
    const { server } = await openHistory(world([addendum('a-1', { objective: '所見' })]))
    await press(button(card('a-1'), 'この追記を取消にする'))
    type(within(await dialog('追記を取消にする')).getByLabelText(/取消の理由/), '架空の理由')
    server.intercept = (c) => (c.url.endsWith('/void') ? (typeof how === 'string' ? how : how()) : undefined)
    await press(button(await dialog('追記を取消にする'), '取消にする'))
    return server
  }

  it.each([['503', () => problem(503, 'commit-outcome-unknown')], ['符号のない 400', bare400]] as const)('追記の取消の結果が分からない（%s）：窓と理由を残し、［もう一度送って確かめる］で同じ requestId・同じ理由を送る', async (_, how) => {
    const server = await voidOnce(how)
    const d = await dialog('追記を取消にする')
    expect(d.textContent).toContain('取消できたかどうか確かめられませんでした。')
    server.intercept = null
    await press(button(d, 'もう一度送って確かめる'))
    const [first, second] = server.posts(/\/void$/)
    expect(second.body).toEqual(first.body)
    await noticeWithFocus(record, 'を取消しました。元の記録は変わりません。')
  })

  it.each([['404', () => json({}, 404)], ['403', () => problem(403, 'not-record-author')], ['符号のない 400', bare400]] as const)('追記の取消の送り直しが断られた（%s）：1回目が済んでいるかもしれないので「取消していません」と言い切らない', async (_, how) => {
    const server = await voidOnce('lost-after')
    server.intercept = (c) => (c.url.endsWith('/void') ? how() : undefined)
    await press(button(await dialog('追記を取消にする'), 'もう一度送って確かめる'))
    noDialog()
    await noticeWithFocus(record, '追記を取消できたかどうか分かりません。')
    expect(document.body.textContent).not.toContain('取消していません')
    expect(document.body.textContent).not.toContain('取消できるのは')
  })

  it('追記の取消の結果が分からないまま［やめる］：一覧を読み直して実際の状態を出し、言い切らない', async () => {
    const server = await voidOnce('lost-after')
    server.intercept = null
    await press(button(await dialog('追記を取消にする'), 'やめる'))
    noDialog()
    expect(finalizedCard('a-1')).toBeNull() // サーバーでは取消が済んでいた
    await noticeWithFocus(record, '追記を取消できたかどうかは、取消の印を一覧で確かめてください。')
  })
})

describe('#658 済んだのに、一覧を読み直せないとき（画面H）', () => {
  it('訂正の下書きができた：まだ出ていないと出し、読み直せたら、その知らせを消して書く欄にフォーカスを移す', async () => {
    const { server } = await openHistory(world([addendum('a-1', { objective: '所見' })]))
    server.intercept = (c) => (isRead(c) ? json({}, 500) : undefined)
    await press(button(card('a-1'), 'この追記を訂正する'))
    const pending = `${label}への追記の訂正の下書きはできましたが、一覧を読み直せなかったため、まだ出ていません。`
    await noticeWithFocus(record, pending)
    expect(document.body.textContent).not.toContain('書きかけの追記は残っています。') // 書きかけがないときは書かない
    server.intercept = null
    await press(button(document.body, 'もう一度読み直す'))
    expect(document.body.textContent).not.toContain(pending)
    await waitFor(() => expect(document.activeElement).toBe(field('a-1', 'O')))
  })

  it('追記を取消した：前の一覧の追記に「取消しました」と出し、訂正も取消も出さない。読み直せたら、フォーカスは見出し', async () => {
    const { server } = await openHistory(world([addendum('a-1', { objective: '所見' })]))
    await press(button(card('a-1'), 'この追記を取消にする'))
    const d = await dialog('追記を取消にする')
    type(within(d).getByLabelText(/取消の理由/), '架空の理由')
    server.intercept = (c) => (isRead(c) ? json({}, 500) : undefined)
    await press(button(d, '取消にする'))
    await noticeWithFocus(record, 'を取消しました。元の記録は変わりません。')
    expect(card('a-1').textContent).toContain('この追記は取消しました（一覧はまだ読み直せていません）。')
    noButton(card('a-1'), 'この追記を訂正する')
    noButton(card('a-1'), 'この追記を取消にする')
    server.intercept = null
    await press(button(document.body, 'もう一度読み直す'))
    expect(finalizedCard('a-1')).toBeNull()
    await waitFor(() => expect(document.activeElement).toBe(document.getElementById('history-screen-title')))
  })

  it('後の読み直しに追い越された読み直しは、失敗と扱わない', async () => {
    const { server } = await openHistory(world([addendum('a-1', { objective: '所見' })]))
    let release: () => void = () => undefined
    const held = new Promise<void>((r) => (release = r))
    let n = 0
    server.intercept = async (c) => {
      if (isRead(c) && ++n === 1) await held // 1つ目の読み直しだけ遅らせる
      return undefined
    }
    await press(button(card('a-1'), 'この追記を訂正する')) // 訂正の下書きができ、読み直しが遅れている
    await press(button(card('a-1'), 'この追記を取消にする'))
    const d = await dialog('追記を取消にする')
    type(within(d).getByLabelText(/取消の理由/), '架空の理由')
    await press(button(d, '取消にする')) // 409 open-draft-exists の後の読み直しが先に終わる
    await waitFor(() => expect(draftCard('a-1')).not.toBeNull())
    release()
    await settle()
    expect(document.body.textContent).not.toContain('まだ出ていません')
    expect(document.body.textContent).not.toContain('過去の記録を読み直しています')
    expect(draft('a-1')).toBeTruthy()
  })

  it('取消した追記の件数が数でなければ、0件と読まずに読みの失敗にする', async () => {
    const { server } = await openHistory(world([addendum('a-1', { objective: '所見' })]))
    server.intercept = async (c) => {
      if (!isRead(c)) return undefined
      server.intercept = null
      const h = (await (await fetch(c.url)).json()) as { records: Record<string, unknown>[] }
      return json({ ...h, records: h.records.map((r) => ({ ...r, voidedAddendumCount: 'x' })) })
    }
    await press(button(record(), '追記する'))
    await waitFor(() => expect(document.body.textContent).toContain('過去の記録を読み直せませんでした。'))
  })
})

describe('#658 追記の引用：できない操作を頼まない（画面の設計 5節、HZ-528）', () => {
  const gone = labQuote('2', 'LDLコレステロール', '112', { unit: 'mg/dL', sourceState: 'withdrawn' })

  it('新しい追記（第1版）では、下書きを破棄して追記し直すよう案内する。「この引用を外してください」と書かない', async () => {
    const { server } = await openHistory(world([newDraft('a-9', { subjective: '電話の内容' }, { quotations: [gone] })]))
    expect(draft('a-9').textContent).toContain('引用した値 1件（追記の画面では、引用を足す・外すことはできません）')
    await press(button(draft('a-9'), '確定へ進む'))
    const d = await dialog('追記を確定する')
    expect(d.textContent).toContain('この追記は確定できません。追記の画面では引用を外せません。下書きを破棄して、新しく追記してください。')
    expect(d.textContent).not.toContain('この引用を外してください')
    expect(button(d, '確定する').disabled).toBe(true)
    expect(server.posts(/\/finalize$/)).toHaveLength(0)
  })

  it('確定した追記の、取り消された検査結果の引用では、「訂正してください」でなく、取消して追記し直すと書く', async () => {
    const a = addendum('a-1', { subjective: '電話の内容' })
    a.versions[0].quotations = [gone]
    await openExam(world([a]))
    expect(card('a-1').textContent).toContain('直すときは、書いた医師がこの追記を取消してから、正しい内容で新しく追記してください。')
    expect(card('a-1').textContent).not.toContain('記録を直すときは訂正してください。')
  })
})

describe('#658 診察画面を離れる前の窓の文（残っているものを全部。UI-3-8）', () => {
  it('1つだけなら今までと同じ1つの文。2つ以上なら1行ずつ並べ、「失われます」は最後に1回だけ', () => {
    expect(leaveExamLines(['unsaved'], '離れると')).toEqual(['診察の記録の入力を、下書きとして保存できませんでした。離れると、保存していない入力は失われます。'])
    expect(leaveExamLines(['addendum-input'], 'ログアウトすると')).toEqual(['追記の下書きに、保存していない入力があります（追記の下書きは自動では保存されません）。ログアウトすると、入れた内容は失われます。'])
    const lines = leaveExamLines(['disease-unknown', 'unsaved', 'guide-input', 'addendum-input'], '離れると')
    expect(lines).toHaveLength(5)
    expect(lines[0]).toContain('先に病名のタブで［確定されたか確かめる］を押してください。') // 結果が分からないものが先頭
    expect(lines.at(-1)).toBe('離れると、入れた内容は失われます。')
    expect(lines.join('').match(/失われます/g)).toHaveLength(1)
  })
  it('結果が分からないものだけなら、「失われます」と書かず、先に確かめる操作を案内する', () => {
    const lines = leaveExamLines(['disease-unknown', 'guide-unknown'], '離れると')
    expect(lines).toHaveLength(2)
    expect(lines.join('')).not.toContain('失われます')
    expect(lines[1]).toContain('先に次回の目安のタブで［保存されたか確かめる］を押してください。')
  })
})

describe('#658 保存を待つ間の入力と確定（HZ-186。UI-5-1・UI-5-2・UI-4-7・UI-7-6）', () => {
  /** 下書きの保存（PUT …/draft）の応答だけを止める。返した関数で放す。 */
  const holdSave = (server: Server) => {
    let release: () => void = () => undefined
    const held = new Promise<void>((resolve) => (release = resolve))
    server.intercept = async (c) => {
      if (c.url.endsWith('/draft')) await held
      return undefined
    }
    return async () => {
      release()
      await settle()
    }
  }
  /** 本物のブラウザは、押せなくなったボタンからフォーカスを外す（body に落ちる）。jsdom は外さないので、同じ状態を作る。 */
  const dropFocus = () => act(() => (document.activeElement as HTMLElement).blur())
  const quote = labQuote('1', 'HbA1c', '7.2')
  const quoted = (): Addendum => {
    const a = addendum('a-1', { objective: '保存した所見' })
    a.versions[0].quotations = [quote]
    return correcting(a, { reason: '保存した理由' })
  }
  const toConfirm = '内容を確かめて訂正を確定する'
  const cases: [string, () => Addendum, string, string, string, 'O' | 'S', string | null][] = [
    ['訂正（変更あり）', () => correcting(addendum('a-1', { objective: '前の所見' }), { reason: '保存した理由' }), toConfirm, '追記の訂正を確定する', '訂正を確定する', 'O', '保存した所見'],
    ['訂正（引用あり、変更なし）', quoted, toConfirm, '追記の訂正を確定する', '訂正を確定する', 'O', null],
    ['新しい追記', () => newDraft('a-1', { subjective: '前の内容' }), '確定へ進む', '追記を確定する', '確定する', 'S', '保存した所見'],
  ]

  it.each(cases)('%s：待つ間は欄と理由を書けない。欄の値が変わっても、窓に出るのは保存した内容で、確定された版と同じ', async (_, make, open, title, go, f, text) => {
    const { server } = await openHistory(world([make()]))
    const isCorrection = open === toConfirm
    if (text !== null) type(field('a-1', f), text)
    const release = holdSave(server)
    await press(button(draft('a-1'), open))
    expect(draft('a-1').textContent).toContain('保存しています…')
    noDialog()
    const boxes = [...draft('a-1').querySelectorAll('textarea')]
    expect(boxes.length).toBeGreaterThanOrEqual(isCorrection ? 3 : 2) // 訂正は理由の欄も
    for (const box of boxes) expect(box.readOnly).toBe(true)
    // fireEvent は readOnly でも値を変えるので、欄の値が変わってしまった場合の、窓の側の守りも試す
    type(field('a-1', f), '待つ間に書き足した所見')
    if (isCorrection) type(reasonOf('a-1'), '待つ間に書き足した理由')
    await release()
    const d = await dialog(title)
    const shown = within(d).getByRole('region').textContent
    expect(shown).toContain('保存した所見')
    if (isCorrection) expect(shown).toContain('訂正の理由：保存した理由')
    expect(d.textContent).not.toContain('待つ間に書き足した')
    for (const box of draft('a-1').querySelectorAll('textarea')) expect(box.readOnly).toBe(true) // 窓を開いている間も
    await press(button(d, go))
    const v = must(must(server.find('a-1'), 'a-1').a.versions.at(-1), '確定した版')
    expect(f === 'O' ? v.soap.objective : v.soap.subjective).toBe('保存した所見')
    if (isCorrection) expect(v.reason).toBe('保存した理由')
    expect(server.posts(/\/finalize$/).map((c) => c.body.expectedRevision)).toEqual([2]) // 保存で上がった revision
  })

  it.each(cases)('%s：保存を挟んで開いた窓を Esc で閉じると、押したボタンにフォーカスが戻り、続きを書いて確かめ直せる', async (_, make, open, title, _go, f, text) => {
    const { server } = await openHistory(world([make()]))
    if (text !== null) type(field('a-1', f), text)
    const release = holdSave(server)
    await press(button(draft('a-1'), open))
    dropFocus()
    expect(document.activeElement).toBe(document.body)
    await release()
    const d = await dialog(title)
    expect(d.contains(document.activeElement)).toBe(true)
    fireEvent.keyDown(document.activeElement as HTMLElement, { key: 'Escape' })
    await settle()
    noDialog()
    expect(document.activeElement).toBe(button(draft('a-1'), open))
    expect(field('a-1', f).readOnly).toBe(false)
    type(field('a-1', f), '直し直した所見')
    await press(button(draft('a-1'), open))
    expect(within(await dialog(title)).getByRole('region').textContent).toContain('直し直した所見')
  })

  it.each([cases[0], cases[2]])('%s：［下書きを保存する］の後、「保存しました（時刻）」が残ってフォーカスが移り、書き始めると「保存していない変更があります」に替わる', async (_, make, _open, _title, _go, f) => {
    const { server } = await openHistory(world([make()]))
    expect(draft('a-1').textContent).not.toContain('保存しました')
    type(field('a-1', f), '新しい内容')
    expect(draft('a-1').textContent).toContain('保存していない変更があります')
    const release = holdSave(server)
    await press(button(draft('a-1'), '下書きを保存する'))
    dropFocus()
    await release()
    expect(document.activeElement?.getAttribute('role')).toBe('status')
    expect(document.activeElement?.textContent).toMatch(/^保存しました（\d\d:\d\d）$/)
    type(field('a-1', f), '続き')
    expect(draft('a-1').textContent).not.toContain('保存しました')
    expect(draft('a-1').textContent).toContain('保存していない変更があります')
  })

  it('［下書きを保存する］の応答を待つ間に続きを書いた：書いている欄からフォーカスを奪わず、続きは残り、「保存しました」と出さない', async () => {
    const { server, dirty } = await openHistory(world([newDraft('a-9', { subjective: '前の内容' })]))
    type(field('a-9', 'S'), '保存する内容')
    const release = holdSave(server)
    await press(button(draft('a-9'), '下書きを保存する'))
    act(() => field('a-9', 'S').focus())
    expect(field('a-9', 'S').readOnly).toBe(false)
    type(field('a-9', 'S'), '保存する内容と続き')
    await release()
    expect(document.activeElement).toBe(field('a-9', 'S'))
    expect(field('a-9', 'S').value).toBe('保存する内容と続き')
    expect(draft('a-9').textContent).not.toContain('保存しました')
    expect(draft('a-9').textContent).toContain('保存していない変更があります')
    expect(dirty.at(-1)).toBe(true)
  })

  it('次の保存に失敗したら、前の「保存しました」を残さない（UI-4-7）', async () => {
    const { server } = await openHistory(world([newDraft('a-9', { subjective: '前の内容' })]))
    type(field('a-9', 'S'), '1回目')
    await press(button(draft('a-9'), '下書きを保存する'))
    expect(draft('a-9').textContent).toContain('保存しました（')
    type(field('a-9', 'S'), '2回目')
    server.intercept = (c) => (c.url.endsWith('/draft') ? json({}, 500) : undefined)
    await press(button(draft('a-9'), '下書きを保存する'))
    await noticeWithFocus(() => draft('a-9'), '追記の下書きを保存できたかどうか確かめられませんでした。')
    expect(draft('a-9').textContent).not.toContain('保存しました')
    expect(draft('a-9').textContent).not.toContain('保存していない変更があります') // 分からないのに言い切らない
  })

  it('引用のある下書きで、変更のないまま確定へ進む保存に失敗したら、前の「保存しました」を残さない（UI-4-7）', async () => {
    const { server } = await openHistory(world([quoted()]))
    await press(button(draft('a-1'), toConfirm))
    await press(button(await dialog('追記の訂正を確定する'), 'やめる'))
    expect(draft('a-1').textContent).toContain('保存しました（')
    server.intercept = (c) => (c.url.endsWith('/draft') ? json({}, 500) : undefined)
    await press(button(draft('a-1'), toConfirm))
    noDialog()
    await noticeWithFocus(() => draft('a-1'), '追記の下書きを保存できたかどうか確かめられませんでした。')
    expect(draft('a-1').textContent).not.toContain('保存しました')
  })

  it('確定へ進む保存に失敗したら、窓を開かず、欄を書ける形に戻す', async () => {
    const { server } = await openHistory(world([newDraft('a-9', { subjective: '前の内容' })]))
    type(field('a-9', 'S'), '新しい内容')
    server.intercept = (c) => (c.url.endsWith('/draft') ? json({}, 500) : undefined)
    await press(button(draft('a-9'), '確定へ進む'))
    noDialog()
    await noticeWithFocus(() => draft('a-9'), '追記の下書きを保存できたかどうか確かめられませんでした。')
    expect(field('a-9', 'S').readOnly).toBe(false)
    expect(field('a-9', 'S').value).toBe('新しい内容')
  })
})
