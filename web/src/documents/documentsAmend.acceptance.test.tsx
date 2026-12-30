// 文書の訂正の開始・訂正の版の確定・取消・ほかの医師の下書きの破棄・確定の後の知らせの確かめ（#550 の E2b）の受入テスト。実装より先に qa が書いた。
// 仕様：docs/specs/documents.md 20.7・20.10・20.14・20.17（DOC-V5 の「渡した第1版の訂正を確定する」、V13 の取り違えの 409、V16 の残り、V20 の知らせの確かめ）、26.7（訂正の下書きを別の医師が破棄した）。架空の患者・職員・値だけを使う。
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import {
  acknowledgePost, box, button, cancelPost, checkButton, correctionPost, detailText, discardPost, doctor, documentsLabel, expectStopped, finalizeDialog, finalizePost, fixedPlan, focusKept, focusText, HANDOVER, inWin, itemText, json, know, lastSent, LITERAL, locked, mainText, nurse,
  OLD, open, openDocuments, openSelected, openWin, other, page, patientRead, pause, plan, pressable, PRINT, problem, row, saveButton, savePut, SECRET, select, sheet, shut, sourceOf, squeeze, tap, textOf, type, waitPage, win, withValues, writing,
} from './documentsCounterKit.test'
import type { Call, Counter, Doc, Extra, Json } from './documentsCounterKit.test'

vi.setConfig({ testTimeout: 20_000 })

const TITLE = '療養計画書A'
const DAY = '2026-12-10T02:00:00Z'
/** 12/10 に渡した第1版（医師の画面）。 */
const start = async (prepare: (c: Counter) => void = () => undefined, extra: Omit<Extra, keyof Doc> = { prints: [{}], handovers: [{ handedAt: DAY }] }) => {
  const c = open([], doctor, (x) => { x.put(withValues('doc-1'), { title: TITLE, ...extra }); prepare(x) })
  await openSelected(c, TITLE)
  return c
}
const correctWin = () => win(/訂正/)
const cancelWin = () => win(/取消/)
const discardWin = () => win(/破棄/)
const reasonOf = (d: HTMLElement | null) => within(d!).getByRole<HTMLTextAreaElement>('textbox')
const runIn = (d: HTMLElement | null, name: RegExp) => within(d!).getAllByRole('button').filter((b) => name.test(squeeze(b.textContent)) && !/^(やめる|閉じる)$/.test(squeeze(b.textContent))).at(-1)!
const beginCorrection = async () => {
  await tap(runIn(await openWin('訂正を始める', correctWin), /訂正を始める/))
  await waitFor(() => expect(writing(), '訂正の書く画面（DW）へ移らない').toBe(true))
  await waitFor(() => expect(sheet().querySelector('textarea')).not.toBeNull())
}
const correctionReason = () => screen.getByRole<HTMLTextAreaElement>('textbox', { name: /訂正の理由/ })
const NO_NAMES = 'ほかの患者の氏名や患者IDは書かないでください。'

