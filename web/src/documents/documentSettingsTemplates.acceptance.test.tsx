// #550 の E2c（管理者の設定：文書の様式。リスクA。REQ-330・331 の11）の実装前の受入テスト。qa が書いた。設計は docs/specs/documents.md 5.2・6.1・7.2・20.12、確かめの表の DOC-V22。
// 実物のサーバーとブラウザを通した DOC-V22 と、見え方（1366×768 で切れない・隠れない）は、ここでは確かめていない（実装の PR の通し試験）。
// 防ぐ誤り：氏名のない紙（HZ-590）、別の検査の値が欄に入る様式（HZ-586）、直しただけで欄の符号が変わり前回の写しが別の欄に入る、使わない測定の項目を指したまま（HZ-190）、
// ほかの管理者の版を見ずに上書きする、結果が分からないのに「保存した」と読む、様式を二重に作る。仮に決めた点は documentSettingsKit.test.tsx の頭の注にある。
import { cleanup, fireEvent, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import { mulberry32 } from '../questionnaires/itemsKit.test'
import { asClerk, asDietitian, asDoctor, asNurse, callsTo, holder, nav, once, problem, reply, type Json } from '../questionnaires/testkit.test'
import {
  area, asAdmin, backToList, box, careFields, careName, chosen, choose, commit, createPost, editField, field, fieldDialog, fieldLine, fieldLines, focusKept, goTo, has, heading, identity, kindsOf, lab, labCheck, labItemsGet, ldlItem, letterName, listGet,
  main, mainText, offline, oldName, open, openEditor, openNew, options, order, pickedLab, pickLab, press, pressAfterLooking, processedOnly, readOnlyAdmin, retryName, save, saved, saveName, says, seen, sentFields, serveSettings, settle, showSettings, squeeze, startField,
  templateLine, templatePatch, templatesBody, tryPress, type, unsaid, usual, versionPost, writes, type DocServer, type FieldRow,
} from './documentSettingsKit.test'

const identityLabel = '患者の氏名・生年月日'
const versions = (server: DocServer) => callsTo(server, 'POST', versionPost)
const creates = (server: DocServer) => callsTo(server, 'POST', createPost)
const patches = (server: DocServer) => callsTo(server, 'PATCH', templatePatch)
const labels = (server: DocServer) => sentFields(versions(server).at(-1)).map((f) => f.label)
const sent = (server: DocServer, label: string): FieldRow => {
  const found = sentFields(writes(server).at(-1)).filter((f) => f.label === label)
  expect(found, `送った欄「${label}」`).toHaveLength(1)
  return found[0]!
}
/** 保存できたかを言い切っていない。 */
const undecided = () => {
  for (const text of ['を保存しました', '保存していません', '保存できませんでした', '保存されていません']) unsaid(text)
}
/** その読みを、ずっと失敗にする。 */
const failing = (server: DocServer, path: RegExp) => {
  const before = server.first
  server.first = (c) => (c.method === 'GET' && path.test(c.path) ? problem(500, 'internal-error') : before(c))
}
/** LDL の欄に誤って付いた項目（単位が同じ別の検査）と、別の検査会社の LDL。 */
const hdlItem = { sourceId: 'src-a', itemCode: 'HDL1' }
const ldlOther = { sourceId: 'src-b', itemCode: 'LDLX' }
const withLab = (...items: Parameters<typeof lab>[3][]) => usual().map((t) => (t.templateId === 't-care' ? { ...t, fields: [identity(), lab('f_lab', '調べた値', 'mg/dL', ...items)] } : t))

describe('一覧（20.12）', () => {
  it('名前・種類・今の版と日付（日本の日付）・使っているかを並べ、使わないものには［また使う］を出す', async () => {
    await open()
    await says(await templateLine(careName), '第2版')
    const [care, letter, old] = [squeeze((await templateLine(careName)).textContent), squeeze((await templateLine(letterName)).textContent), squeeze((await templateLine(oldName)).textContent)]
    for (const part of ['療養計画書', '2026/12/09', '使っている']) expect(care).toContain(part) // 作った時刻は UTC では 12/08
    for (const part of ['紹介状', '第1版', '2026/12/01', '使っている']) expect(letter).toContain(part)
    for (const part of ['療養計画書', '第1版', '使わない']) expect(old).toContain(part)
    expect(has(await templateLine(careName), '直す')).toBe(true)
    expect(has(await templateLine(careName), '使わない様式にする')).toBe(true)
    expect(has(await templateLine(careName), 'また使う')).toBe(false)
    expect(has(await templateLine(oldName), 'また使う')).toBe(true)
    expect(has(await templateLine(oldName), '使わない様式にする')).toBe(false)
  })

  it('0件：様式がないことと、医師が文書を書けないことを書く', async () => {
    await open(serveSettings([]))
    await seen('文書の様式がありません。作るまで、医師は文書を書けません。')
    expect(has(area('文書の様式'), '新しい様式を作る')).toBe(true)
  })

  it('読めない（500・応答なし）：「様式がない」と書かず、［読み直す］で読める', async () => {
    for (const fail of [() => problem(500, 'internal-error'), offline]) {
      const server = serveSettings()
      once(server, 'GET', listGet, fail)
      await open(server)
      await seen('読み込めませんでした')
      unsaid('文書の様式がありません')
      press(area('文書の様式'), /^(読み直す|もう一度読み込む)$/)
      await templateLine(careName)
      cleanup()
    }
  })
})

describe('認可：管理者だけ（設定の権限）', () => {
  it.each([['医師', asDoctor], ['看護師', asNurse], ['医事職員', asClerk], ['管理栄養士', asDietitian]])('%sには「文書の設定」を出さない（この試験だけは実装の前から通る）', async (_, who) => {
    serveSettings()
    showSettings(who)
    await settle()
    expect(nav().queryByRole('button', { name: heading })).toBeNull()
  })

  it('読むだけの権限（settings.read だけ）：一覧は読めるが、変える操作を1つも出さない', async () => {
    const server = await open(serveSettings(), readOnlyAdmin)
    await templateLine(careName)
    for (const name of ['新しい様式を作る', '使わない様式にする', 'また使う', saveName]) expect(has(main(), name), String(name)).toBe(false)
    expect(writes(server)).toEqual([])
  })

  it('読みが 403：権限がないことを書き、「様式がない」と書かず、セッションを問い直す', async () => {
    const onForbidden = vi.fn()
    const server = serveSettings()
    const before = server.first
    server.first = (c) => (listGet.test(c.path) ? problem(403, 'forbidden') : before(c))
    await open(server, asAdmin, { onForbidden })
    await seen('権限')
    unsaid('文書の様式がありません')
    await waitFor(() => expect(onForbidden).toHaveBeenCalled())
  })

  it('保存が 403：入力を残し、「保存しました」と書かず、セッションを問い直す。401 はログインに戻す', async () => {
    const asked = { onForbidden: vi.fn(), onUnauthorized: vi.fn() }
    const server = await open(serveSettings(), asAdmin, asked)
    await openEditor()
    type(main(), '紙の題', '架空の直した題')
    once(server, 'POST', versionPost, () => problem(403, 'forbidden'))
    save()
    await seen('権限')
    await waitFor(() => expect(asked.onForbidden).toHaveBeenCalled())
    expect(box(main(), '紙の題').value).toBe('架空の直した題')
    unsaid('を保存しました')
    expect(server.find('t-care').versionNumber).toBe(2)
    once(server, 'POST', versionPost, () => problem(401, 'unauthorized'))
    await pressAfterLooking(main, saveName)
    await waitFor(() => expect(asked.onUnauthorized).toHaveBeenCalled())
  })
})

describe('新しく作る（DOC-V22 の「様式を新しく作れ」。様式0件から。画面の試験の分だけ）', () => {
  it('種類は選んだ状態にせず、氏名・生年月日の欄だけの表から始まる。目標値・例文・既定の数を出さない（12節）', async () => {
    await open(serveSettings([]))
    press(area('文書の様式'), '新しい様式を作る')
    await screen.findByRole('heading', { name: /^新しい様式を作る/, level: 1 })
    expect(chosen(main(), '種類')).toBeNull()
    expect(options(main(), '種類').sort()).toEqual(['その他', '療養計画書', '紹介状'].sort())
    choose(main(), '種類', '療養計画書')
    await waitFor(() => expect(fieldLines()).toHaveLength(1))
    expect(squeeze(fieldLine(identityLabel).textContent)).toContain('外せません（すべての紙に載せます）')
    for (const name of ['様式の名前', '紙の題']) {
      expect(box(main(), name).value, name).toBe('')
      expect(box(main(), name).placeholder, name).not.toMatch(/例|[0-9０-９]/)
    }
    expect(within(main()).getByRole('button', { name: saveName }).textContent).toBe('第1版として保存する')
    expect(mainText()).not.toMatch(/HbA1c|未満|[0-9.]+%|例：/)
  })

  it('種類・名前・題・欄を入れて［第1版として保存する］：その中身の様式が1つでき、一覧に「第1版」「使っている」で並ぶ', async () => {
    const server = await open(serveSettings([]))
    await openNew('療養計画書', '架空の新しい様式', '架空の新しい紙')
    await startField('text', '目指すこと')
    choose(await fieldDialog(), '役割', '達成の目標')
    fireEvent.click(within(await fieldDialog()).getByRole('checkbox', { name: /^必須/ }))
    await commit()
    await startField('entry_date', '書いた日')
    await commit()
    expect(order([identityLabel, '目指すこと', '書いた日'])).toEqual([identityLabel, '目指すこと', '書いた日'])
    save()
    await saved(1)
    expect(creates(server)).toHaveLength(1)
    expect(creates(server)[0]!.body).toMatchObject({ kind: 'care_plan', name: '架空の新しい様式', title: '架空の新しい紙' })
    expect(server.templates).toHaveLength(1)
    const [first, goal, day] = server.templates[0]!.fields
    expect(first).toMatchObject({ kind: 'patient_identity' })
    expect(goal).toMatchObject({ kind: 'text', label: '目指すこと', role: 'goal', required: true })
    expect(day).toMatchObject({ kind: 'entry_date', label: '書いた日', required: false })
    await focusKept()
    await backToList()
    for (const part of ['療養計画書', '第1版', '使っている']) await says(await templateLine('架空の新しい様式'), part)
  })

  it.each([
    ['種類', null, '架空の様式', '架空の紙'], ['様式の名前', '紹介状', '', '架空の紙'], ['様式の名前（空白だけ）', '紹介状', '　', '架空の紙'], ['様式の名前（61字）', '紹介状', 'あ'.repeat(61), '架空の紙'], ['紙の題', '紹介状', '架空の様式', ''],
  ])('%sが正しくない：様式を作らず、「保存しました」と書かず、入力を残す', async (_, kind, name, title) => {
    const server = await open(serveSettings([]))
    press(area('文書の様式'), '新しい様式を作る')
    await screen.findByRole('heading', { name: /^新しい様式を作る/, level: 1 })
    if (kind !== null) choose(main(), '種類', kind)
    type(main(), '様式の名前', name)
    type(main(), '紙の題', title)
    await tryPress(main(), saveName)
    expect(server.templates).toEqual([])
    unsaid('を保存しました')
    expect(box(main(), '紙の題').value).toBe(title)
  })

  it('同じ種類に、使っている同じ名前がある（409 template-name-taken）：理由を書き、入力を残す。名前を直せば、新しい requestId で作れる', async () => {
    const server = await open()
    await openNew('療養計画書', careName, '架空の別の紙')
    await tryPress(main(), saveName)
    await seen('同じ名前')
    expect(server.templates).toHaveLength(3)
    unsaid('を保存しました')
    expect(box(main(), '様式の名前').value).toBe(careName)
    const before = creates(server).map((c) => c.body.requestId)
    type(main(), '様式の名前', '架空の別の様式')
    await pressAfterLooking(main, saveName)
    await saved(1)
    expect(server.templates).toHaveLength(4)
    expect(before).not.toContain(creates(server).at(-1)!.body.requestId)
  })

  it('［第1版として保存する］の2度押し（応答の前・返った 150ms 後）でも、様式は1つ', async () => {
    const server = await open(serveSettings([]))
    await openNew()
    const button = within(main()).getByRole('button', { name: saveName })
    fireEvent.click(button)
    fireEvent.click(button)
    await saved(1)
    await settle(150)
    for (const b of within(main()).queryAllByRole<HTMLButtonElement>('button', { name: saveName })) if (!b.disabled) fireEvent.click(b, { detail: 2 })
    await settle()
    expect(server.templates).toHaveLength(1)
    expect(server.templates[0]!.versionNumber).toBe(1)
  })

  it.each([['サーバーでは済んでいた', true], ['届いていなかった', false]])('応答が届かない（%s）：言い切らず、［もう一度…］は同じ requestId・同じ中身で送る。様式は1つ', async (_, arrived) => {
    const server = await open(serveSettings([]))
    await openNew()
    once(server, 'POST', createPost, arrived ? processedOnly(server) : offline)
    save()
    await within(main()).findByRole('button', { name: retryName })
    undecided()
    await focusKept()
    await pressAfterLooking(main, retryName)
    await saved(1)
    expect(creates(server)).toHaveLength(2)
    expect(creates(server)[1]!.body).toEqual(creates(server)[0]!.body)
    expect(server.templates).toHaveLength(1)
  })

  // サーバーは、同じ requestId で様式の名前だけが違う送り直しを 409 request-id-reused で断る（作ったままの様式のとき。documents.md 29節の2）。画面が名前を変えて同じ requestId を使うと、直した名前では保存できない
  it('応答が届かない後に名前を直せる作りなら、直した名前を新しい requestId で送る（黙って前の名前で完了にしない）。直せない作りなら、同じ中身のまま送る', async () => {
    const server = await open(serveSettings([]))
    await openNew()
    once(server, 'POST', createPost, processedOnly(server))
    save()
    await within(main()).findByRole('button', { name: retryName })
    const name = within(main()).queryByRole<HTMLInputElement>('textbox', { name: /^様式の名前/ })
    const writable = name !== null && !name.disabled && !name.readOnly
    if (writable) type(main(), '様式の名前', '架空の直した名前')
    await settle(1200)
    await tryPress(main(), retryName)
    if (creates(server).length < 2) await tryPress(main(), saveName)
    expect(creates(server)).toHaveLength(2)
    const [a, b] = creates(server).map((c) => c.body)
    expect(b!.name).toBe(writable ? '架空の直した名前' : a!.name)
    expect(b!.requestId === a!.requestId).toBe(!writable)
  })
})

describe('DOC-V22・HZ-590：氏名・生年月日の欄を外せない（画面の試験の分だけ。サーバーが断ることは Issue550TemplateTests）', () => {
  it.each([['直す画面', false], ['作る画面', true]])('%s：その行だけ［外す］がなく理由を出し、並べ替えはできる。ほかの行は外せる', async (_, making) => {
    const server = await open()
    if (making) {
      await openNew()
      await startField('text', '記入日')
      choose(await fieldDialog(), '役割', 'その他')
      await commit()
    } else await openEditor()
    const line = fieldLine(identityLabel)
    expect(has(line, '外す')).toBe(false)
    expect(squeeze(line.textContent)).toContain('外せません（すべての紙に載せます）')
    expect(has(fieldLine('記入日'), '外す')).toBe(true)
    press(fieldLine(identityLabel), '下へ')
    expect(order([identityLabel, '記入日']).slice(0, 2)).toEqual(['記入日', identityLabel])
    save()
    await saved(making ? 1 : 3)
    expect(kindsOf(writes(server).at(-1)).filter((k) => k === 'patient_identity')).toHaveLength(1)
  })

  it('［欄を足す］の種類に、氏名・生年月日を出さない（1つの紙に2つにしない）。紹介状には「初回・継続」も出さない', async () => {
    await open()
    await openEditor(letterName)
    press(main(), '欄を足す')
    const kinds = options(await fieldDialog(), '種類')
    expect(kinds.length).toBeGreaterThan(5)
    expect(kinds.filter((k) => k.includes('生年月日'))).toEqual([])
    expect(kinds.filter((k) => k.includes('初回'))).toEqual([])
    expect(chosen(await fieldDialog(), '種類')).toBeNull()
  })
})

describe('様式を直す：直した所だけが変わる（版の追加。5.2・6.1）', () => {
  it('題だけを直す：触っていない欄を1つも変えずに送る。確かめの窓を置かず、前の文書が変わらないことを書く', async () => {
    const server = await open()
    await openEditor()
    expect(squeeze(main().textContent)).toContain('書いている途中の文書と確定した文書は、第2版のまま変わりません。')
    expect(within(main()).queryByRole('combobox', { name: /^種類/ })).toBeNull()
    expect(within(main()).queryByRole('radiogroup', { name: /^種類/ })).toBeNull()
    type(main(), '紙の題', '架空の直した題')
    expect(within(main()).getByRole('button', { name: saveName }).textContent).toBe('第3版として保存する')
    save()
    expect(screen.queryByRole('dialog')).toBeNull()
    await saved(3)
    expect(versions(server)).toHaveLength(1)
    expect(versions(server)[0]!.path).toBe('/api/document-templates/t-care/versions')
    expect(versions(server)[0]!.body).toMatchObject({ expectedVersion: 2, title: '架空の直した題' })
    expect(sentFields(versions(server)[0])).toEqual(careFields())
    expect(patches(server)).toEqual([])
    await backToList()
    await says(await templateLine(careName), '第3版')
  })

  it('並べ替える・外す・欄の名前を直す：残る欄の fieldKey が変わらない（変わると、前回からの写しが別の欄に入る・入らない）', async () => {
    const server = await open()
    await openEditor()
    press(fieldLine('署名'), '上へ')
    press(fieldLine('回'), '外す')
    await waitFor(() => expect(mainText()).not.toContain('初回・継続'))
    type(await editField('達成の目標'), '欄の名前', '目指すこと')
    await commit()
    save()
    await saved(3)
    const was = careFields()
    const key = (label: string) => was.find((f) => f.label === label)!.fieldKey
    expect(sentFields(versions(server)[0]).map((f) => f.fieldKey)).toEqual(['patient', 'f_entry', 'f_main', 'f_goal', 'f_weight', 'f_bp', 'f_ldl', 'f_sign', 'f_bmi', 'f_doctor'])
    expect(sent(server, '目指すこと')).toEqual({ ...was.find((f) => f.label === '達成の目標')!, label: '目指すこと' })
    expect(sent(server, '署名').fieldKey).toBe(key('署名'))
  })

  it('外した欄と同じ名前の欄を足す・同じ名前の欄を2つ足す：符号は、残る欄とも足した欄どうしとも重ならない', async () => {
    const server = await open()
    await openEditor()
    for (let i = 0; i < 2; i++) {
      await startField('text', '足した欄')
      choose(await fieldDialog(), '役割', 'その他')
      await commit()
    }
    save()
    await saved(3)
    const keys = sentFields(versions(server)[0]).map((f) => f.fieldKey)
    expect(new Set(keys).size).toBe(careFields().length + 2)
  })

  it('選択肢を並べ替え・言葉を変える：同じ言葉は同じ choiceKey、変えた言葉は新しい choiceKey（前回の写しが、違う意味の選択肢に入らない）', async () => {
    const server = await open()
    await openEditor()
    const dialog = await editField('主病')
    expect(box(dialog, '選択肢').value).toBe('糖尿病\n高血圧症\n脂質異常症')
    type(dialog, '選択肢', '脂質異常症\n\n糖尿病\n架空の別の病\n')
    await commit()
    save()
    await saved(3)
    const [dl, dm, other] = sent(server, '主病').choices
    expect([dl, dm]).toEqual([{ choiceKey: 'k_dl', label: '脂質異常症' }, { choiceKey: 'k_dm', label: '糖尿病' }])
    expect(other!.label).toBe('架空の別の病')
    expect(['k_dm', 'k_ht', 'k_dl']).not.toContain(other!.choiceKey)
    expect(sent(server, '主病').choices).toHaveLength(3)
  })

  it.each([['1つもない', ''], ['31個', Array.from({ length: 31 }, (_, i) => `架空${i + 1}`).join('\n')], ['61字の言葉', 'あ'.repeat(61)]])('選択肢が正しくない（%s）：窓で止まり、様式に入らない', async (_, text) => {
    const server = await open()
    await openEditor()
    const dialog = await editField('主病')
    type(dialog, '選択肢', text)
    await tryPress(dialog, /^(この)?(内容で)?直す$/)
    expect(await fieldDialog()).toBeTruthy()
    press(await fieldDialog(), 'やめる')
    type(main(), '紙の題', '架空の直した題')
    save()
    await saved(3)
    expect(sent(server, '主病')).toEqual(careFields().find((f) => f.label === '主病'))
  })

  it('様式の名前だけを直す：版を増やさない。「第N版を保存しました」と書かない', async () => {
    const server = await open()
    await openEditor()
    type(main(), '様式の名前', '架空の直した様式')
    save()
    await waitFor(() => expect(server.find('t-care').name).toBe('架空の直した様式'))
    await settle()
    expect(versions(server)).toEqual([])
    expect(patches(server).map((c) => c.body.expectedRevision)).toEqual([3])
    unsaid('第3版を保存しました')
    await backToList()
    await says(await templateLine('架空の直した様式'), '第2版')
  })

  it('名前と欄の両方を直し、名前が断られた（409 template-name-taken）：版も送らず、入力を残す', async () => {
    const server = await open()
    await openEditor()
    Object.assign(server.find('t-old'), { active: true })
    type(main(), '様式の名前', oldName)
    type(main(), '紙の題', '架空の直した題')
    await tryPress(main(), saveName)
    await seen('同じ名前')
    expect(versions(server)).toEqual([])
    expect([box(main(), '様式の名前').value, box(main(), '紙の題').value]).toEqual([oldName, '架空の直した題'])
    unsaid('を保存しました')
  })

  it('名前と欄の両方を直し、名前は変わって版の保存が断られた：「保存しました」と書かない。もう一度の保存で版だけが1つ増える', async () => {
    const server = await open()
    await openEditor()
    type(main(), '様式の名前', '架空の直した様式')
    type(main(), '紙の題', '架空の直した題')
    once(server, 'POST', versionPost, () => problem(503, 'unavailable'))
    save()
    await waitFor(() => expect(versions(server)).toHaveLength(1))
    await settle()
    unsaid('第3版を保存しました')
    expect(server.find('t-care').versionNumber).toBe(2)
    await pressAfterLooking(main, has(main(), retryName) ? retryName : saveName)
    await saved(3)
    expect(server.find('t-care')).toMatchObject({ name: '架空の直した様式', title: '架空の直した題', versionNumber: 3 })
  })
})

describe('DOC-V22・HZ-586：検査の欄は、どの検査会社のどの項目かを欄の名前と並べる', () => {
  it('表の同じ行に、欄の名前・検査の項目の名前・〔符号〕・単位・検査会社が並ぶ', async () => {
    await open()
    await openEditor()
    await says(await waitFor(() => fieldLine('LDL')), '〔LDL1〕')
    for (const part of ['LDL', 'LDLコレステロール', '〔LDL1〕', 'mg/dL', '架空検査センター']) expect(squeeze(fieldLine('LDL').textContent)).toContain(squeeze(part))
    expect(squeeze(fieldLine('体重').textContent)).toContain('予診の「体重」')
    expect(squeeze(fieldLine('血圧').textContent)).toContain('mmHg')
    expect(mainText()).not.toContain('mm[Hg]')
  })

  it('足す：検査会社を選ぶまで項目を、項目を選ぶまで単位を出さない。同じ符号でも会社ごとに違う項目として出し、選んだ会社の符号を送る', async () => {
    const server = await open()
    await openEditor()
    await startField('value', '調べた値')
    choose(await fieldDialog(), '何を載せるか', '検査結果')
    await says(await fieldDialog(), '欄の名前と検査の項目が合っているか確かめてください。')
    expect(labCheck(await fieldDialog(), '〔HBA1C〕')).toBeNull()
    choose(await fieldDialog(), '検査会社', '架空第二検査所')
    await waitFor(async () => expect(labCheck(await fieldDialog(), '尿たんぱく', '〔HBA1C〕', 'mg/dL')).not.toBeNull())
    expect(squeeze((await fieldDialog()).textContent)).not.toContain('HbA1c')
    for (const role of ['textbox', 'combobox'] as const) expect(within(await fieldDialog()).queryByRole(role, { name: /^単位/ })).toBeNull()
    pickLab(await fieldDialog(), '尿たんぱく')
    await commit()
    for (const part of ['尿たんぱく', '〔HBA1C〕', 'mg/dL', '架空第二検査所']) expect(squeeze(fieldLine('調べた値').textContent)).toContain(squeeze(part))
    save()
    await saved(3)
    expect(sent(server, '調べた値')).toMatchObject({ valueOrigin: 'lab', unitText: 'mg/dL', measurementItemId: null, labItems: [{ sourceId: 'src-b', itemCode: 'HBA1C' }] })
  })

  it('項目を1つも選ばない：窓で止まり、欄が増えない', async () => {
    await open()
    await openEditor()
    await startField('value', '調べた値')
    choose(await fieldDialog(), '何を載せるか', '検査結果')
    choose(await fieldDialog(), '検査会社', '架空検査センター')
    await waitFor(async () => expect(labCheck(await fieldDialog(), '〔LDL1〕')).not.toBeNull())
    await tryPress(await fieldDialog(), /^(この)?(欄を)?足す$/)
    press(await fieldDialog(), 'やめる')
    expect(fieldLines()).toHaveLength(careFields().length)
  })

  it('単位の違う項目は一緒に選べない。届いた単位が2通りの項目は、どちらの単位かを決めて送る', async () => {
    const server = await open()
    await openEditor()
    await startField('value', '調べた値')
    choose(await fieldDialog(), '何を載せるか', '検査結果')
    choose(await fieldDialog(), '検査会社', '架空検査センター')
    await waitFor(async () => expect(labCheck(await fieldDialog(), '〔HBA1C〕', '%')).not.toBeNull())
    pickLab(await fieldDialog(), '〔HBA1C〕', '%')
    if (within(await fieldDialog()).queryByRole('combobox', { name: /^単位/ }) !== null || within(await fieldDialog()).queryByRole('radiogroup', { name: /^単位/ }) !== null) choose(await fieldDialog(), '単位', '%')
    const other = labCheck(await fieldDialog(), '〔LDL1〕')
    expect(other === null || other.disabled, '単位の違う LDL を選べる').toBe(true)
    await commit()
    save()
    await saved(3)
    expect(sent(server, '調べた値')).toMatchObject({ unitText: '%', labItems: [{ sourceId: 'src-a', itemCode: 'HBA1C' }] })
  })

  it('単位が同じ項目は2つ選べて、21個目は入らない（20まで）', async () => {
    const server = serveSettings()
    server.lab.sources[0]!.items.push(...Array.from({ length: 21 }, (_, i) => ({ itemCode: `ZZ${String(i + 1).padStart(2, '0')}`, names: [`架空の項目${String(i + 1).padStart(2, '0')}`], units: ['mg/dL'] })))
    await open(server)
    await openEditor()
    await startField('value', '調べた値')
    choose(await fieldDialog(), '何を載せるか', '検査結果')
    choose(await fieldDialog(), '検査会社', '架空検査センター')
    await waitFor(async () => expect(labCheck(await fieldDialog(), '〔ZZ01〕')).not.toBeNull())
    for (let i = 1; i <= 20; i++) pickLab(await fieldDialog(), `〔ZZ${String(i).padStart(2, '0')}〕`)
    const last = labCheck(await fieldDialog(), '〔ZZ21〕')!
    if (!last.disabled) fireEvent.click(last)
    await tryPress(await fieldDialog(), /^(この)?(欄を)?足す$/)
    // 21個目を選べる作りなら、窓で止まる。外せば20個で足せる
    if (screen.queryByRole('dialog') !== null) {
      fireEvent.click(labCheck(await fieldDialog(), '〔ZZ21〕')!)
      await commit()
    }
    save()
    await saved(3)
    expect(sent(server, '調べた値').labItems).toHaveLength(20)
  })

  it('検査の項目の一覧を読めない：「項目がない」と書かず、ほかの所を直して保存しても、検査の欄の中身を落とさない', async () => {
    const server = serveSettings()
    failing(server, labItemsGet)
    await open(server)
    await openEditor()
    expect(squeeze(fieldLine('LDL').textContent)).toContain('LDL1')
    type(main(), '紙の題', '架空の直した題')
    save()
    await saved(3)
    expect(sentFields(versions(server)[0])).toEqual(careFields())
  })

  it('様式が指す項目が一覧にない：空に見せず符号を出し、そのまま送る', async () => {
    const gone = { sourceId: 'src-a', itemCode: 'GONE1' }
    const server = await open(serveSettings(withLab(gone, ldlItem)))
    await openEditor()
    await says(await waitFor(() => fieldLine('調べた値')), 'GONE1')
    type(main(), '紙の題', '架空の直した題')
    save()
    await saved(3)
    expect(sent(server, '調べた値').labItems).toEqual([gone, ldlItem])
  })

  // 単位が同じ項目の取り違えはサーバーでも止まらない。前の項目が見えないまま残ると、欄が LDL と HDL の両方を受ける
  it.each([
    ['同じ検査会社の項目', '架空検査センター', '〔LDL1〕', ldlItem], ['別の検査会社の項目', '架空第二検査所', '〔LDLX〕', ldlOther],
  ])('誤った項目（HDL）が付いた欄を［直す］：今の項目が検査会社とともに選ばれた状態で見える。%sに選び直して保存すると、その項目だけが残り、fieldKey は変わらない', async (_, source, code, item) => {
    const server = await open(serveSettings(withLab(hdlItem)))
    await openEditor()
    await editField('調べた値')
    await waitFor(async () => expect(pickedLab(await fieldDialog(), 'HDLコレステロール', '〔HDL1〕', '架空検査センター'), '今の項目（HDL）が選ばれて見える').not.toBeNull())
    expect(pickedLab(await fieldDialog(), 'LDLコレステロール', '〔LDL1〕', '架空検査センター'), '付いていない LDL は選ばれていない').toBeNull()
    if (chosen(await fieldDialog(), '検査会社') !== source) choose(await fieldDialog(), '検査会社', source)
    await waitFor(async () => expect(labCheck(await fieldDialog(), 'LDLコレステロール', code)).not.toBeNull())
    // 会社を選び替えても前の項目が残る作りなら、窓の中で見えて外せる。見えないなら、残っていない（送った中身で確かめる）
    pickedLab(await fieldDialog(), 'HDLコレステロール', '〔HDL1〕', '架空検査センター')?.()
    await waitFor(async () => expect(labCheck(await fieldDialog(), 'LDLコレステロール', code)?.disabled).toBe(false))
    pickLab(await fieldDialog(), 'LDLコレステロール', code)
    await commit()
    const line = squeeze(fieldLine('調べた値').textContent)
    for (const part of ['LDLコレステロール', code, 'mg/dL', source]) expect(line).toContain(squeeze(part))
    expect(line).not.toContain('HDL')
    save()
    await saved(3)
    expect(sent(server, '調べた値')).toEqual(lab('f_lab', '調べた値', 'mg/dL', item))
  })

  it.each([
    ['同じ検査会社', '架空検査センター', '〔LDL1〕', ldlItem], ['別々の検査会社', '架空第二検査所', '〔LDLX〕', ldlOther],
  ])('項目が2つある欄（%s）：表の同じ行に2つとも、名前・〔符号〕・検査会社が出る。［直す］でも2つとも選ばれた状態で見え、誤った方だけを外せる', async (_, source, code, item) => {
    const server = await open(serveSettings(withLab(hdlItem, item)))
    await openEditor()
    await says(await waitFor(() => fieldLine('調べた値')), '〔HDL1〕')
    for (const part of ['HDLコレステロール', '〔HDL1〕', '架空検査センター', 'LDLコレステロール', code, source]) expect(squeeze(fieldLine('調べた値').textContent)).toContain(squeeze(part))
    await editField('調べた値')
    await waitFor(async () => expect(pickedLab(await fieldDialog(), 'HDLコレステロール', '〔HDL1〕', '架空検査センター'), 'HDL が選ばれて見える').not.toBeNull())
    expect(pickedLab(await fieldDialog(), 'LDLコレステロール', code, source), 'LDL が選ばれて見える').not.toBeNull()
    pickedLab(await fieldDialog(), 'HDLコレステロール', '〔HDL1〕', '架空検査センター')!()
    await commit()
    expect(squeeze(fieldLine('調べた値').textContent)).not.toContain('HDL')
    save()
    await saved(3)
    expect(sent(server, '調べた値')).toEqual(lab('f_lab', '調べた値', 'mg/dL', item))
  })

  it.each([
    ['同じ検査会社の項目', '架空検査センター', '〔LDL1〕', ldlItem], ['別の検査会社の項目', '架空第二検査所', '〔LDLX〕', ldlOther],
  ])('別の管理者が、欄の名前を変えずに検査の項目だけを直した（HDL から%sへ）後の 409：今の版のその欄の項目の名前・〔符号〕・検査会社が見え、自動では送り直さない', async (_, source, code, item) => {
    const server = await open(serveSettings(withLab(hdlItem)))
    await openEditor()
    await says(await waitFor(() => fieldLine('調べた値')), '〔HDL1〕')
    unsaid(code)
    type(main(), '紙の題', '架空の直した題')
    server.versionElsewhere('t-care', (fields) => fields.map((f) => (f.fieldKey === 'f_lab' ? { ...f, labItems: [item] } : f)))
    save()
    // 画面のどこかでなく、その欄の名前と同じ行（表・箇条書き・文のどれでもよい）に出る。どの欄の対応が違うかが分かるように
    const sameLine = () => [...main().querySelectorAll('tr, li, p, dl, [role="row"], [role="listitem"]')].map((l) => squeeze(l.textContent)).filter((t) => ['調べた値', 'LDLコレステロール', code, source].every((part) => t.includes(squeeze(part))))
    await waitFor(() => expect(sameLine(), '今の版の、その欄の検査の項目').not.toEqual([]))
    await settle(150)
    unsaid('を保存しました')
    expect(box(main(), '紙の題').value).toBe('架空の直した題')
    expect(versions(server)).toHaveLength(1)
    expect(server.find('t-care').fields.find((f) => f.fieldKey === 'f_lab')!.labItems).toEqual([item])
  })
})

describe('値の欄：予診の項目・手で入れる・血圧（HZ-190）', () => {
  it('予診の項目：使っている項目だけを選べ、単位は台帳のものを送る。使わない項目を指したままの欄は、そうと分かる', async () => {
    const rows = usual()
    rows[0]!.fields.push(field('f_neck', 'value', '首', { unitText: 'cm', valueOrigin: 'preinterview', measurementItemId: 'm-neck' }))
    const server = await open(serveSettings(rows))
    await openEditor()
    await says(await waitFor(() => fieldLine('首')), '首の太さ')
    expect(squeeze(fieldLine('首').textContent)).toContain('使わない')
    expect(squeeze(fieldLine('体重').textContent)).not.toContain('使わない')
    await startField('value', 'おなか')
    choose(await fieldDialog(), '何を載せるか', '予診の項目')
    const names = options(await fieldDialog(), '予診の項目').join('、')
    for (const name of ['身長', '体重', '腹囲']) expect(names).toContain(name)
    expect(names).not.toContain('首の太さ')
    choose(await fieldDialog(), '予診の項目', '腹囲')
    await commit()
    save()
    await saved(3)
    expect(sent(server, 'おなか')).toMatchObject({ valueOrigin: 'preinterview', measurementItemId: 'm-waist', unitText: 'cm', labItems: [] })
    expect(sent(server, '首')).toMatchObject({ measurementItemId: 'm-neck' })
  })

  it('手で入れる値は入れた単位を、血圧は mmHg を送る。値の種類を選び直しても、前に選んだ検査の項目を残さない', async () => {
    const server = await open()
    await openEditor()
    await startField('value', '手の値')
    choose(await fieldDialog(), '何を載せるか', '検査結果')
    choose(await fieldDialog(), '検査会社', '架空検査センター')
    await waitFor(async () => expect(labCheck(await fieldDialog(), '〔LDL1〕')).not.toBeNull())
    pickLab(await fieldDialog(), '〔LDL1〕')
    choose(await fieldDialog(), '何を載せるか', '医師が手で入れる')
    type(await fieldDialog(), '単位', 'U/L')
    await commit()
    await startField('blood_pressure', '家の血圧')
    choose(await fieldDialog(), '何を載せるか', '予診')
    await commit()
    save()
    await saved(3)
    expect(sent(server, '手の値')).toMatchObject({ valueOrigin: 'manual', unitText: 'U/L', measurementItemId: null, labItems: [] })
    expect(sent(server, '家の血圧')).toMatchObject({ kind: 'blood_pressure', valueOrigin: 'preinterview', unitText: 'mm[Hg]' })
  })
})

describe('使わない様式にする・また使う（DOC-V22 の「使わない様式にでき」）', () => {
  const askOff = async () => {
    press(await templateLine(careName), '使わない様式にする')
    return screen.findByRole('dialog')
  }

  it('何が起きるかの短い確かめを出し、やめれば送らない。進めば active だけを送り、［また使う］で戻せる', async () => {
    const server = await open()
    await says(await askOff(), '新しい文書に選べなくなります。書いている途中の文書と確定した文書は変わりません。')
    expect(squeeze(screen.getByRole('dialog').textContent)).toContain(careName)
    press(screen.getByRole('dialog'), 'やめる')
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
    expect(writes(server)).toEqual([])
    const button = within(await askOff()).getByRole('button', { name: /使わない様式にする$/ })
    fireEvent.click(button)
    fireEvent.click(button)
    await waitFor(async () => expect(has(await templateLine(careName), 'また使う')).toBe(true))
    expect(patches(server).map((c) => [c.path, c.body])).toEqual([['/api/document-templates/t-care', { expectedRevision: 3, active: false }]])
    expect(server.find('t-care')).toMatchObject({ versionNumber: 2, active: false })
    await focusKept()
    press(await templateLine(careName), 'また使う')
    await waitFor(async () => expect(has(await templateLine(careName), '使わない様式にする')).toBe(true))
    expect(patches(server).at(-1)!.body).toEqual({ expectedRevision: 4, active: true })
    await focusKept()
  })

  it('［また使う］が、使っている同じ名前で断られた（409 template-name-taken）：理由を書き、使わないまま', async () => {
    const server = await open()
    await templateLine(oldName)
    Object.assign(server.find('t-care'), { name: oldName })
    press(await templateLine(oldName), 'また使う')
    await seen('同じ名前')
    expect(server.find('t-old').active).toBe(false)
    expect(patches(server)).toHaveLength(1)
  })

  it('別の管理者が先に変えていた（409 version-conflict）：自動で送り直さず、先に変わったことと今の内容を出す', async () => {
    const server = await open()
    const dialog = await askOff()
    server.changeElsewhere('t-care', { name: '架空の別の人が直した様式' })
    press(dialog, /使わない様式にする$/)
    await waitFor(() => expect(squeeze(document.body.textContent)).toContain('架空の別の人が直した様式'))
    await waitFor(() => expect(squeeze(document.body.textContent)).toMatch(/先に|変更されて|変わって/))
    await settle(150)
    expect(patches(server)).toHaveLength(1)
    expect(server.find('t-care').active).toBe(true)
    unsaid('使わない様式にしました')
  })

  it.each([['サーバーでは済んでいた', true], ['届いていなかった', false]])('応答が届かない（%s）：読み直した後の一覧が、サーバーの今の状態と合う', async (_, arrived) => {
    const server = await open()
    const dialog = await askOff()
    once(server, 'PATCH', templatePatch, arrived ? processedOnly(server) : offline)
    press(dialog, /使わない様式にする$/)
    await waitFor(() => expect(patches(server)).toHaveLength(1))
    await settle()
    if (!arrived) unsaid('使わない様式にしました')
    if (screen.queryByRole('dialog') !== null) await tryPress(screen.getByRole('dialog'), /^(閉じる|やめる)$/)
    await tryPress(area('文書の様式'), /^(読み直す|もう一度読み込む)$/)
    await waitFor(async () => expect(has(await templateLine(careName), 'また使う')).toBe(arrived))
    expect(patches(server)).toHaveLength(1)
  })

  it('続けて2つ変え、一覧の読み直しが逆の順で届く：古い一覧で上書きしない', async () => {
    const server = await open()
    await templateLine(oldName)
    const held = holder()
    const at: Json[] = []
    const before = server.first
    server.first = (c) => {
      if (c.method !== 'GET' || !listGet.test(c.path)) return before(c)
      at.push(templatesBody(server.templates))
      return held.hold(c)
    }
    press(await askOff(), /使わない様式にする$/)
    await waitFor(() => expect(patches(server)).toHaveLength(1))
    await settle()
    await tryPress(await templateLine(oldName), 'また使う')
    server.first = before
    for (let i = held.pending.length - 1; i >= 0; i--) await held.deliver(i, () => reply(at[i]))
    await settle()
    await waitFor(async () => expect(has(await templateLine(oldName), 'また使う')).toBe(!server.find('t-old').active))
    expect(has(await templateLine(careName), 'また使う')).toBe(true)
  })
})

describe('保存の失敗（別の管理者・応答なし・2度押し・離れる）', () => {
  const editTitle = async () => {
    await openEditor()
    type(main(), '紙の題', '架空の直した題')
    press(fieldLine('BMI'), '外す')
  }
  const elsewhere = (server: DocServer) => server.versionElsewhere('t-care', (f) => [...f, field('f_new', 'text', '別の人が足した欄')])

  it('別の管理者が先に版を足した（409 version-conflict）：入力を残し、今の版の中身を見せ、自動では送り直さない。見た後の保存は、新しい版の番号と新しい requestId で送る', async () => {
    const server = await open()
    await editTitle()
    elsewhere(server)
    save()
    await seen('別の人が足した欄')
    unsaid('を保存しました')
    expect(box(main(), '紙の題').value).toBe('架空の直した題')
    expect(versions(server)).toHaveLength(1)
    await focusKept()
    await pressAfterLooking(main, '第4版として保存する')
    await saved(4)
    const [first, second] = versions(server).map((c) => c.body)
    expect([first!.expectedVersion, second!.expectedVersion]).toEqual([2, 3])
    expect(second!.requestId).not.toBe(first!.requestId)
    expect(second!.title).toBe('架空の直した題')
    expect(labels(server)).not.toContain('BMI')
  })

  it('409 の後の2度押し（150ms 後と、続けてもう1回）で、見ていない版を上書きしない', async () => {
    const server = await open()
    await editTitle()
    elsewhere(server)
    save()
    await seen('別の人が足した欄')
    for (let i = 0; i < 2; i++) {
      await settle(150)
      const button = within(main()).queryByRole<HTMLButtonElement>('button', { name: saveName })
      if (button !== null) fireEvent.click(button, { detail: 2 })
    }
    await settle()
    expect(server.find('t-care').versionNumber).toBe(3)
    expect(server.find('t-care').fields.map((f) => f.label)).toContain('別の人が足した欄')
  })

  it('409 の後、今の版を読めない：前に読んだ版を「今の版」と出さず、「保存しました」と書かず、入力を残す', async () => {
    const server = await open()
    await editTitle()
    elsewhere(server)
    failing(server, listGet)
    save()
    await seen('読み込めませんでした')
    unsaid('を保存しました')
    unsaid('今の版：第2版')
    expect(box(main(), '紙の題').value).toBe('架空の直した題')
    expect(versions(server)).toHaveLength(1)
  })

  it.each([['サーバーでは済んでいた', true], ['届いていなかった', false]])('応答が届かない（%s）：言い切らず、［もう一度…］は同じ requestId・同じ中身。版は1つだけ増える', async (_, arrived) => {
    const server = await open()
    await editTitle()
    once(server, 'POST', versionPost, arrived ? processedOnly(server) : offline)
    save()
    await within(main()).findByRole('button', { name: retryName })
    undecided()
    await focusKept()
    await pressAfterLooking(main, retryName)
    await saved(3)
    expect(versions(server)).toHaveLength(2)
    expect(versions(server)[1]!.body).toEqual(versions(server)[0]!.body)
    expect(server.find('t-care').versionNumber).toBe(3)
  })

  it('応答が届かない後の送り直しが、手前で断られた（符号のない 400）：前の送信が届いているかもしれないので、「保存していません」と書かない', async () => {
    const server = await open()
    await editTitle()
    once(server, 'POST', versionPost, processedOnly(server))
    save()
    await within(main()).findByRole('button', { name: retryName })
    once(server, 'POST', versionPost, () => reply({ title: 'x', status: 400 }, 400))
    await pressAfterLooking(main, retryName)
    await waitFor(() => expect(versions(server)).toHaveLength(2))
    await settle()
    undecided()
  })

  it('［第3版として保存する］の2度押し（応答の前・返った 150ms 後）でも、版は1つだけ増える', async () => {
    const server = await open()
    await editTitle()
    const button = within(main()).getByRole('button', { name: saveName })
    fireEvent.click(button)
    fireEvent.click(button)
    await saved(3)
    await settle(150)
    for (const b of within(main()).queryAllByRole<HTMLButtonElement>('button', { name: saveName })) if (!b.disabled) fireEvent.click(b, { detail: 2 })
    await settle()
    expect(server.find('t-care').versionNumber).toBe(3)
  })

  it('保存していない入力があるまま離れる（別の行き先・［設定に戻る］）：捨てるかを確かめる。直していなければ聞かない', async () => {
    const server = await open()
    await editTitle()
    fireEvent.click(nav().getByRole('button', { name: '検査会社' }))
    await says(await screen.findByRole('dialog'), '保存していない入力')
    press(screen.getByRole('dialog'), '入力を捨てて移る')
    await waitFor(() => expect(screen.queryByRole('heading', { name: /^文書の様式を直す/ })).toBeNull())
    await goTo()
    await editTitle()
    press(main(), '設定に戻る')
    await says(await screen.findByRole('dialog'), '保存していない入力')
    fireEvent.click(within(screen.getByRole('dialog')).getByRole('button', { name: /捨て/ }))
    await screen.findByRole('heading', { name: heading, level: 1 })
    await openEditor()
    expect(box(main(), '紙の題').value).toBe('架空の計画の紙')
    press(main(), '設定に戻る')
    await screen.findByRole('heading', { name: heading, level: 1 })
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(writes(server)).toEqual([])
  })

  it('名前の変更の応答を待つ間に画面が消えた（ロック・ログアウト）：続きの版の保存も、読み直しも送らない', async () => {
    const server = await open()
    await openEditor()
    type(main(), '様式の名前', '架空の直した様式')
    type(main(), '紙の題', '架空の直した題')
    const held = holder()
    once(server, 'PATCH', templatePatch, held.hold)
    save()
    await waitFor(() => expect(held.pending).toHaveLength(1))
    cleanup()
    const before = server.calls.length
    await held.deliver(0, (c) => server.process(c))
    await settle()
    expect(server.calls.length).toBe(before)
  })

  it('別の様式を開いた後に、前の様式の保存の応答が届く（移れる作りなら）：開いている様式の中身と版を、前の様式のものにしない', async () => {
    const server = await open()
    await editTitle()
    const held = holder()
    once(server, 'POST', versionPost, held.hold)
    save()
    await waitFor(() => expect(held.pending).toHaveLength(1))
    await tryPress(main(), '設定に戻る')
    const dialog = screen.queryByRole('dialog')
    if (dialog !== null) await tryPress(dialog, /捨て/)
    const moved = screen.queryByRole('heading', { name: heading, level: 1 }) !== null
    if (moved) await openEditor(letterName)
    await held.deliver(0, (c) => server.process(c))
    await settle()
    expect(box(main(), '様式の名前').value).toBe(moved ? letterName : careName)
    if (moved) expect(within(main()).getByRole('button', { name: saveName }).textContent).toBe('第2版として保存する')
    expect(server.find('t-letter')).toMatchObject({ versionNumber: 1, title: '架空の紹介の紙' })
    expect(server.find('t-care').versionNumber).toBe(3)
  })
})

describe('順番を入れ替えても成り立つこと（design-and-verification.md 3.5）', () => {
  it('乱数の種550：足す・外す・並べ替える・名前を直す・保存・応答のない保存・別の管理者の保存を、どの順で行っても、氏名の欄は必ず1つ、残る欄の符号は変わらず重ならず、「保存しました」はサーバーに入ったときだけ', async () => {
    const random = mulberry32(550)
    const pickOne = <T,>(list: readonly T[]): T => list[Math.floor(random() * list.length)]!
    const server = await open()
    await openEditor()
    // 画面の並びの写し。key は、保存した後に分かる
    let now: { key: string | null; label: string }[] = careFields().map((f) => ({ key: f.fieldKey, label: f.label }))
    const log: string[] = []
    const count: Record<string, number> = {}
    let serial = 0
    const reopen = async (number: number) => {
      const fields = server.find('t-care').fields
      expect(fields.map((f) => f.label), log.join('、')).toEqual(now.map((f) => f.label))
      now.forEach((f, i) => f.key !== null && expect(fields[i]!.fieldKey, `${f.label}（${log.join('、')}）`).toBe(f.key))
      expect(new Set(fields.map((f) => f.fieldKey)).size).toBe(fields.length)
      expect(fields.filter((f) => f.kind === 'patient_identity')).toHaveLength(1)
      expect(server.find('t-care').versionNumber, log.join('、')).toBe(number)
      now = fields.map((f) => ({ key: f.fieldKey, label: f.label }))
      await backToList()
      await openEditor()
    }
    const operations = {
      足す: async () => {
        const label = `足した欄${++serial}`
        await startField('text', label)
        choose(await fieldDialog(), '役割', 'その他')
        await commit()
        now.push({ key: null, label })
      },
      外す: async () => {
        const target = pickOne(now.filter((f) => f.label !== identityLabel))
        press(fieldLine(target.label), '外す')
        now = now.filter((f) => f !== target)
      },
      並べ替える: async () => {
        const i = Math.floor(random() * (now.length - 1))
        press(fieldLine(now[i]!.label), '下へ')
        now.splice(i, 2, now[i + 1]!, now[i]!)
      },
      名前を直す: async () => {
        const target = pickOne(now.filter((f) => f.label !== identityLabel))
        const label = `直した欄${++serial}`
        type(await editField(target.label), '欄の名前', label)
        await commit()
        target.label = label
      },
      保存する: async () => {
        type(main(), '紙の題', `架空の題${++serial}`)
        const next = server.find('t-care').versionNumber + 1
        save()
        await saved(next)
        await reopen(next)
      },
      応答のない保存: async () => {
        type(main(), '紙の題', `架空の題${++serial}`)
        const next = server.find('t-care').versionNumber + 1
        once(server, 'POST', versionPost, random() < 0.5 ? processedOnly(server) : offline)
        save()
        await within(main()).findByRole('button', { name: retryName })
        unsaid(`第${next}版を保存しました`)
        await pressAfterLooking(main, retryName)
        await saved(next)
        await reopen(next)
      },
      別の管理者の保存: async () => {
        type(main(), '紙の題', `架空の題${++serial}`)
        const other = `別の人の欄${++serial}`
        server.versionElsewhere('t-care', (f) => [...f, field(`f_other${serial}`, 'text', other)])
        const next = server.find('t-care').versionNumber + 1
        save()
        await seen(other)
        unsaid(`第${next}版を保存しました`)
        expect(server.find('t-care').versionNumber).toBe(next - 1)
        await pressAfterLooking(main, saveName)
        await saved(next)
        await reopen(next)
      },
    }
    const names = Object.keys(operations) as (keyof typeof operations)[]
    for (let step = 0; step < 30; step++) {
      const name = now.length < 4 ? '足す' : pickOne(names)
      log.push(name)
      await operations[name]()
      count[name] = (count[name] ?? 0) + 1
      expect(order(now.map((f) => f.label)), log.join('、')).toEqual(now.map((f) => f.label))
    }
    for (const name of names) expect(count[name] ?? 0, `「${name}」を1回も行っていない`).toBeGreaterThan(0)
  }, 120_000)
})
