// #550 の E2c（文書の設定の画面。REQ-330・331 の11・332・333）の、実装者の試験。受入テスト（documentSettings*.acceptance.test.tsx）にない場面だけを置く：
// 応答が届かなかった自分の変更を「先に変えられた」と読ませない（名前の変更・見直しの月数）／別々の検査会社の項目が2つある欄の読み分け（HZ-586）／
// 先に変わった所の見せ方／続けての押しで2つの欄を外さない／離れる前の確かめ／フォーカス。設計は docs/specs/documents.md 29節。
import { cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it } from 'vitest'
import { callsTo, nav, once, problem } from '../questionnaires/testkit.test'
import {
  area, box, careName, chosen, choose, commit, editField, field, fieldDialog, fieldLine, fieldLines, focusKept, has, identity, lab, listGet, main, mainText, methodPatch, offline, open, openEditor, openNew, order, press, pressAfterLooking, processedOnly, retryName, reviewPut, save,
  saved, says, seen, serveSettings, settle, squeeze, startField, templatePatch, type, unsaid, usual, versionPost, type DocServer,
} from './documentSettingsKit.test'

const versions = (server: DocServer) => callsTo(server, 'POST', versionPost)
const patches = (server: DocServer) => callsTo(server, 'PATCH', templatePatch)
const renamed = '架空の直した様式'
const hbA = { sourceId: 'src-a', itemCode: 'HBA1C' }
const hbB = { sourceId: 'src-b', itemCode: 'HBA1C' }
/** 同じ符号 HBA1C が、検査会社ごとに違う検査（HbA1c と尿たんぱく）を指す欄。 */
const twoCompanies = () => usual().map((t) => (t.templateId === 't-care' ? { ...t, fields: [identity(), lab('f_lab', '調べた値', 'mg/dL', hbA, hbB)] } : t))
/** フォーカスのある要素の文（知らせの枠なら、その全部）。ボタンや入力の文は数えない。 */
const focused = () => (document.activeElement?.matches('div') === true ? squeeze(document.activeElement.textContent) : '')
/** ブラウザの「閉じる・再読み込み」の確かめが出るか。 */
const asksBeforeUnload = () => {
  const e = new Event('beforeunload', { cancelable: true })
  window.dispatchEvent(e)
  return e.defaultPrevented
}

describe('様式の名前の変更の応答が届かない（PATCH には requestId がないので、読み直した今の名前で決める）', () => {
  it('サーバーでは済んでいた：先に変えられたと書かず、続けて版を1つ保存する。名前の変更は1回だけ送る', async () => {
    const server = await open()
    await openEditor()
    type(main(), '様式の名前', renamed)
    type(main(), '紙の題', '架空の直した題')
    once(server, 'PATCH', templatePatch, processedOnly(server))
    save()
    await saved(3)
    for (const text of ['先に変えられて', '保存していません', '確かめられませんでした']) unsaid(text)
    await seen(`様式の名前は「${renamed}」になっています`)
    expect(patches(server)).toHaveLength(1)
    expect(server.find('t-care')).toMatchObject({ name: renamed, title: '架空の直した題', versionNumber: 3 })
  })

  it('サーバーでは済んでいて、一覧も読めない：言い切らない。もう一度送って 409 になっても、今の名前が自分の入れた名前なら、済んだものとして版の保存へ進む', async () => {
    const server = await open()
    await openEditor()
    type(main(), '様式の名前', renamed)
    type(main(), '紙の題', '架空の直した題')
    once(server, 'PATCH', templatePatch, processedOnly(server))
    once(server, 'GET', listGet, offline)
    save()
    await within(main()).findByRole('button', { name: retryName })
    await seen('様式の名前を変えられたか、確かめられませんでした')
    for (const text of ['先に変えられて', '保存していません', 'を保存しました']) unsaid(text)
    expect(versions(server)).toEqual([])
    await focusKept()
    await pressAfterLooking(main, retryName)
    await saved(3)
    expect(patches(server)).toHaveLength(2) // 2回目は、古い revision なので 409
    unsaid('先に変えられて')
    expect(server.find('t-care')).toMatchObject({ name: renamed, versionNumber: 3 })
  })

  it('届いていなかった：今の名前のままと書き、版を送らない。もう一度の保存で、名前も版も1回ずつ変わる', async () => {
    const server = await open()
    await openEditor()
    type(main(), '様式の名前', renamed)
    type(main(), '紙の題', '架空の直した題')
    once(server, 'PATCH', templatePatch, offline)
    save()
    await seen(`今の名前は「${careName}」のままです`)
    expect(versions(server)).toEqual([])
    expect(box(main(), '様式の名前').value).toBe(renamed)
    await pressAfterLooking(main, '第3版として保存する')
    await saved(3)
    expect(server.find('t-care')).toMatchObject({ name: renamed, revision: 4, versionNumber: 3 })
  })
})