describe('REQ-333・HZ-591 訂正の開始：対象と、訂正中は渡せないことを確かめてから始める', () => {
  it('窓に患者・版と「確定するか破棄するまで、今の版を印刷・交付できません」が出る。始めると、今の版を元にした第2版を書く画面へ移り、理由の欄がある', async () => {
    const c = await start()
    const d = await openWin('訂正を始める', correctWin)
    for (const t of ['架空 春子', '0000101', TITLE, '第1版', '訂正を始めると、確定するか破棄するまで、今の版（第1版）を印刷・交付できません。']) expect(textOf(d), t).toContain(squeeze(t))
    expect(c.of(correctionPost)).toHaveLength(0)
    await tap(runIn(d, /訂正を始める/))
    await waitFor(() => expect(writing()).toBe(true))
    expect(lastSent(c, correctionPost)).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', baseVersionId: 'doc-1-v1' })
    await waitPage('訂正する（第2版。元：第1版）')
    expect(page()).toContain('今の文書は第1版のままです')
    expect(box('達成の目標').value).toBe('目標の文〔doc-1〕')
    expect(correctionReason().value).toBe('')
    expect(page()).toContain(squeeze(NO_NAMES))
  })

  it('［やめる］：訂正を始めず、押したボタンへフォーカスが戻る', async () => {
    const c = await start()
    await shut(await openWin('訂正を始める', correctWin))
    expect(c.of(correctionPost)).toHaveLength(0)
    expect(document.activeElement).toBe(button('訂正を始める'))
  })

  it.each([['open-correction-exists（別の画面が先に始めた）', (c: Counter) => c.correcting('doc-1', { author: other }), '訂正中'], ['version-not-latest', (c: Counter) => c.corrected('doc-1'), '第2版'], ['document-cancelled', (c: Counter) => c.cancelledElsewhere('doc-1'), '取消']] as const)('409 %s：書く画面へ移らず、読み直した今の状態を出す', async (_n, happen, now) => {
    const c = await start()
    const d = await openWin('訂正を始める', correctWin)
    happen(c)
    await tap(runIn(d, /訂正を始める/))
    await pause()
    expect(writing()).toBe(false)
    if (correctWin() !== null) await shut(correctWin())
    await waitFor(() => expect(detailText()).toContain(now))
    await focusKept()
  })

  it('応答がない：同じ requestId で送り直し、訂正の下書きは1つだけできる', async () => {
    const c = await start()
    const d = await openWin('訂正を始める', correctWin)
    c.lose(correctionPost)
    await tap(runIn(d, /訂正を始める/))
    await waitFor(() => expect(page()).toMatch(/分かりません/))
    expect(writing()).toBe(false)
    await tap(within(correctWin()!).getAllByRole('button').find((b) => /もう一度|確かめる/.test(b.textContent ?? ''))!)
    await waitFor(() => expect(writing()).toBe(true))
    expect(new Set(c.of(correctionPost).map((x) => x.body.requestId)).size).toBe(1)
    expect(c.find('doc-1')).toMatchObject({ number: 2, attempt: 2 })
  })

  it('訂正の下書きの行：書き手には［続きを書く］があり、その第2版の番号で保存する。前の「続きを書く画面は、まだありません」は出ない（27節の2）', async () => {
    const c = open([], doctor, (x) => { x.put(withValues('doc-1'), { title: TITLE }); x.correcting('doc-1', { cells: { goal: { text: '訂正の書きかけ' }, main_disease: { selected: ['diabetes'] } } }) })
    know(c)
    await openDocuments()
    await select(TITLE)
    fireEvent.click(button(/^続きを書く/)!)
    await waitFor(() => expect(writing()).toBe(true))
    await waitFor(() => expect(box('達成の目標').value).toBe('訂正の書きかけ'))
    expect(page()).not.toContain('続きを書く画面は、まだありません')
    type(correctionReason(), '目標の誤記のため')
    fireEvent.click(saveButton())
    await waitFor(() => expect(c.of(savePut).length).toBeGreaterThan(0))
    expect(lastSent(c, savePut)).toMatchObject({ versionNumber: 2, attemptNumber: 2, correctionReason: '目標の誤記のため' })
  })
})

