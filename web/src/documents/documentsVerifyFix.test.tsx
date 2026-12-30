// 文書の一覧と窓口（DO）で、レビューと動作確認（PR #1374）の指摘を直したことの試験（docs/specs/documents.md 20.9・20.13・28節）。受入テストの部品（偽のサーバー）を使う。架空の値だけを使う。
import { fireEvent, screen, waitFor, within } from '@testing-library/react'
import { afterEach, describe, expect, it, vi } from 'vitest'
import type { Counter } from './documentsCounterKit.test'
import {
  ALREADY, button, chosen, choose, clerk, close, detailText, doctor, documentRead, fixedPlan, focusText, HANDOVER, handoverPost, handoverWin, haruko2, inWin, itemOf, itemText, know, listRead, listText, near, OLD, open, openDocuments, openHandover, other, openPrint, openSelected, page, pause, press, pressable, PRINT, printed,
  printPost, printThrough, printWin, problem, record, runHandover, runPrint, select, server500, sourceOf, squeeze, tap, textOf, waitPage, win, withValues, afterPrint,
} from './documentsCounterKit.test'

vi.setConfig({ testTimeout: 20_000 })
afterEach(close)

const A = '療養計画書A'
const B = '紹介状B'
const GIVE = '紙を患者に渡してください'
const WAITING = `${A}（2026/12/12 の受付）第1版の${ALREADY}`
const KEEP = '確かめるまで、紙を渡さないでください。'
const AGAIN = '紙が出なかった（もう一度印刷する）'
const start = async (prepare: (c: Counter) => void = () => undefined, session = clerk) => {
  const c = open([], session, (x) => {
    x.put(withValues('doc-1'), { title: A })
    prepare(x)
  })
  await openSelected(c, A)
  return c
}
/** 第1版を刷って交付を記録したが、応答だけが失われた。 */
const lost = async (prepare?: (c: Counter) => void) => {
  const c = await start(prepare)
  await printThrough()
  c.lose(handoverPost)
  await record()
  await waitFor(() => expect(textOf(handoverWin())).toContain(squeeze('記録できたか分かりません。')))
  return c
}
const verify = () => tap(inWin(handoverWin(), '記録されたか確かめる'))

describe('HZ-589・HZ-590・HZ-592 交付の確かめ直しが 200 でも、手元の紙と違う版なら渡してよいと書かない', () => {
  const replaced = async () => {
    await waitPage(`${ALREADY}が、紙を渡さないでください。新しい版（第2版）があります。一覧から選び直してください。`)
    expect(page()).not.toContain(GIVE)
    expect(page()).toContain(squeeze(WAITING))
    // 手元の古い紙のまま、新しい版の印刷・交付へ進ませない
    expect(detailText()).toContain('左の一覧から文書を選んでください。')
    for (const name of [PRINT, HANDOVER]) expect(pressable(button(name)), name).toBe(false)
    expect(focusText()).toContain(ALREADY)
  }
  it('応答が失われた間に、医師が訂正の第2版を確定した', async () => {
    const c = await lost()
    c.corrected('doc-1')
    await verify()
    await replaced()
  })
  it('その後の読み直しに失敗し、もう一度［読み直す］を押した', async () => {
    const c = await lost()
    c.corrected('doc-1')
    c.answer(documentRead, server500)
    await verify()
    await waitPage('渡してよいかを確かめられませんでした。確かめるまで紙を渡さないでください。')
    fireEvent.click(near('渡してよいかを確かめられませんでした。', '読み直す')!)
    await replaced()
  })
  it('第2版がさらに訂正中でも、「渡してください」と書かない', async () => {
    const c = await lost()
    c.corrected('doc-1')
    c.correcting('doc-1', { author: other })
    await verify()
    await replaced()
  })
})