describe('見直しの月数：応答が届かなかった自分の変更が、後からサーバーに届いた', () => {
  it('送り直しが 409 で、今の値が入力と同じ：「保存していません」と書かず、今の設定が入力と同じと書く', async () => {
    const server = await open()
    const region = () => area('療養計画書の見直しの目安')
    await waitFor(() => box(region(), '療養計画書の見直しの目安'))
    let late = () => undefined as unknown
    once(server, 'PUT', reviewPut, (call) => {
      late = () => server.process(call)
      return offline()
    })
    type(region(), '療養計画書の見直しの目安', '4')
    type(region(), '変える理由', '架空の理由')
    press(region(), '保存する')
    await says(region, '確かめられませんでした')
    late()
    await pressAfterLooking(region, '保存する')
    await says(region, '今の設定は、入力と同じ「4か月」になっています')
    for (const text of ['保存していません', '保存しました', 'まだ設定に入っていません']) unsaid(text)
    expect(callsTo(server, 'PUT', reviewPut)).toHaveLength(2)
    expect(server.review).toEqual({ value: 4, source: 'stored', revision: 1 })
    await focusKept()
  })
})

describe('HZ-586：別々の検査会社の項目が2つある欄で、どの項目がどの会社のものか読み分けられる', () => {
  it('同じ符号でも会社ごとに違う検査を、表でも窓でも1項目1行で、名前・〔符号〕・その検査会社の組で出す', async () => {
    await open(serveSettings(twoCompanies()))
    await openEditor()
    await says(() => fieldLine('調べた値'), '尿たんぱく')
    const pairs = ['「HbA1c（NGSP）」〔HBA1C〕架空検査センター', '「尿たんぱく」〔HBA1C〕架空第二検査所'].map(squeeze)
    const lines = [...fieldLine('調べた値').querySelectorAll('span')].map((s) => squeeze(s.textContent)).filter((t) => t.includes('検査結果の'))
    expect(lines).toEqual(pairs.map((p) => `検査結果の${p}`))
    const dialog = await editField('調べた値')
    const picked = within(dialog).getAllByRole('listitem').filter((l) => within(l).queryByRole('button', { name: /外す$/ }) !== null).map((l) => squeeze(l.textContent))
    expect(picked).toEqual(pairs.map((p) => `${p}外す`))
  })

  it('会社を選び替えても、前に選んだ項目は検査会社つきで見えたまま残り、［外す］はその会社の項目だけを外す', async () => {
    const server = await open(serveSettings(twoCompanies()))
    await openEditor()
    await says(() => fieldLine('調べた値'), '尿たんぱく')
    const dialog = await editField('調べた値')
    choose(dialog, '検査会社', '架空第二検査所')
    expect(chosen(dialog, '検査会社')).toBe('架空第二検査所')
    press(dialog, /HbA1c.*架空検査センターを外す$/)
    await commit()
    save()
    await saved(3)
    expect(server.find('t-care').fields.find((f) => f.fieldKey === 'f_lab')!.labItems).toEqual([hbB])
  })

  it('別の管理者が検査の項目を直した後の 409：前の項目と今の項目の両方を、欄の名前と同じ行に出す', async () => {
    const server = await open(serveSettings(twoCompanies()))
    await openEditor()
    await says(() => fieldLine('調べた値'), '尿たんぱく')
    type(main(), '紙の題', '架空の直した題')
    server.versionElsewhere('t-care', (fields) => fields.map((f) => (f.fieldKey === 'f_lab' ? { ...f, labItems: [hbB] } : f)))
    save()
    const region = await screen.findByRole('region', { name: '先に変わった所' })
    const line = squeeze(within(region).getAllByRole('listitem')[0]!.textContent)
    expect(line).toMatch(/^変わった欄「調べた値」：.*「尿たんぱく」〔HBA1C〕架空第二検査所.*（前は.*「HbA1c（NGSP）」〔HBA1C〕架空検査センター/)
    expect(line.indexOf('HbA1c（NGSP）')).toBeGreaterThan(line.indexOf('（前は'))
  })
})