describe('HZ-589・HZ-104 DOC-V5 訂正の版の確定：訂正の理由と、渡した紙が戻らないことを確かめる', () => {
  it('渡した第1版の訂正：窓に理由と渡した日が出て、確定すると第2版が未交付になり、一覧に移る。第1版の中身と交付の記録は残る', async () => {
    const c = await start()
    await beginCorrection()
    type(box('達成の目標'), '直した目標の文')
    type(correctionReason(), '目標の誤記のため')
    fireEvent.click(checkButton())
    await waitFor(() => expect(win(/の訂正を確定する/)).not.toBeNull())
    const d = win(/の訂正を確定する/)
    for (const t of ['第2版', '訂正の理由', '目標の誤記のため', '第1版は 2026/12/10 に渡しています。渡した紙は戻りません。第2版は未交付になります。', '直した目標の文']) expect(textOf(d), t).toContain(squeeze(t))
    await tap(inWin(d, '確定する'))
    await waitPage(`${TITLE} 第2版を確定しました（10:20）。窓口で印刷して渡せます。`)
    expect(lastSent(c, finalizePost)).toMatchObject({ versionNumber: 2, attemptNumber: 2 })
    await waitFor(() => expect(documentsLabel()).toBe('文書（未交付1）'))
    expect(focusText()).toContain('確定しました')
    const f = c.fact(c.find('doc-1'))
    expect([f.versions.length, f.versions[0]!.cells.goal!.text, f.versions[1]!.cells.goal!.text, f.handovers[0]!.version]).toEqual([2, '目標の文〔doc-1〕', '直した目標の文', 1])
    know(c)
    expect(itemText(TITLE)).toContain('交付後に訂正')
  })

  it('渡していない第1版の訂正：「渡した紙は戻りません」を出さない', async () => {
    await start(undefined, {})
    await beginCorrection()
    type(correctionReason(), '目標の誤記のため')
    fireEvent.click(checkButton())
    await waitFor(() => expect(win(/の訂正を確定する/)).not.toBeNull())
    expect(textOf(win(/の訂正を確定する/))).toContain('目標の誤記のため')
    expect(textOf(win(/の訂正を確定する/))).not.toContain('渡した紙')
  })

  it('訂正の理由が空：確定できない理由に出て、確定を送れない', async () => {
    const c = await start()
    await beginCorrection()
    await waitFor(() => expect(page()).toMatch(/訂正の理由/))
    if (pressable(checkButton())) {
      fireEvent.click(checkButton())
      await pause(100)
      if (finalizeDialog() !== null && pressable(inWin(finalizeDialog(), '確定する'))) fireEvent.click(inWin(finalizeDialog(), '確定する')!)
      await pause()
      expect(finalizeDialog(), '理由が空のまま確定の窓が残った').toBeNull()
    } else expect(page()).toMatch(/確定できない理由：[^。]*訂正の理由/)
    expect(c.fact(c.find('doc-1')).versions).toHaveLength(1)
  })

  it('別の患者の値を外す訂正：書く画面の HbA1c の欄に「別の患者の値だった」が出て、外して確定する窓に、渡した紙が戻らないことが出る。第2版に前の値が残らない', async () => {
    const c = await start((x) => { sourceOf(x, 'a-nov').state = 'unlinked' })
    await beginCorrection()
    await waitFor(() => expect(squeeze(row('HbA1c').textContent)).toContain('別の患者の値だった'))
    fireEvent.click(within(row('HbA1c')).getByRole('button', { name: /差し込みを外す$/ }))
    await waitFor(() => expect(c.find('doc-1').cells.hba1c?.source ?? null).toBeNull())
    await waitFor(() => expect(locked(box('HbA1c'))).toBe(false))
    type(correctionReason(), '別の患者の検査結果だったため')
    fireEvent.click(checkButton())
    await waitFor(() => expect(win(/の訂正を確定する/)).not.toBeNull())
    const d = win(/の訂正を確定する/)
    expect(textOf(d)).toContain(squeeze('第1版は 2026/12/10 に渡しています。渡した紙は戻りません。第2版は未交付になります。'))
    await tap(inWin(d, '確定する'))
    await waitFor(() => expect(c.fact(c.find('doc-1')).versions).toHaveLength(2))
    const [first, second] = c.fact(c.find('doc-1')).versions
    expect([first!.cells.hba1c?.value, second!.cells.hba1c?.value ?? '']).toEqual(['7.4', ''])
  })
})