describe('HZ-006・HZ-007・HZ-592 交付の確かめ直しの後、読み直しを待つ間（documents.md 20.9・20.13）', () => {
  /** 確かめ直しの 200 の後、文書の読み直しの応答を止めた所。 */
  const waiting = async () => {
    const c = await lost((x) => x.put(fixedPlan('doc-2'), { title: B }))
    const read = c.hold(documentRead)
    await verify()
    await waitFor(() => expect(read.arrived()).toBe(true))
    return { c, read }
  }
  it('待つ間も、どの文書かと「確かめるまで紙を渡さないでください。」を出し、フォーカスは知らせ。閉じるボタンは置かない。届いたら書き換える', async () => {
    const { read } = await waiting()
    await waitPage(`${WAITING}（10:21）。今も渡してよいかを確かめています。確かめるまで紙を渡さないでください。`)
    expect(page()).not.toContain(GIVE)
    expect(focusText()).toContain('確かめています')
    const notice = document.querySelector<HTMLElement>('[data-focus="notice"]')!
    expect(within(notice).queryAllByRole('button')).toEqual([])
    expect([...notice.querySelectorAll('b')].map((b) => b.textContent)).toEqual(['紙を渡さないでください。'])
    await read.release()
    await waitPage(`${WAITING}（10:21）。${GIVE}。`)
    expect(page()).not.toContain('確かめています')
    expect(focusText()).toContain(GIVE)
  })
  it('待つ間に別の所へ移したフォーカスを、届いたときに奪わない', async () => {
    const { read } = await waiting()
    const at = button('読み直す')!
    at.focus()
    await read.release()
    await waitPage(GIVE)
    expect(document.activeElement).toBe(at)
  })

  const ends = [['読めた', (r: Awaited<ReturnType<typeof waiting>>['read']) => r.release()], ['失敗した', (r: Awaited<ReturnType<typeof waiting>>['read']) => r.answer(server500())]] as const
  it.each(ends)('別の文書を選んだ後に読み直しが%s：今の文書の画面に「渡してください」も「確かめられませんでした」も出さず、どの文書かを書いて、渡さないよう知らせる', async (_n, end) => {
    const { read } = await waiting()
    await select(B)
    const late = `${A}（2026/12/12 の受付）の交付の記録の結果を、画面に出しませんでした。文書を開いて確かめてください。${KEEP}`
    await waitPage(late) // 届くのを待たずに知らせる
    await end(read)
    await pause()
    expect(page()).not.toContain(GIVE)
    expect(page()).not.toContain(ALREADY)
    expect(page()).toContain(squeeze(late))
    expect(detailText()).toContain('目標の文〔doc-2〕')
  })
  it.each(ends)('別の患者を開いた後に読み直しが%s：前の患者の氏名と文書の名前なしで、渡さないよう知らせる', async (_n, end) => {
    const { c, read } = await waiting()
    c.put(fixedPlan('doc-9', { patient: haruko2, encounterId: 'e-2' }), { title: '療養計画書Z' })
    know(c)
    await openDocuments(haruko2)
    await waitPage(`別の患者を開いたため、前の患者の文書の操作（交付の記録）の結果を画面に出しませんでした。前の患者の「文書」を開いて確かめてください。${KEEP}`)
    await end(read)
    await pause()
    expect(page()).not.toContain(GIVE)
    for (const former of ['架空春子', A, B, ALREADY]) expect(page(), former).not.toContain(former)
  })
  it('同じ患者の会計連携へ移った：渡さないよう知らせる', async () => {
    const { read } = await waiting()
    fireEvent.click(within(screen.getByRole('navigation', { name: '業務の行き先' })).getByRole('button', { name: '会計連携' }))
    await waitPage(`${A}（2026/12/12 の受付）の交付の記録の結果を、画面に出しませんでした。`)
    await read.release()
    await pause()
    expect(page()).toContain(KEEP)
    expect(page()).not.toContain(GIVE)
  })
  it('ロックした：知らせも文書の名前も残さない', async () => {
    const { read } = await waiting()
    press('ロック')
    await screen.findByRole('dialog', { name: '画面ロック' })
    await read.release()
    await pause()
    for (const t of [A, ALREADY, '画面に出しませんでした', GIVE]) expect(page(), t).not.toContain(squeeze(t))
  })
  it.each([
    ['別の文書を選んだ', () => select(B)],
    ['印刷の窓を開いた', () => openPrint()],
  ])('読み直しに失敗して［読み直す］が出ている間に%s：「渡さないで」を黙って消さない', async (_n, go) => {
    const c = await lost((x) => x.put(fixedPlan('doc-2'), { title: B }))
    c.answer(documentRead, server500)
    await verify()
    await waitPage('渡してよいかを確かめられませんでした。')
    await waitFor(() => expect(pressable(button(PRINT))).toBe(true))
    await go()
    await waitPage(`${A}（2026/12/12 の受付）の交付の記録の結果を、画面に出しませんでした。文書を開いて確かめてください。${KEEP}`)
  })
})