describe('先に変えられていた（409）', () => {
  it('触っていない様式の名前は、相手が変えた今の名前に合わせ、次の保存で前の名前に戻さない', async () => {
    const server = await open()
    await openEditor()
    type(main(), '紙の題', '架空の直した題')
    server.changeElsewhere('t-care', { name: '架空の別の人が付けた名前' })
    server.versionElsewhere('t-care', (f) => [...f, field('f_new', 'text', '別の人が足した欄')])
    save()
    await seen('様式の名前：「架空の別の人が付けた名前」')
    await pressAfterLooking(main, '第4版として保存する')
    await saved(4)
    expect(patches(server)).toEqual([])
    expect(server.find('t-care').name).toBe('架空の別の人が付けた名前')
  })

  it('相手の今の内容が自分の入力と同じ：もう一度保存しなくてよいと書き、押させない', async () => {
    const server = await open()
    await openEditor()
    type(main(), '紙の題', '架空の同じ題')
    server.versionElsewhere('t-care', (f) => f)
    Object.assign(server.find('t-care'), { title: '架空の同じ題' })
    save()
    await seen('今の内容（第3版）は、あなたの入力と同じです')
    expect(within(main()).getByRole<HTMLButtonElement>('button', { name: '第4版として保存する' }).disabled).toBe(true)
    expect(versions(server)).toHaveLength(1)
    unsaid('を保存しました')
  })

  it('［保存する］を続けて押した2回目は受けず、フォーカスを知らせへ戻す（様式・見直しの月数。続けて Enter を押しても、読まずに上書きしない）', async () => {
    const pressTwice = async (where: () => HTMLElement, name: string | RegExp, text: string) => {
      press(where(), name)
      await says(where, text)
      await focusKept()
      // マウスで押すと、ボタンがフォーカスを取ってから click が届く
      const again = within(where()).getByRole('button', { name: /保存する$/ })
      again.focus()
      fireEvent.click(again, { detail: 2 })
      await settle()
      expect(document.activeElement?.tagName).not.toBe('BUTTON')
      expect(squeeze(document.activeElement?.textContent)).toContain(squeeze(text))
    }
    const server = await open()
    const region = () => area('療養計画書の見直しの目安')
    await waitFor(() => box(region(), '療養計画書の見直しの目安'))
    Object.assign(server.review, { value: 6, source: 'stored', revision: 1 })
    type(region(), '療養計画書の見直しの目安', '4')
    type(region(), '変える理由', '架空の理由')
    await pressTwice(region, '保存する', '先に変えられていました')
    expect(callsTo(server, 'PUT', reviewPut)).toHaveLength(1)

    await openEditor()
    type(main(), '紙の題', '架空の直した題')
    server.versionElsewhere('t-care', (f) => [...f, field('f_new', 'text', '別の人が足した欄')])
    await pressTwice(main, '第3版として保存する', '先に変えられていました')
    expect(versions(server)).toHaveLength(1)
  })

  it('今の版を読めなかった後に［今の版を読み直す］：先に変わった所が出て、今の版の番号で保存できる', async () => {
    const server = await open()
    await openEditor()
    type(main(), '紙の題', '架空の直した題')
    server.versionElsewhere('t-care', (f) => [...f, field('f_new', 'text', '別の人が足した欄')])
    once(server, 'GET', listGet, () => problem(500, 'internal-error'))
    save()
    await seen('今の版を読み込めませんでした')
    expect(has(main(), /として保存する$/)).toBe(false)
    press(main(), '今の版を読み直す')
    await seen('別の人が足した欄')
    await pressAfterLooking(main, '第4版として保存する')
    await saved(4)
    expect(versions(server).at(-1)!.body.expectedVersion).toBe(3)
  })
})