describe('HZ-104・HZ-110 訂正の下書き（第2版）を、書いている間に別の医師が破棄した（26.7。#1304 が E2b に回した場面）', () => {
  const LOST = 'この下書きは、別の画面で破棄されています。入力は残っていますが、保存できません。'
  /** 別の医師が破棄した（文書は第1版が確定済みのまま残る）。 */
  const discarded = (c: Counter) => { const d = c.find('doc-1'); Object.assign(d, { status: 'finalized', number: 1, ...d.fixed, fixed: null, correctionReason: null }) }
  const dead = async (c: Counter) => {
    await waitPage(LOST)
    // status は finalized（第1版）なので、status で決めると「先に確定されています」と知らせてしまう
    expect(page()).not.toMatch(/先に確定されています|確定した内容を確かめてください|を確定しました/)
    expect(finalizeDialog()).toBeNull()
    expect(box('行動の目標').value).toBe('打った行動の文')
    expect(locked(box('行動の目標'))).toBe(true)
    for (const b of [saveButton(), checkButton()]) expect(pressable(b)).toBe(false)
    expect(c.fact(c.find('doc-1')).versions).toHaveLength(1)
    await focusKept()
    const sent = c.writes().length
    await pause(3500)
    expect(c.writes()).toHaveLength(sent)
  }
  const write = async () => {
    const c = await start()
    await beginCorrection()
    type(correctionReason(), '目標の誤記のため')
    type(box('行動の目標'), '打った行動の文')
    return c
  }

  it('保存したら 409：破棄されたと知らせ、「確定されています」と書かない', async () => {
    const c = await write()
    discarded(c)
    fireEvent.click(saveButton())
    await dead(c)
  })
  it('確定の窓を開いた後に破棄され、確定が 409：同じ', async () => {
    const c = await write()
    fireEvent.click(checkButton())
    await waitFor(() => expect(finalizeDialog()).not.toBeNull())
    discarded(c)
    await tap(inWin(finalizeDialog(), '確定する'))
    await dead(c)
  })
  it('確定の応答がない間に破棄され（届いていなかった）、確かめ直しが 409：同じ', async () => {
    const c = await write()
    fireEvent.click(checkButton())
    await waitFor(() => expect(finalizeDialog()).not.toBeNull())
    c.lose(finalizePost, false)
    await tap(inWin(finalizeDialog(), '確定する'))
    discarded(c)
    await tap(inWin(finalizeDialog(), '確定されたか確かめる'))
    await dead(c)
  })
  it('破棄の後に、その医師が訂正を始め直した（番号は第2版、試みが違う。revision は同じ）：始め直した下書きに書き込まず、中身も欄に入れない', async () => {
    const c = await write()
    discarded(c)
    c.correcting('doc-1', { author: other })
    fireEvent.click(saveButton())
    await waitPage(LOST)
    expect(page()).not.toContain(SECRET.draft)
    expect(c.find('doc-1').cells.behavior_goal).toBeUndefined()
  })
})