describe('HZ-590・HZ-592 氏名の変更で断られた後の読み直しで、版も替わっていた', () => {
  const both = (c: Counter) => {
    c.rename('p-1', '仮名 春子', 'カメイ ハルコ')
    c.corrected('doc-1')
  }
  it('交付：刷っていない第2版を「印刷の画面に送りました」と書かず、「この紙は渡さないでください。」と［閉じる］だけにする', async () => {
    const c = await start()
    await printThrough()
    c.answer(handoverPost, () => {
      both(c)
      return problem(409, 'patient-demographics-changed')
    })
    await record()
    await waitFor(() => expect(textOf(handoverWin())).toContain(squeeze('まだ記録していません。この紙は渡さないでください。新しい版（第2版）があります。')))
    expect(textOf(handoverWin())).not.toContain(squeeze('第2版を印刷の画面に送りました'))
    expect(within(handoverWin()!).getAllByRole('button').map((b) => b.textContent)).toEqual(['閉じる'])
  })
  it('印刷：窓で確かめた第1版と違う紙に差し替えて刷らせない', async () => {
    const c = await start()
    await openPrint()
    c.answer(printPost, () => {
      both(c)
      return problem(409, 'patient-demographics-changed')
    })
    await tap(runPrint())
    await waitFor(() => expect(textOf(printWin())).toContain(squeeze('新しい版（第2版）があります。')))
    expect(within(printWin()!).getAllByRole('button').map((b) => b.textContent)).toEqual(['閉じる'])
    expect(printed).toHaveLength(0)
  })
})

describe('REQ-332 交付の窓の「本日の受付」：読めないことを「ない」と書かず、古い一覧で決めない（documents.md 20.9）', () => {
  const NONE = '本日の受付がないため'
  it('刷った後に一覧を読めない：窓を進めず、読めたら受付の時刻が出る', async () => {
    const c = await start()
    await openPrint()
    await tap(runPrint())
    await waitFor(() => expect(printed).toHaveLength(1))
    c.answer(listRead, server500)
    await afterPrint()
    await waitFor(() => expect(textOf(printWin())).toContain(squeeze('本日の受付を読み込めませんでした。交付を記録するまで、この紙は渡さないでください。')))
    expect(handoverWin()).toBeNull()
    expect(page()).not.toContain(NONE)
    await tap(inWin(printWin(), 'もう一度試す'))
    await waitFor(() => expect(textOf(handoverWin())).toContain(squeeze('本日 09:55 の受付で渡します')))
  })
  it('帯から開くときに一覧を読めない：窓を開かず、そう書く', async () => {
    const c = await start()
    c.answer(listRead, server500)
    fireEvent.click(button(HANDOVER)!)
    await waitPage('本日の受付を読み込めませんでした。窓は開いていません。もう一度押してください。')
    expect(handoverWin()).toBeNull()
    expect(focusText()).toContain('本日の受付を読み込めませんでした')
  })
  it('一覧を読んだ後に、2つ目の本日の受付ができた：帯から開くと2つを並べ、選ぶまで記録できない', async () => {
    const c = await start((x) => x.fact(x.find('doc-1')).prints.push({ version: 1, printNumber: 1, printedAt: '2026-12-12T01:10:00Z', printedByName: '架空 事務子' }))
    c.secondVisit()
    const d = await openHandover()
    await waitFor(() => expect(within(d).queryByRole('radio', { name: /14:00\s*内科/ })).not.toBeNull())
    expect(chosen(d)).toEqual([])
    choose(d, '窓口で手渡し')
    expect(pressable(runHandover())).toBe(false)
    expect(textOf(d)).not.toContain(squeeze('の受付で渡します'))
  })
  it('もう渡した版：渡した日時・職員・渡し方と、記録が増えることを窓に出す', async () => {
    await start((x) => x.fact(x.find('doc-1')).handovers.push({ version: 1, handedAt: '2026-12-12T01:12:00Z', handedByName: '架空 看子', methodLabel: '郵送', handoverEncounterId: 'e-1' }))
    expect(textOf(await openHandover())).toContain(squeeze('第1版は、2026/12/12 10:12 に 架空 看子 が渡したと記録しています（郵送）。もう一度記録すると、交付の記録が1件増えます。'))
  })
})