describe('欄の表の操作', () => {
  it('［外す］を続けて押しても、上がってきた次の欄まで外さない。フォーカスは body に落ちない', async () => {
    await open()
    await openEditor()
    const before = fieldLines().length
    fireEvent.click(within(fieldLine('体重')).getByRole('button', { name: '外す' }), { detail: 1 })
    fireEvent.click(within(fieldLine('血圧')).getByRole('button', { name: '外す' }), { detail: 2 })
    expect(fieldLines()).toHaveLength(before - 1)
    expect(() => fieldLine('血圧')).not.toThrow()
    await focusKept()
  })

  it('［上へ］［下へ］の後も、動いた欄の同じボタンにフォーカスが残る。端に着いたら、逆向きのボタンへ移る', async () => {
    await open()
    await openEditor()
    const at = () => (document.activeElement as HTMLElement).closest('tr')!
    press(fieldLine('回'), '上へ')
    await waitFor(() => expect(document.activeElement?.textContent).toBe('上へ'))
    expect(at()).toBe(fieldLine('回'))
    press(fieldLine('回'), '上へ')
    await waitFor(() => expect(document.activeElement?.textContent).toBe('下へ'))
    expect(at()).toBe(fieldLine('回'))
    expect(order(['回', '患者の氏名・生年月日', '記入日']).slice(0, 3)).toEqual(['回', '患者の氏名・生年月日', '記入日'])
  })

  it('「初回・継続」を入れてから種類を紹介状に変えた：保存する前に止め、どうするかを書く', async () => {
    const server = await open(serveSettings([]))
    await openNew()
    await startField('plan_round', '回')
    await commit()
    choose(main(), '種類', '紹介状')
    save()
    await seen('「初回・継続」の欄は、療養計画書だけで使えます。この欄を外してください。')
    expect(server.templates).toEqual([])
    // 欄の表の下の文は画面の外のことがある。いつも見える知らせにも出し、そこへフォーカスを移す（UI-6-9）
    await waitFor(() => expect(focused()).toContain(squeeze('まだ保存していません。「初回・継続」の欄は')))
    // 種類を戻せば直ったので、「外してください」を残さない
    choose(main(), '種類', '療養計画書')
    unsaid('この欄を外してください')
  })

  it('検査会社を選ばずに［欄を足す］：検査会社の欄を誤りの形にして、そこへフォーカスを移す（UI-6-9）', async () => {
    await open()
    await openEditor()
    const dialog = await startField('value', '架空の検査')
    choose(dialog, '何を載せるか', '検査結果')
    press(dialog, '欄を足す')
    const company = within(await fieldDialog()).getByRole('combobox', { name: /^検査会社/ })
    expect(company.getAttribute('aria-invalid')).toBe('true')
    await says(await fieldDialog(), '検査会社を選んでから、検査の項目を選んでください。')
    await waitFor(() => expect(document.activeElement).toBe(company))
  })

  it('同じ言葉の選択肢を2つ入れると、窓で止める', async () => {
    await open()
    await openEditor()
    const dialog = await editField('主病')
    type(dialog, '選択肢', '糖尿病\n高血圧症\n糖尿病')
    press(dialog, 'この内容で直す')
    await says(await fieldDialog(), '「糖尿病」が2つあります')
  })
})

describe('書きかけを失わない（UI-3-8・HZ-110）', () => {
  it('様式・渡し方の名前・見直しの月数のどれかに書きかけがあれば、別の行き先とブラウザの再読み込み・閉じるの前に確かめる。なければ聞かない', async () => {
    const enter: Record<string, () => Promise<void>> = {
      様式: async () => {
        await openEditor()
        type(main(), '紙の題', '架空の直した題')
      },
      渡し方: async () => type(area('渡し方'), '渡し方の名前', '架空の方法'),
      見直しの月数: async () => type(area('療養計画書の見直しの目安'), '療養計画書の見直しの目安', '4'),
    }
    for (const [name, run] of Object.entries(enter)) {
      await open()
      await waitFor(() => box(area('療養計画書の見直しの目安'), '療養計画書の見直しの目安'))
      expect(asksBeforeUnload(), `${name}：始め`).toBe(false)
      await run()
      expect(asksBeforeUnload(), name).toBe(true)
      fireEvent.click(nav().getByRole('button', { name: '検査会社' }))
      await says(await screen.findByRole('dialog', { name: /.*/ }), '保存していない入力')
      cleanup()
    }
  })

  it('様式を直す画面を開いて戻っても、渡し方の書きかけが残る', async () => {
    await open()
    await says(() => area('渡し方'), '郵送')
    type(area('渡し方'), '渡し方の名前', '架空の方法')
    await openEditor()
    expect(screen.queryByRole('region', { name: '渡し方' })).toBeNull()
    press(main(), '設定に戻る')
    await settle()
    expect(box(area('渡し方'), '渡し方の名前').value).toBe('架空の方法')
    // 直していた様式の［直す］へ戻る
    expect(document.activeElement?.textContent).toBe('直す')
  })
})