describe('REQ-333・HZ-589 文書の取消：中身と渡した事実を見て、理由を書く', () => {
  it('窓に患者・内容の全体・渡した日・「渡した紙は戻りません」と理由の欄が出る。理由が空か201字なら押せない。取り消すと「交付後に取消」になり、渡せなくなる', async () => {
    const c = await start()
    const d = await openWin('取消にする', cancelWin)
    for (const t of ['架空 春子', '0000101', '第1版', '目標の文〔doc-1〕', '7.4', 'この文書は 2026/12/10 に渡しています。取消にしても、渡した紙は戻りません。', NO_NAMES]) expect(textOf(d), t).toContain(squeeze(t))
    const run = () => runIn(cancelWin(), /取消|取り消す/)
    expect(pressable(run())).toBe(false)
    type(reasonOf(d), '　 ')
    expect(pressable(run())).toBe(false)
    type(reasonOf(d), 'あ'.repeat(201))
    expect(pressable(run()) && !reasonOf(d).maxLength).toBe(false)
    type(reasonOf(d), '別の患者の文書だったため')
    await tap(run())
    await waitFor(() => expect(cancelWin()).toBeNull())
    expect(lastSent(c, cancelPost)).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', versionId: 'doc-1-v1', reason: '別の患者の文書だったため' })
    await waitFor(() => expect(itemText(TITLE)).toContain('交付後に取消'))
    await expectStopped('この文書は取消されています。')
    expect(pressable(button('訂正を始める'))).toBe(false)
    expect(pressable(button('取消にする'))).toBe(false)
    expect(detailText()).toContain('別の患者の文書だったため') // 医師には理由が残って見える
    await focusKept()
  })

  it('別の患者の値がある渡した文書：「渡した相手への連絡が要るかを決めてください。」。値がなければ出さない', async () => {
    await start((x) => { sourceOf(x, 'a-nov').state = 'unlinked' })
    const d = await openWin('取消にする', cancelWin)
    expect(textOf(d)).toContain('渡した相手への連絡が要るかを決めてください。')
    expect(textOf(d)).toContain('別の患者の値だった')
  })

  it('渡していない文書：渡したことも連絡のことも書かない', async () => {
    await start(undefined, {})
    const d = await openWin('取消にする', cancelWin)
    expect(textOf(d)).not.toMatch(/渡しています|渡した紙|連絡が要る/)
  })

  it.each([['version-not-latest', (c: Counter) => c.corrected('doc-1'), '第2版'], ['open-correction-exists', (c: Counter) => c.correcting('doc-1', { author: other }), '訂正中'], ['document-cancelled', (c: Counter) => c.cancelledElsewhere('doc-1'), '取消']] as const)('409 %s：見ていない版を取り消さず、読み直した今の状態を出す', async (_n, happen, now) => {
    const c = await start()
    const d = await openWin('取消にする', cancelWin)
    type(reasonOf(d), '架空の理由')
    happen(c)
    await tap(runIn(d, /取消|取り消す/))
    await pause()
    if (cancelWin() !== null) {
      expect(textOf(cancelWin())).not.toMatch(/取り消しました|取消にしました/)
      await shut(cancelWin())
    }
    await waitFor(() => expect(detailText()).toContain(now))
    expect(c.of(cancelPost)).toHaveLength(1)
  })

  it('応答がない：「取り消していない」と言い切らず、同じ requestId・同じ理由で確かめ直す', async () => {
    const c = await start()
    const d = await openWin('取消にする', cancelWin)
    type(reasonOf(d), '架空の理由')
    c.lose(cancelPost)
    await tap(runIn(d, /取消|取り消す/))
    await waitFor(() => expect(textOf(cancelWin())).toContain('分かりません'))
    expect(page()).not.toMatch(/取り消していません|取消にしていません|取り消せませんでした/)
    await tap(within(cancelWin()!).getAllByRole('button').find((b) => /もう一度|確かめる/.test(b.textContent ?? ''))!)
    await waitFor(() => expect(itemText(TITLE)).toContain('取消'))
    const sent = c.of(cancelPost).map((x) => x.body)
    expect(sent).toHaveLength(2)
    expect(sent[1]).toEqual(sent[0])
  })

  it('紹介状・HTML の形の文字：窓の中でも文字のまま出す', async () => {
    await start((x) => { x.find('doc-1').cells.guidance = { text: LITERAL }; x.fact(x.find('doc-1')).versions[0]!.cells = x.find('doc-1').cells })
    const d = await openWin('取消にする', cancelWin)
    expect(textOf(d)).toContain(squeeze(LITERAL))
  })
})