describe('UI-5-11 紙が出なかった（もう一度印刷する）', () => {
  it('読み直しを待つ間にログアウトを始めた：印刷の窓を開かない', async () => {
    const c = await start()
    await printThrough()
    const read = c.hold(documentRead)
    fireEvent.click(inWin(handoverWin(), AGAIN)!)
    await waitFor(() => expect(read.arrived()).toBe(true))
    const out = c.hold((k) => k.path === '/api/auth/logout')
    press('ログアウト')
    await waitFor(() => expect(out.arrived()).toBe(true))
    await read.release()
    await pause()
    expect(printWin()).toBeNull()
  })
  it('離れないなら、印刷の窓を開き直す', async () => {
    await start()
    await printThrough()
    await tap(inWin(handoverWin(), AGAIN))
    await waitFor(() => expect(printWin()).not.toBeNull())
  })
})

describe('HZ-592 印刷の結果が分からない後に断られた', () => {
  it('「印刷していません」と言い切らず、紙が出ていないことと理由を書く', async () => {
    const c = await start()
    await openPrint()
    c.lose(printPost)
    await tap(runPrint())
    await waitPage('印刷の記録ができたか分かりません。')
    c.correcting('doc-1', { author: other })
    await tap(inWin(printWin(), 'もう一度試す'))
    await waitFor(() => expect(textOf(printWin())).toContain('医師が訂正中です。'))
    expect(textOf(printWin())).toContain(squeeze('印刷の記録ができたか分かりません。紙は出ていません。'))
    expect(textOf(printWin())).not.toContain('印刷していません')
  })
})

describe('HZ-589 取消の窓：前の版を渡したかを読めない', () => {
  it('一覧を読めなければ「前の版を渡したかを確かめられません」と書く。読めれば渡した日を書く', async () => {
    const c = await start((x) => {
      x.fact(x.find('doc-1')).handovers.push({ version: 1, handedAt: '2026-12-12T01:12:00Z', handedByName: '架空 事務子', methodLabel: '窓口で手渡し', handoverEncounterId: 'e-1' })
      x.corrected('doc-1')
    }, doctor)
    c.answer(listRead, server500)
    fireEvent.click(button('取消にする')!)
    await waitFor(() => expect(textOf(win(/取消/))).toContain(squeeze('前の版を渡したかを確かめられません（文書の一覧を読み込めませんでした）。渡していれば、取消にしても、渡した紙は戻りません。')))
    fireEvent.click(inWin(win(/取消/), 'やめる')!)
    fireEvent.click(button('取消にする')!)
    await waitFor(() => expect(textOf(win(/取消/))).toContain(squeeze('この文書は 2026/12/12 に渡しています。')))
    expect(textOf(win(/取消/))).not.toContain('確かめられません')
  })
})

describe('HZ-591・HZ-599 窓を開く前の読み直しで渡せないと分かった', () => {
  it('右の面だけでなく、左の一覧と件数も今の状態になる', async () => {
    const c = await start()
    expect(itemText(A)).toContain('未交付')
    c.cancelledElsewhere('doc-1')
    fireEvent.click(button(PRINT)!)
    await waitFor(() => expect(itemText(A)).toContain('取消'))
    expect(itemText(A)).not.toContain('未交付')
    expect(squeeze(screen.getByRole('heading', { level: 1 }).parentElement!.textContent)).not.toContain('未交付')
    expect(printWin()).toBeNull()
  })
})