describe('結果の知らせは、押した行が下にあっても見えるように、フォーカスを受ける（UI-6-9・UI-4-7）', () => {
  const methodRow = () => [...area('渡し方').querySelectorAll('tr')].find((r) => squeeze(r.textContent).startsWith('郵送'))!
  it.each([
    ['済んだ', null, '「郵送」を、使わないようにしました。'],
    ['応答が届かない', offline, '「郵送」を変えられたか、確かめられませんでした。'],
    ['断られた', () => problem(500, 'internal-error'), '「郵送」を変えられたか、確かめられませんでした。'],
    ['断られた（4xx）', () => problem(404, 'not-found'), '「郵送」は変えていません。'],
  ] as const)('渡し方の［使わない］：%s', async (_, reply, text) => {
    const server = await open()
    await says(() => area('渡し方'), '郵送')
    if (reply !== null) once(server, 'PATCH', methodPatch, reply)
    press(methodRow(), '使わない')
    await says(() => area('渡し方'), text)
    await waitFor(() => expect(focused()).toContain(squeeze(text)))
  })

  it('様式を「使わない」にした・「また使う」にした', async () => {
    await open()
    const row = () => [...main().querySelectorAll('tr')].find((r) => squeeze(r.textContent).startsWith(squeeze(careName)))!
    press(row(), '使わない様式にする')
    press(await screen.findByRole('dialog', { name: '使わない様式にする' }), '使わない様式にする')
    await seen(`「${careName}」を、使わない様式にしました。`)
    await waitFor(() => expect(focused()).toContain(squeeze('使わない様式にしました。')))
    await settle(1200)
    press(row(), 'また使う')
    await seen(`「${careName}」を、また使えるようにしました。`)
    await waitFor(() => expect(focused()).toContain(squeeze('また使えるようにしました。')))
  })
})

describe('渡し方', () => {
  it('［使わない］に変わった直後の、続けての押し（同じ場所の［また使う］に当たる）を受けない', async () => {
    const server = await open()
    await says(() => area('渡し方'), '郵送')
    const line = () => [...area('渡し方').querySelectorAll('tr')].find((r) => squeeze(r.textContent).startsWith('郵送'))!
    fireEvent.click(within(line()).getByRole('button', { name: '使わない' }), { detail: 1 })
    await waitFor(() => within(line()).getByRole('button', { name: 'また使う' }))
    await settle(150)
    fireEvent.click(within(line()).getByRole('button', { name: 'また使う' }), { detail: 2 })
    await settle()
    expect(callsTo(server, 'PATCH', methodPatch)).toHaveLength(1)
    expect(mainText()).toContain(squeeze('「郵送」を、使わないようにしました。'))
  })

  it('使わない渡し方と同じ名前（全角・半角の違いを含む）は足させず、［また使う］で戻せると書く', async () => {
    const server = await open()
    await says(() => area('渡し方'), '架空の訪問で手渡し')
    server.methods.push({ methodId: 'h-fax', code: 'm_0002', label: 'ＦＡＸ', active: false, displayOrder: 50 })
    cleanup()
    await open(server)
    await says(() => area('渡し方'), 'ＦＡＸ')
    for (const name of ['架空の訪問で手渡し', 'FAX']) {
      type(area('渡し方'), '渡し方の名前', name)
      press(area('渡し方'), '渡し方を足す')
      await says(() => area('渡し方'), '使わないものは［また使う］で戻せます')
    }
    expect(server.calls.filter((c) => c.method === 'POST' && c.path.includes('handover-methods'))).toEqual([])
  })
})