describe('REQ-333・HZ-104 ほかの医師の下書きの破棄（書き手でない医師）', () => {
  const others = async (correction = false) => {
    const c = open([], doctor, (x) => {
      if (correction) { x.put(withValues('doc-1', { author: other }), { title: TITLE }); x.correcting('doc-1') }
      else x.put(plan('doc-1', { author: other, cells: { goal: { text: SECRET.draft }, main_disease: { selected: ['diabetes'] } } }), { title: TITLE })
    })
    await openSelected(c, TITLE)
    return c
  }
  it.each([['新しい文書の下書き', false], ['訂正の下書き', true]] as const)('%s：書き手と最後の保存を出し、中身は出さない。［続きを書く］はなく、理由を書いて、見ていた番号の下書きだけを破棄する', async (_n, correction) => {
    const c = await others(correction)
    expect(mainText()).toContain('架空三郎')
    expect(button(/続きを書く/)).toBeNull()
    expect(page()).not.toContain(SECRET.draft)
    const d = await openWin('下書きを破棄する', discardWin)
    for (const t of ['架空 春子', '中身は表示できません。', '書き手：架空 三郎', '最後の保存', NO_NAMES]) expect(textOf(d), t).toContain(squeeze(t))
    const run = () => runIn(discardWin(), /破棄/)
    expect(pressable(run())).toBe(false)
    type(reasonOf(d), '書き手が退職したため')
    await tap(run())
    await waitPage('破棄しました')
    expect(lastSent(c, discardPost)).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', versionNumber: correction ? 2 : 1, attemptNumber: correction ? 2 : 1, reason: '書き手が退職したため' })
    // 20.14：［下書きを破棄する］→ DO の知らせ
    await waitFor(() => expect(focusText()).toContain('破棄しました'))
    if (correction) await waitFor(() => expect(pressable(button(PRINT)), '訂正をやめたのに、元の版を渡せないまま').toBe(true))
    else expect(squeeze(screen.getByRole('region', { name: 'この患者の文書' }).textContent)).not.toContain(TITLE)
  })

  it('窓を開いた後に、書き手が確定した（409 no-open-draft）：破棄したと書かず、確定された今の状態を出す', async () => {
    const c = await others()
    const d = await openWin('下書きを破棄する', discardWin)
    type(reasonOf(d), '架空の理由')
    c.finalizedElsewhere('doc-1')
    c.facts.clear()
    c.fact(c.find('doc-1')).title = TITLE
    await tap(runIn(d, /破棄/))
    await pause()
    if (discardWin() !== null) await shut(discardWin())
    expect(page()).not.toContain('破棄しました')
    await waitFor(() => expect(detailText()).toContain('第1版'))
  })

  it('看護師には、どの下書きの破棄も出ない', async () => {
    const c = open([], nurse, (x) => x.put(plan('doc-1', { author: other }), { title: TITLE }))
    await openSelected(c, TITLE)
    expect(button(/破棄/)).toBeNull()
  })
})