describe('UI-4-2・VD-1-3 一覧の印の形と、選んでいる文書（ui-guidelines.md 4節の文書の印、visual-design.md 5.5節）', () => {
  const shapeOf = (title: string, text: string) => {
    const found = [...itemOf(title).querySelectorAll<HTMLElement>('span')].find((e) => squeeze(e.textContent) === squeeze(text))
    expect(found, `${title} に「${text}」がない`).toBeDefined()
    return found!.className
  }
  it('2px の実線は「未交付」だけ。渡せない・訂正中・確かめられないは注意の形、交付後の2つは「交付済み」と同じ細い枠、別の患者の値は太い枠', async () => {
    const hand = { version: 1, handedAt: '2026-12-12T01:12:00Z', handedByName: '架空 事務子', methodLabel: '窓口で手渡し', handoverEncounterId: 'e-1' }
    const c = open([], doctor, (x) => {
      x.put(withValues('doc-1'), { title: A })
      sourceOf(x, 'a-nov').state = 'unlinked'
      x.put(fixedPlan('doc-2'), { title: B })
      x.correcting('doc-2')
      x.put(fixedPlan('doc-3'), { title: '紹介状C', handovers: [hand] })
      x.corrected('doc-3')
      x.put(fixedPlan('doc-4', OLD), { title: '紹介状D', handovers: [hand] })
      x.cancelledElsewhere('doc-4')
    })
    know(c)
    await openDocuments()
    await waitFor(() => expect(listText()).toContain('紹介状D'))
    expect(shapeOf(B, '未交付')).toMatch(/need/)
    for (const [title, text] of [[A, '渡せない'], [B, '渡せない：訂正中']] as const) {
      expect(shapeOf(title, text), text).toMatch(/mark/)
      expect(shapeOf(title, text), text).not.toMatch(/need/)
    }
    expect(shapeOf(A, '別の患者の値だった')).toMatch(/mark.*strong/)
    expect(shapeOf('紹介状C', '交付後に訂正')).toMatch(/plain/)
    expect(shapeOf('紹介状D', '交付後に取消')).toMatch(/plain/)
  })
  it('同じ題の文書が2つあるとき、選んだ行にだけ「選択中」と出る。右の題には版と「未交付」が並ぶ', async () => {
    const c = open([], clerk, (x) => {
      x.put(fixedPlan('doc-1'), { title: '療養計画書' })
      x.put(fixedPlan('doc-2'), { title: '療養計画書' })
    })
    know(c)
    await openDocuments()
    const rows = () => [...document.querySelectorAll<HTMLElement>('[data-document]')].map((e) => e.textContent!.includes('選択中'))
    await waitFor(() => expect(rows()).toEqual([false, false]))
    fireEvent.click(within(document.querySelectorAll<HTMLElement>('[data-document]')[1]!).getByRole('button', { name: '療養計画書' }))
    expect(rows()).toEqual([false, true])
    await waitFor(() => expect(squeeze(screen.getAllByRole('heading', { level: 2 }).at(-1)!.textContent)).toBe('療養計画書第1版未交付'))
  })
})

describe('UI-7-6 DOC-V16 見出しの［読み直す］', () => {
  it('待つ間も押したボタンを disabled にせず、フォーカスを残す。2度押しても読みは1回', async () => {
    const c = await start()
    const b = button('読み直す')!
    b.focus()
    const read = c.hold(listRead)
    const before = c.of(listRead).length
    fireEvent.click(b)
    await waitFor(() => expect(read.arrived()).toBe(true))
    expect(b.textContent).toBe('読み直しています…')
    expect([(b as HTMLButtonElement).disabled, b.getAttribute('aria-disabled')]).toEqual([false, 'true'])
    fireEvent.click(b)
    expect(c.of(listRead)).toHaveLength(before + 1)
    await read.release()
    await waitFor(() => expect(b.textContent).toBe('読み直す'))
    expect(document.activeElement).toBe(b)
  })
})

describe('確定した版の、画面が書かせない欄（documents.md 20.10）', () => {
  it('「載せます」（確定の前の文）でなく「載せています」と書く', async () => {
    const c = await start(undefined, doctor)
    fireEvent.click(button('取消にする')!)
    await waitFor(() => expect(win(/取消/)).not.toBeNull())
    expect(textOf(win(/取消/))).toMatch(/載せています/)
    expect(textOf(win(/取消/))).not.toMatch(/載せます/)
    expect(c.of((k) => k.method === 'POST' && k.path.endsWith('/cancellation'))).toEqual([])
  })
})