describe('HZ-584・HZ-588 DOC-V20（知らせの確かめだけ。写しの窓は含まない）確定の後の知らせを、1件ずつ確かめて1回で記録する', () => {
  const RUN = 'このまま渡してよいと記録する'
  /** 知らせが2件ある未交付の文書：写した元が訂正（か取消）され、検査結果に取り込めていない訂正がある。 */
  const two = async (origin: 'corrected' | 'cancelledElsewhere' = 'corrected') => {
    const c = open([], doctor, (x) => {
      x.put(fixedPlan('doc-aug', OLD), { title: '前回の計画Z' })
      const d = withValues('doc-1')
      d.cells.guidance = { text: '前回の指導の文', copiedFrom: 'doc-aug-v1' }
      x.put(d, { title: TITLE })
      x[origin]('doc-aug')
      sourceOf(x, 'a-nov').blocked = 'rj-1'
    })
    await openSelected(c, TITLE)
    await waitFor(() => expect(button(RUN), `［${RUN}］がない`).not.toBeNull())
    return c
  }
  const boxes = () => within(screen.getByRole('region', { name: '選んだ文書' })).queryAllByRole<HTMLInputElement>('checkbox')
  /** その欄の知らせ：チェックを1つだけ含む、いちばん外側の範囲の文字（ほかの知らせの文は入らない）。 */
  const noticeOf = (field: string) => {
    const around = boxes().map((b) => {
      let at: HTMLElement = b
      while (at.parentElement !== null && within(at.parentElement).queryAllByRole('checkbox').length === 1) at = at.parentElement
      return squeeze(at.textContent)
    }).filter((t) => t.includes(field))
    expect(around, `「${field}」のことだと書いた知らせ（チェックのそば）が1つでない`).toHaveLength(1)
    return around[0]!
  }
  const REREAD = '取消されました。別の患者の内容が含まれていないか、写した文を読み直してください。'

  it('写した元の取消：どの欄の、いつの計画のことかと、取消されたこと・写した文の読み直しの頼みが、その知らせのチェックのそばに出る。写した文も読める。確かめるまで印刷も交付も押せず、記録すると、取消を確かめたことが送られて渡せる', async () => {
    const c = await two('cancelledElsewhere')
    expect(noticeOf('指導の内容')).toContain(REREAD)
    expect(noticeOf('指導の内容')).toContain('2026/08/27')
    expect(noticeOf('HbA1c')).not.toContain('取消されました')
    expect(detailText()).toContain('前回の指導の文')
    await expectStopped('まだ確かめていない知らせ')
    expect(boxes().map((b) => b.checked)).toEqual([false, false])
    for (const b of boxes()) fireEvent.click(b)
    // チェックしただけでは、まだ渡せない
    for (const name of [PRINT, HANDOVER]) expect(pressable(button(name)), name).toBe(false)
    await tap(button(RUN))
    expect((lastSent(c, acknowledgePost).acknowledged as Json[]).map((n) => [n.fieldKey, n.kind, n.observedId]).sort()).toEqual([['guidance', 'copied_cancelled', 'doc-aug-v1'], ['hba1c', 'lab_blocked_correction', 'rj-1']])
    for (const name of [PRINT, HANDOVER]) await waitFor(() => expect(pressable(button(name)), name).toBe(true))
  })

  it('写した元の訂正と、取り込めていない訂正：それぞれの事実が、どの欄のことかと一緒に、対応するチェックのそばに出る', async () => {
    await two()
    expect(noticeOf('指導の内容')).toMatch(/2026\/08\/27.*第2版(になりました|に訂正されました)/)
    expect(noticeOf('指導の内容')).not.toContain('取り込めて')
    expect(noticeOf('HbA1c')).toMatch(/検査結果に.*取り込めてい(ない|ません)/)
    expect(noticeOf('HbA1c')).not.toMatch(/第2版|取消されました/)
  })

  it('全部にチェックがそろうまで押せず、まとめてチェックする操作はない。送るのは1回で全部。記録すると渡せるようになり、「確かめ済み」が残り、フォーカスは知らせ', async () => {
    const c = await two()
    await expectStopped('まだ確かめていない知らせ')
    expect(boxes().map((b) => b.checked)).toEqual([false, false])
    expect(button(/すべて|まとめて/)).toBeNull()
    expect(pressable(button(RUN))).toBe(false)
    fireEvent.click(boxes()[0]!)
    expect(pressable(button(RUN))).toBe(false)
    fireEvent.click(boxes()[1]!)
    await tap(button(RUN))
    expect(c.of(acknowledgePost)).toHaveLength(1)
    const sent = lastSent(c, acknowledgePost)
    expect(sent).toMatchObject({ patientId: 'p-1', encounterId: 'e-1', versionId: 'doc-1-v1' })
    expect((sent.acknowledged as Json[]).map((n) => [n.fieldKey, n.kind, n.observedId]).sort()).toEqual([['guidance', 'copied_superseded', 'doc-aug-v2'], ['hba1c', 'lab_blocked_correction', 'rj-1']])
    await waitFor(() => expect(pressable(button(PRINT))).toBe(true))
    await waitFor(() => expect(detailText()).toContain('確かめ済み（10:20架空一郎）'))
    await focusKept()
    expect(focusText()).toMatch(/記録しました/)
  })

  it('チェックの後に知らせが変わった（409 document-notices-changed）：読み直した知らせに替え、チェックをすべて外す。見ていない知らせを確かめたことにしない', async () => {
    const c = await two()
    for (const b of boxes()) fireEvent.click(b)
    sourceOf(c, 'a-nov').blocked = 'rj-2'
    await tap(button(RUN))
    await waitFor(() => expect(boxes().map((b) => b.checked)).toEqual([false, false]))
    expect(pressable(button(RUN))).toBe(false)
    expect(c.fact(c.find('doc-1')).acknowledged).toEqual([])
    for (const b of boxes()) fireEvent.click(b)
    await tap(button(RUN))
    await waitFor(() => expect(c.fact(c.find('doc-1')).acknowledged).toContain('hba1c/lab_blocked_correction/rj-2'))
    const ids = c.of(acknowledgePost).map((x: Call) => x.body.requestId)
    expect(new Set(ids).size).toBe(2)
  })

  it('応答がない：同じ requestId・同じ一覧で確かめ直す', async () => {
    const c = await two()
    for (const b of boxes()) fireEvent.click(b)
    c.lose(acknowledgePost)
    await tap(button(RUN))
    await waitFor(() => expect(mainText()).toContain('分かりません'))
    expect(pressable(button(PRINT))).toBe(false)
    const again = [button(RUN), ...screen.getAllByRole('button').filter((b) => /もう一度試す|記録されたか確かめる/.test(b.textContent ?? ''))].findLast((b) => pressable(b))
    await tap(again ?? null)
    await waitFor(() => expect(pressable(button(PRINT))).toBe(true))
    const sent = c.of(acknowledgePost).map((x) => x.body)
    expect(sent[1]).toEqual(sent[0])
  })

  it.each([['出所の訂正', 'superseded'], ['出所の取消', 'withdrawn'], ['結び付けの取消', 'unlinked']] as const)('%sには、この操作を出さない（確かめれば渡せる、と読ませない）', async (_n, state) => {
    const c = open([], doctor, (x) => { x.put(withValues('doc-1'), { title: TITLE }); sourceOf(x, 'a-nov').state = state })
    await openSelected(c, TITLE)
    await expectStopped('渡せない理由')
    expect(button(RUN)).toBeNull()
    expect(boxes()).toEqual([])
  })
})

describe('HZ-008 DOC-V13 患者の取り違えの 409：記録していないと書き、［患者を開き直す］だけを置く', () => {
  const MIX = () => problem(409, 'document-context-mismatch')
  it.each([
    ['印刷', PRINT, /を印刷する/, '印刷する'], ['交付', HANDOVER, /の交付を記録する/, HANDOVER], ['訂正の開始', '訂正を始める', /訂正/, null], ['取消', '取消にする', /取消/, null],
  ] as const)('%s：送り直しの操作を出さない', async (_n, entry, name, run) => {
    const c = await start(undefined, { prints: [{}] })
    const d = await openWin(entry, () => win(name))
    c.answer((k) => k.method === 'POST' && k.path.startsWith('/api/documents/'), MIX)
    if (entry === '取消にする') type(reasonOf(d), '架空の理由')
    if (entry === HANDOVER) fireEvent.click(within(d).getByRole('radio', { name: /窓口で手渡し/ }))
    await tap(run === null ? runIn(d, entry === '取消にする' ? /取消|取り消す/ : /訂正を始める/) : inWin(d, run))
    await waitFor(() => expect(screen.queryByRole('button', { name: '患者を開き直す' })).not.toBeNull())
    expect(screen.queryByRole('button', { name: /もう一度|確かめる$|試す/ })).toBeNull()
    expect(page()).toContain('開いている患者と、この文書の患者か受付が合いません。')
    const sent = c.writes().length
    c.answer(patientRead, () => json({ status: 500 }, 500))
    await pause(200)
    expect(c.writes()).toHaveLength(sent)
    expect(c.fact(c.find('doc-1'))).toMatchObject({ handovers: [], cancelled: null })
  })
})
