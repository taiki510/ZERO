// #1386 の実装で足した振る舞いの試験（受入条件1〜3・HZ-110）。受入テスト（unsavedRecords・unsavedStayed）が見ていない道だけを置く：
// 同じ段の置き換え、診察画面を開き直す操作、続けての確かめ（続けての押しを含む）、登録の照らし合わせの途中、記録できたか分からないときの文、登録の途中のログアウトの失敗。
import { act, configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { jst, openFromReception, openQuestionnaire, people, problem, questionnaire, reply, type Json, type Server } from '../questionnaires/testkit.test'
import { expectAsks, expectNoAsk } from '../testing/leaveSite.test'
import {
  asAdmin, banner, before, change, click, clinicDoctor, clinicNurse, currentNav, discard, expectLeaveDialog, leaveDialog, logoutTitle, navButton, openBasics, openContactForm, openHistoryInExam, sectionOf, serveClinic, settle, stay, writes,
} from './unsavedKit.test'
import { Workspace } from './Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

const typed = '架空の書きかけ'
const allergy = () => sectionOf(/^アレルギー/)
const medical = () => sectionOf(/^既往歴・他院の処方薬/)
const text = (name: string | RegExp, scope: HTMLElement = document.body) => within(scope).getByRole<HTMLInputElement>('textbox', { name })
const held = /途中の入力が残っているので、開いていません/
const show = (who: Session, onLogout: () => Promise<void> = async () => undefined) =>
  render(<Workspace session={who} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={onLogout} />)

/** 食物のアレルギーと既往を1件ずつ足しておく（別の件を直す・取り消すため）。取り消しは受け付けたと答えるだけで、一覧は変えない。 */
const withTwoEach = async (): Promise<Server> => {
  const { server } = serveClinic()
  const post = (path: string, body: Json) => fetch(path, { method: 'POST', body: JSON.stringify({ ...body, patientId: 'p-1' }) })
  await post('/api/patients/p-1/allergies/entries', { requestId: 'r-1', category: 'food', cause: '架空の果物', symptom: null })
  await post('/api/patients/p-1/medical-background/medical-history/entries', { requestId: 'r-2', conditionName: '架空の骨折', period: null, note: null, source: 'self_report' })
  before(server, (c) => (c.method === 'POST' && c.path.endsWith('/retraction') ? reply({ versionId: 'x-1', stateEventId: 's-9' }, 201) : undefined))
  server.calls.length = 0
  return server
}
/** 節の中の、その件の行。 */
const entryRow = (section: HTMLElement, name: string): HTMLElement => {
  const row = within(section).getAllByRole('button', { name: '取り消す' }).map((b) => b.closest('li') ?? b.parentElement!.parentElement!).find((r) => r.textContent.includes(name))
  if (row === undefined) throw new Error(`「${name}」の行がない`)
  return row
}

describe('#1386・HZ-110：アレルギー・既往歴の段に書きかけがある間、別の段を開いても黙って置き換えない', () => {
  it.each([
    ['アレルギーの記録', allergy, () => click('＋薬のアレルギーを記録する'), /^原因/, () => click('＋食物のアレルギーを記録する')],
    ['アレルギーの記録（同じ分類をもう一度）', allergy, () => click('＋薬のアレルギーを記録する'), /^原因/, () => click('＋薬のアレルギーを記録する')],
    ['既往の記録', medical, () => click('＋既往を記録する'), /^病名/, () => click('＋他院の薬を記録する')],
    ['アレルギーの訂正', allergy, () => click('直す', entryRow(allergy(), '架空抗菌薬K')), /^症状/, () => click('直す', entryRow(allergy(), '架空の果物'))],
    ['既往の訂正', medical, () => click('直す', entryRow(medical(), '架空の胃潰瘍')), /^時期/, () => click('直す', entryRow(medical(), '架空の骨折'))],
  ])('%s：入力は残り、開かなかったことを知らせる。［やめる］を押せば知らせは消え、別の段を開ける', async (_name, section, open, field, other) => {
    const server = await withTwoEach()
    show(clinicNurse)
    await openBasics('e-1')
    await waitFor(() => expect(allergy().textContent).toContain('架空の果物'))
    open()
    change(text(field, section()), typed)
    other()
    expect(text(field, section()).value).toBe(typed)
    expect(within(section()).getAllByText(held).length).toBeGreaterThan(0)
    await expectAsks('置き換えなかった後')
    click('やめる', section())
    expect(within(section()).queryByText(held)).toBeNull()
    await expectNoAsk('やめた後')
    other()
    expect(within(section()).queryByText(held)).toBeNull()
    // 前の知らせは隠れているのでなく、捨ててある：次の段に書き始めても戻らない
    change(within(section()).getAllByRole('textbox')[0]!, '架空の次の入力')
    expect(within(section()).queryByText(held)).toBeNull()
    expect(writes(server)).toEqual([])
  })

  it('記録の段の知らせは、直す段に書きかけがあっても、記録の段をやめれば消える', async () => {
    await withTwoEach()
    show(clinicNurse)
    await openBasics('e-1')
    click('＋薬のアレルギーを記録する')
    change(text(/^原因/, allergy()), typed)
    click('直す', entryRow(allergy(), '架空抗菌薬K'))
    const symptom = within(allergy()).getAllByRole<HTMLInputElement>('textbox', { name: /^症状/ }).find((b) => b.value === '発疹')!
    change(symptom, '架空の発疹')
    click('＋食物のアレルギーを記録する')
    expect(within(allergy()).getByText(held).textContent).toContain('薬のアレルギーを記録する途中の入力')
    const adding = within(allergy()).getByRole('heading', { name: /^薬のアレルギーを記録する/ }).parentElement!
    click('やめる', adding)
    expect(symptom.value).toBe('架空の発疹')
    expect(within(allergy()).queryByText(held)).toBeNull()
  })

  it('開いただけで何も書いていなければ、そのまま別の段に替わる（UI-5-8）', async () => {
    await withTwoEach()
    show(clinicNurse)
    await openBasics('e-1')
    click('＋薬のアレルギーを記録する')
    click('＋食物のアレルギーを記録する')
    expect(within(allergy()).queryByText(held)).toBeNull()
    expect(within(allergy()).getByRole('heading', { name: /^食物のアレルギーを記録する/ })).toBeTruthy()
  })

  it.each([
    ['アレルギー', allergy, '架空抗菌薬K', /^症状/, '架空の果物'],
    ['既往歴', medical, '架空の胃潰瘍', /^時期/, '架空の骨折'],
  ])('%s：1件を直している途中で別の件を取り消しても、直しかけの入力は残り、移る前に確かめる', async (_name, section, editing, field, retracted) => {
    const server = await withTwoEach()
    show(clinicNurse)
    await openBasics('e-1')
    await waitFor(() => expect(section().textContent).toContain(retracted))
    click('直す', entryRow(section(), editing))
    change(text(field, section()), typed)
    click('取り消す', entryRow(section(), retracted))
    const dialog = await screen.findByRole('dialog')
    change(text(/理由/, dialog), '別の患者の記録だった')
    click('取り消す', dialog)
    await within(section()).findByText(/取り消しました/)
    expect(writes(server)).toHaveLength(1)
    expect(text(field, section()).value).toBe(typed)
    fireEvent.click(navButton('受付一覧'))
    await expectLeaveDialog('別の件を取り消した後')
  })
})

describe('#1386・HZ-110：診察画面を開き直す［状態を戻す］は、既往歴の書きかけがある間は進まない', () => {
  const doctor: Session = { ...clinicDoctor, permissions: [...clinicDoctor.permissions, 'record.physician.write'] }
  const revertable = (server: Server) =>
    before(server, (c) =>
      c.method === 'GET' && c.path === '/api/encounters/e-1'
        ? reply({
            encounterId: 'e-1', patientId: 'p-1', serviceDate: '2026-12-17', acceptedAt: jst('09:55'), department: { id: 'dep-1', code: '01', name: '糖尿病内科' }, attendingPhysician: { staffId: 'd-1', displayName: '架空 一郎' }, visitKind: 'return',
            status: 'in_examination', statusSequence: 2, everExaminationFinished: false, manualRevertCount: 0, revert: { to: 'accepted', operation: 'appointment.manage', blockedBy: null }, openWork: [],
          })
        : undefined)
  const open = async (): Promise<Server> => {
    const { server } = serveClinic()
    revertable(server)
    show(doctor)
    await openFromReception('e-1', '診察画面を開く')
    await openHistoryInExam()
    click('＋既往を記録する')
    return server
  }

  it('窓を開かず、理由を出し、入力が残る。書きかけをやめれば窓が開く', async () => {
    await open()
    change(text(/^病名/, medical()), typed)
    click('状態を戻す')
    await screen.findByText(/既往歴・他院の処方薬に、入力が残っています.*状態を戻していません/)
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(text(/^病名/, medical()).value).toBe(typed)
    click('やめる', medical())
    // 片付いたら知らせを消す。次に書き始めても戻らない
    expect(screen.queryByText(/状態を戻していません/)).toBeNull()
    click('＋既往を記録する')
    change(text(/^病名/, medical()), typed)
    expect(screen.queryByText(/状態を戻していません/)).toBeNull()
    click('やめる', medical())
    click('状態を戻す')
    expect(await screen.findByRole('dialog')).toBeTruthy()
  })

  it('記録の下書きの保存を待つ間に既往歴を書き始めても、窓を開かない', async () => {
    const server = await open()
    let release: () => void = () => undefined
    before(server, (c) => (c.method === 'POST' && c.path === '/api/encounters/e-1/records' ? new Promise<Response>((r) => { release = () => r(reply({ recordId: 'r-1', revision: 1 }, 201)) }) : undefined))
    before(server, (c) => (c.path === '/api/records/r-1/draft' ? reply({ revision: 2, lastDraftedAt: jst('10:12'), clinicalAtOutsideServiceDate: false }) : undefined))
    change(text(/^S（患者の訴え）/), '架空の訴え')
    click('状態を戻す')
    await waitFor(() => expect(writes(server)).toContain('POST /api/encounters/e-1/records'))
    change(text(/^病名/, medical()), typed)
    release()
    await screen.findByText(/既往歴・他院の処方薬に、入力が残っています.*状態を戻していません/)
    expect(screen.queryByRole('dialog')).toBeNull()
    expect(text(/^病名/, medical()).value).toBe(typed)
  })
})

describe('#1386・HZ-110：1つの確かめに答えた後、患者の残りの入力も続けて確かめる', () => {
  it('診察の S が保存できず、既往歴の書きかけもある：2つ続けて確かめ、2つ目で残れば、どちらの入力も残る', async () => {
    const { server } = serveClinic()
    before(server, (c) => (c.method === 'POST' && c.path === '/api/encounters/e-1/records' ? problem(500, 'internal-error') : undefined))
    show(clinicDoctor)
    await openFromReception('e-1', '診察画面を開く')
    await openHistoryInExam()
    click('＋既往を記録する')
    change(text(/^病名/, medical()), typed)
    change(text(/^S（患者の訴え）/), '架空の訴え')
    await settle()
    const at = currentNav()
    fireEvent.click(navButton('受付一覧'))
    const first = (await expectLeaveDialog('1つ目（診察の下書き）')).textContent
    discard()
    const second = await expectLeaveDialog('2つ目（既往歴の書きかけ）')
    expect(second.textContent).not.toBe(first)
    expect(second.textContent).toContain('架空　春子さんの既往歴・他院の処方薬に、記録していない入力があります')
    await stay()
    expect([text(/^S（患者の訴え）/).value, text(/^病名/, medical()).value]).toEqual(['架空の訴え', typed])
    expect(currentNav()).toEqual(at)
  })

  it('問診の書きかけと、保険の入力の段（同じ患者の間は残る）がある：ログアウトの前に2つ続けて確かめる', async () => {
    const { server } = serveClinic()
    server.at['e-1'].questionnaire = questionnaire('q-1')
    before(server, (c) => (c.method === 'GET' && c.path === '/api/patients/p-1/insurances' ? reply({ patientId: 'p-1', insurances: [] }) : undefined))
    const onLogout = vi.fn(async () => undefined)
    show({ ...clinicNurse, permissions: [...clinicNurse.permissions, 'insurance.record', 'insurance.record.view'] }, onLogout)
    // 同じ患者のまま、左の列で行き来する（患者を開き直すと、その前に保険の入力を確かめる）
    await openQuestionnaire('e-1')
    fireEvent.click(navButton('基本情報'))
    fireEvent.click(await screen.findByRole('button', { name: '主保険を記録する' }))
    change(text(/^保険者番号/), '06000003')
    fireEvent.click(navButton(/^問診/))
    await waitFor(() => expect(text('主訴').value).toBe('のどが渇く'))
    change(text('主訴'), typed)
    await settle()
    click('ログアウト')
    expect((await expectLeaveDialog('1つ目（問診）', logoutTitle)).textContent).toContain('問診に、保存していない入力')
    discard('入力を捨ててログアウトする')
    expect((await expectLeaveDialog('2つ目（保険）', logoutTitle)).textContent).not.toContain('問診に')
    expect(onLogout).not.toHaveBeenCalled()
    discard('入力を捨ててログアウトする')
    await waitFor(() => expect(onLogout).toHaveBeenCalledTimes(1))
  })
})

/** 本物のブラウザの押し方を写す：Enter はフォーカスのある所に届き、止められなければ押したことになる（detail は 0）。 */
const pressEnter = () => {
  const at = document.activeElement!
  if (fireEvent.keyDown(at, { key: 'Enter' })) fireEvent.click(at, { detail: 0 })
}
const pause = (ms: number) => act(async () => new Promise((r) => setTimeout(r, ms)))
const leaveButton = (name = '入力を捨てて移る') => within(screen.getByRole('dialog')).getByRole('button', { name })

describe('#1386 受入条件1・HZ-110（UI-5-4・UI-5-6）：続けて出る2つ目の確かめを、1つ目への続けての押しで読まずに抜けない', () => {
  const openTwo = async () => {
    const { server } = serveClinic()
    before(server, (c) => (c.method === 'POST' && c.path === '/api/encounters/e-1/records' ? problem(500, 'internal-error') : undefined))
    show(clinicDoctor)
    await openFromReception('e-1', '診察画面を開く')
    await openHistoryInExam()
    click('＋既往を記録する')
    change(text(/^病名/, medical()), typed)
    change(text(/^S（患者の訴え）/), '架空の訴え')
    await settle()
    fireEvent.click(navButton('受付一覧'))
    return expectLeaveDialog('1つ目（診察の下書き）')
  }

  it.each<[string, () => Promise<void>]>([
    ['ダブルクリックの2回目', async () => { fireEvent.click(leaveButton(), { detail: 1 }); fireEvent.click(leaveButton(), { detail: 2 }) }],
    ['150ミリ秒の間を置いた2回目', async () => { fireEvent.click(leaveButton(), { detail: 1 }); await pause(150); fireEvent.click(leaveButton(), { detail: 1 }) }],
    ['続けた3回', async () => { fireEvent.click(leaveButton(), { detail: 1 }); fireEvent.click(leaveButton(), { detail: 2 }); await pause(150); fireEvent.click(leaveButton(), { detail: 3 }) }],
    ['Enter の2回押し', async () => { leaveButton().focus(); pressEnter(); await pause(300); pressEnter() }],
    ['マウスの2回目の後の Enter', async () => { fireEvent.click(leaveButton(), { detail: 1 }); leaveButton().focus(); fireEvent.click(leaveButton(), { detail: 2 }); pressEnter() }],
  ])('%s：2つ目の窓が［この画面に残る］にフォーカスを置いて残り、入力も残る', async (_name, twice) => {
    const first = await openTwo()
    const at = currentNav()
    await twice()
    const second = await expectLeaveDialog('2つ目（既往歴の書きかけ）')
    expect(second).not.toBe(first)
    expect(second.textContent).toContain('既往歴・他院の処方薬に、記録していない入力があります')
    expect(document.activeElement).toBe(within(second).getByRole('button', { name: 'この画面に残る' }))
    expect([text(/^S（患者の訴え）/).value, text(/^病名/, medical()).value]).toEqual(['架空の訴え', typed])
    expect(currentNav()).toEqual(at)
  })

  it('間を置いて押し直せば、2つ目にも答えて移れる', async () => {
    await openTwo()
    fireEvent.click(leaveButton(), { detail: 1 })
    await pause(1100)
    fireEvent.click(leaveButton(), { detail: 1 })
    await waitFor(() => expect(currentNav()).toEqual(['受付一覧']))
    expect(leaveDialog()).toBeNull()
  })
})

describe('#1386・HZ-110：設定の書きかけに答えた後も、開いている患者の保険の入力を続けて確かめる', () => {
  it('医療機関の情報の設定の書きかけと、保険の入力の段がある：ログアウトの前に2つ続けて確かめ、2度押しでは抜けない', async () => {
    const { server } = serveClinic()
    before(server, (c) => (c.method === 'GET' && c.path === '/api/patients/p-1/insurances' ? reply({ patientId: 'p-1', insurances: [] }) : undefined))
    const onLogout = vi.fn(async () => undefined)
    show({ ...clinicNurse, permissions: [...new Set([...clinicNurse.permissions, ...asAdmin.permissions, 'insurance.record', 'insurance.record.view'])] }, onLogout)
    await openBasics('e-1')
    click('主保険を記録する')
    change(text(/^保険者番号/), '06000003')
    fireEvent.click(navButton('医療機関の情報の設定'))
    const name = await screen.findByRole('textbox', { name: /^名称/ })
    change(name, typed)
    click('ログアウト')
    const first = await expectLeaveDialog('1つ目（設定）', logoutTitle)
    expect(first.textContent).not.toContain('架空　春子')
    const label = '入力を捨ててログアウトする'
    fireEvent.click(leaveButton(label), { detail: 1 })
    fireEvent.click(leaveButton(label), { detail: 2 })
    expect((await expectLeaveDialog('2つ目（保険）', logoutTitle)).textContent).toContain('架空　春子')
    expect(onLogout).not.toHaveBeenCalled()
    await stay()
    expect(text(/^名称/).value).toBe(typed)
  })
})

describe('#1386 受入条件1・HZ-110：登録の照らし合わせで開いた患者の書きかけ', () => {
  const candidate = '患者ID 0000101 を開いて確かめる（まだ登録しません）'
  /** 登録の候補から P1 を開く。 */
  const openCandidateWith = async (permissions: readonly string[], answer: Server['first'] = () => undefined): Promise<Server> => {
    const { server } = serveClinic()
    before(server, answer)
    before(server, (c) =>
      c.method === 'POST' && c.path === '/api/patients'
        ? problem(409, 'duplicate-candidates', { candidates: [{ ...people['p-1'], hasActiveIdentityLink: false, lastVisitDate: null }], truncated: false, visitInfoAvailable: false })
        : undefined)
    show({ ...clinicNurse, permissions: [...clinicNurse.permissions, ...permissions] })
    fireEvent.click(navButton(/患者を登録/))
    change(await screen.findByLabelText('氏名（漢字またはアルファベット）*'), '架空　春子')
    change(screen.getByLabelText('氏名（カナ）*'), 'カクウ　ハルコ')
    fireEvent.blur(screen.getByLabelText('氏名（カナ）*'))
    change(screen.getByLabelText('生年月日*'), '19580314')
    fireEvent.click(screen.getByRole('radio', { name: '女' }))
    click('登録する')
    fireEvent.click(await screen.findByRole('button', { name: candidate }))
    await screen.findByRole('region', { name: /登録の途中です/ })
    await screen.findByRole('button', { name: '＋薬のアレルギーを記録する' })
    return server
  }
  const openCandidate = () => openCandidateWith([])
  const writeAllergy = () => {
    click('＋薬のアレルギーを記録する')
    change(text(/^原因/, allergy()), typed)
  }
  const compareAndWrite = async (): Promise<Server> => {
    const server = await openCandidate()
    writeAllergy()
    return server
  }
  const comparing = () => screen.getByRole('region', { name: /登録の途中です/ })
  const whose = '開いている患者（患者ID 0000101 架空　春子さん）の'
  const stopped = /アレルギーに、記録していない入力があります.*登録には戻っていません/
  const back = () => within(comparing()).getByRole('button', { name: '別の人だった：登録に戻る' })
  const notices = () => comparing().textContent
  /** 照らし合わせの段が閉じ、登録の候補の段に戻った（見出しの「まだ登録していません」は照らし合わせの段にもあるので、段がないことも見る）。 */
  const atRegister = async () => {
    await waitFor(() => expect(screen.queryByRole('region', { name: /登録の途中です/ })).toBeNull())
    expect(screen.getByRole('heading', { name: /まだ登録していません/ })).toBeTruthy()
    expect(banner().textContent).toContain('新しい患者を登録しています')
  }
  /** 記録できたか分からないときの、確かめ方（別人の記録に入っていないかを一覧で確かめ、入っていたら元に戻す）。 */
  const checkIt = '開いている患者にはもう一度記録せずに、来院した人から聞いた内容が一覧に入っていないかを確かめ、入っていたら、取り消すか直すかして元に戻してください。'

  it('［別の人だった：登録に戻る］：戻らずに知らせ、入力が残る。やめれば知らせは消え、登録に戻れる', async () => {
    await compareAndWrite()
    click('別の人だった：登録に戻る')
    // どの患者の話かを患者IDで見分けられ、別人と判断した患者への記録を勧めない（PR #1489 の臨床安全 S2。HZ-005）
    const said = within(comparing()).getByText(stopped).textContent
    expect(said).toContain(`${whose}アレルギーに`)
    expect(said).toContain('ここでは記録せずに［やめる］を押してから登録に戻り、登録した後に、その人の記録として入れ直してください')
    expect(said).not.toMatch(/記録するか|［記録する］/)
    expect(text(/^原因/, allergy()).value).toBe(typed)
    expect(banner().textContent).toContain('0000101')
    click('やめる', allergy())
    expect(within(comparing()).queryByText(stopped)).toBeNull()
    // 次に書き始めても、前の知らせは戻らない
    click('＋薬のアレルギーを記録する')
    change(text(/^原因/, allergy()), typed)
    expect(within(comparing()).queryByText(stopped)).toBeNull()
    click('やめる', allergy())
    click('別の人だった：登録に戻る')
    await atRegister()
  })

  /** 記録したが応答は 500（サーバーには入っている）。 */
  const failAfterWrite = (server: Server, path: RegExp) => {
    const answer = server.first
    let failed = false
    before(server, (c) => {
      if (failed || c.method !== 'POST' || !path.test(c.path)) return undefined
      failed = true
      answer(c)
      return problem(500, 'internal-error')
    })
  }

  it.each<[string, () => HTMLElement, RegExp, () => void]>([
    ['アレルギー', allergy, /\/allergies\/entries$/, writeAllergy],
    ['既往歴・他院の処方薬', medical, /\/medical-history\/entries$/, () => {
      click('＋既往を記録する')
      change(text(/^病名/, medical()), typed)
      change(within(medical()).getByRole('combobox', { name: /^出どころ/ }), 'self_report')
    }],
  ])('%s を記録できたか分からない：「記録していない」と言い切らず、一覧で確かめるよう知らせる。続けての押しでは戻らず、間を置いて押せば戻る', async (name, section, path, write) => {
    const server = await openCandidate()
    failAfterWrite(server, path)
    write()
    click('記録する', section())
    await waitFor(() => expect(writes(server).some((w) => path.test(w))).toBe(true))
    await settle()
    const sent = writes(server).length
    fireEvent.click(back(), { detail: 1 })
    expect(notices()).toContain(`${whose}${name}を記録できたか分かっていません。登録には戻っていません。${checkIt}`)
    expect(notices()).not.toMatch(/記録していない入力/)
    // 確かめられるように、入ってしまった件が一覧に出ている
    await waitFor(() => expect(section().textContent).toContain(typed))
    fireEvent.click(back(), { detail: 2 })
    back().focus()
    pressEnter()
    expect(comparing()).toBeTruthy()
    expect(banner().textContent).toContain('0000101')
    await pause(1100)
    fireEvent.click(back(), { detail: 1 })
    await atRegister()
    expect(writes(server)).toHaveLength(sent)
  })

  it('知らせの後に段を片付けても「一覧で確かめて」は残る。次に書き始めた入力は、記録していないものとして別に止める', async () => {
    const server = await openCandidate()
    failAfterWrite(server, /\/allergies\/entries$/)
    writeAllergy()
    click('記録する', allergy())
    await settle()
    click('別の人だった：登録に戻る')
    click('やめる', allergy())
    const left = `${whose}アレルギーに、送った内容が記録されたかもしれません。${checkIt}`
    expect(notices()).toContain(left)
    expect(notices()).not.toContain('分かっていません')
    writeAllergy()
    expect(notices()).toContain(left)
    expect(notices()).not.toMatch(stopped)
    await pause(1100)
    click('別の人だった：登録に戻る')
    expect(notices()).toMatch(stopped)
    click('やめる', allergy())
    click('別の人だった：登録に戻る')
    await atRegister()
  })

  it('送っている間に押し、その後に記録できた：開いている患者に記録されたことを見落とさないよう、知らせが残る', async () => {
    const server = await openCandidate()
    const answer = server.first
    let release: () => void = () => undefined
    before(server, (c) => (c.method === 'POST' && c.path.endsWith('/allergies/entries') ? new Promise<Response>((ok) => { release = () => ok(answer(c)!) }) : undefined))
    writeAllergy()
    click('記録する', allergy())
    click('別の人だった：登録に戻る')
    expect(notices()).toContain(`${whose}アレルギーを記録できたか分かっていません`)
    release()
    await within(allergy()).findByText(/アレルギーを記録しました/)
    expect(notices()).toContain(`${whose}アレルギーに、送った内容が記録されたかもしれません。${checkIt}`)
  })

  it('保険を記録できたか分からない（段に［やめる］がない）：送り直さずに、読み直した一覧で確かめ、登録に戻れる', async () => {
    const server = await openCandidateWith(['insurance.record', 'insurance.record.view'], (c) =>
      c.path !== '/api/patients/p-1/insurances' ? undefined : c.method === 'POST' ? problem(500, 'internal-error') : reply({ patientId: 'p-1', insurances: [] }))
    const reads = () => server.calls.filter((c) => c.method === 'GET' && c.path === '/api/patients/p-1/insurances').length
    const section = () => sectionOf(/^保険・資格確認/)
    fireEvent.click(await screen.findByRole('button', { name: '主保険を記録する' }))
    for (const [name, value] of [[/^保険者番号/, '06000003'], [/^記号/, 'カクウ２'], [/^番号/, '0042']] as const) change(text(name, section()), value)
    fireEvent.click(within(section()).getByRole('radio', { name: '家族' }))
    click('記録する', section())
    await screen.findByRole('button', { name: '記録されたか確かめる' })
    const before500 = reads()
    click('別の人だった：登録に戻る')
    expect(notices()).toContain(`${whose}保険・資格確認を記録できたか分かっていません。登録には戻っていません。${checkIt}`)
    await waitFor(() => expect(reads()).toBe(before500 + 1))
    await pause(1100)
    click('別の人だった：登録に戻る')
    await atRegister()
    expect(writes(server).filter((w) => w === 'POST /api/patients/p-1/insurances')).toHaveLength(1)
  })

  it('予約できたか分からない：入力の間は「記録していない」、送った後は「分かっていません」。一覧を読み直して確かめ、登録に戻れる', async () => {
    const server = await openCandidateWith(['appointment.manage', 'appointment.manage.view'], (c) => {
      if (c.path === '/api/patients/p-1/appointments') return reply({ serverToday: '2026-12-17', items: [] })
      if (c.path === '/api/reception/options') return reply({ departments: [{ id: 'dep-1', code: '01', name: '内科' }], physicians: [] })
      return c.path === '/api/appointments' && c.method === 'POST' ? problem(500, 'internal-error') : undefined
    })
    fireEvent.click(await screen.findByRole('button', { name: '予約を作る' }))
    const step = await screen.findByRole('region', { name: /^予約を作る/ })
    change(await within(step).findByLabelText(/^予約の日/), '20261224')
    click('別の人だった：登録に戻る')
    expect(notices()).toContain(`${whose}予約に、記録していない入力があります`)
    for (const [name, value] of [[/^開始/, '10:00'], [/^長さ/, '15'], [/聞いた生年月日/, '19580314']] as const) for (const field of within(step).queryAllByLabelText(name)) change(field, value)
    for (const name of [/で予約する$/, '内科', '診察']) for (const choice of within(step).queryAllByLabelText(name)) fireEvent.click(choice)
    const reads = () => server.calls.filter((c) => c.method === 'GET' && c.path === '/api/patients/p-1/appointments').length
    const beforeSend = reads()
    click('予約する', step)
    await within(step).findByRole('button', { name: '予約されたか確かめる' })
    expect(notices()).toContain(`${whose}予約を記録できたか分かっていません。登録には戻っていません。${checkIt}`)
    await waitFor(() => expect(reads()).toBe(beforeSend + 1))
    await pause(1100)
    click('別の人だった：登録に戻る')
    await atRegister()
    expect(writes(server).filter((w) => w === 'POST /api/appointments')).toHaveLength(1)
  })

  it('左の列で移る：登録の後に、患者の氏名つきでアレルギーの書きかけを確かめる。2度押しでは抜けず、残れば登録の途中も入力も残る。どちらにも答えれば移る', async () => {
    await compareAndWrite()
    fireEvent.click(navButton('受付一覧'))
    expect((await expectLeaveDialog('1つ目（登録の途中）')).textContent).toContain('登録の途中です')
    fireEvent.click(leaveButton(), { detail: 1 })
    fireEvent.click(leaveButton(), { detail: 2 })
    expect((await expectLeaveDialog('2つ目（アレルギー）')).textContent).toContain('架空　春子さんのアレルギーに、記録していない入力があります')
    await stay()
    expect(text(/^原因/, allergy()).value).toBe(typed)
    expect(comparing()).toBeTruthy()
    fireEvent.click(navButton('受付一覧'))
    await expectLeaveDialog('もう一度')
    discard()
    await expectLeaveDialog('もう一度の2つ目')
    discard()
    await waitFor(() => expect(currentNav()).toEqual(['受付一覧']))
    expect(leaveDialog()).toBeNull()
    await expectNoAsk('移った後')
  })
})

describe('#1386・HZ-110：アレルギー・既往歴を記録できたか分からないとき、確かめで「記録していない」と言い切らない', () => {
  it.each<[string, () => Response, string]>([
    ['通信が切れた', () => { throw new TypeError('offline') }, '架空　春子さんのアレルギーを記録できたか分かっていません'],
    ['500', () => problem(500, 'internal-error'), '架空　春子さんのアレルギーを記録できたか分かっていません'],
    ['断られた（400）', () => problem(400, 'validation'), '架空　春子さんのアレルギーに、記録していない入力があります'],
  ])('%s', async (_name, answer, expected) => {
    const { server } = serveClinic()
    before(server, (c) => (c.method === 'POST' && c.path === '/api/patients/p-1/allergies/entries' ? answer() : undefined))
    show(clinicNurse)
    await openBasics('e-1')
    click('＋薬のアレルギーを記録する')
    change(text(/^原因/, allergy()), typed)
    const ask = async (where: string) => {
      fireEvent.click(navButton('受付一覧'))
      const said = (await expectLeaveDialog(where)).textContent
      await stay()
      return said
    }
    expect(await ask('送る前')).toContain('架空　春子さんのアレルギーに、記録していない入力があります')
    click('記録する', allergy())
    await waitFor(() => expect(writes(server)).toHaveLength(1))
    await settle()
    expect(await ask('失敗の後')).toContain(expected)
    // 片付けて書き直した段は、前の送信の結果を引き継がない
    click('やめる', allergy())
    click('＋薬のアレルギーを記録する')
    change(text(/^原因/, allergy()), typed)
    expect(await ask('書き直した後')).toContain('架空　春子さんのアレルギーに、記録していない入力があります')
  })
})

describe('#1386 受入条件2：継続管理の連絡を記録できたか分からないとき、「記録していない」と言い切らない', () => {
  it.each<[string, () => Response]>([
    ['通信が切れた', () => { throw new TypeError('offline') }],
    ['500', () => problem(500, 'internal-error')],
  ])('%s：送っている間も失敗の後も「記録できたか分かっていません」。書き足しても同じ', async (_name, answer) => {
    const { server } = serveClinic()
    let release: () => void = () => undefined
    before(server, (c) => (c.method === 'POST' && c.path.endsWith('/contacts') ? new Promise<Response>((ok, ng) => { release = () => { try { ok(answer()) } catch (e) { ng(e as Error) } } }) : undefined))
    show(clinicNurse)
    const form = await openContactForm()
    fireEvent.click(within(form).getByRole('radio', { name: 'つながった' }))
    const ask = async (where: string) => {
      fireEvent.click(navButton('受付一覧'))
      const said = (await expectLeaveDialog(where)).textContent
      await stay()
      return said
    }
    expect(await ask('送る前')).toContain('記録していない入力があります')
    click('記録する', form)
    await waitFor(() => expect(writes(server)).toHaveLength(1))
    expect(await ask('送っている間')).toContain('記録できたか分かっていません')
    release()
    await settle()
    expect(await ask('失敗の後')).toContain('記録できたか分かっていません')
    change(text(/^メモ/, form), typed)
    expect(await ask('失敗の後に書き足した')).toContain('記録できたか分かっていません')
  })

  it('断られた（400）後は、記録していないと分かっているので、ふつうの確かめの文になる', async () => {
    const { server } = serveClinic()
    before(server, (c) => (c.method === 'POST' && c.path.endsWith('/contacts') ? problem(400, 'validation') : undefined))
    show(clinicNurse)
    const form = await openContactForm()
    fireEvent.click(within(form).getByRole('radio', { name: 'つながった' }))
    click('記録する', form)
    await waitFor(() => expect(writes(server)).toHaveLength(1))
    await settle()
    fireEvent.click(navButton('受付一覧'))
    expect((await expectLeaveDialog('断られた後')).textContent).toContain('記録していない入力があります')
  })
})

describe('#1386 受入条件3：新しい患者の登録の途中でログアウトできなかった', () => {
  it('登録の画面と入力が残り、次に移る前にも確かめる', async () => {
    serveClinic()
    show(clinicNurse, () => Promise.reject(new Error('架空の失敗')))
    fireEvent.click(navButton(/患者を登録/))
    const name = () => screen.getAllByRole<HTMLInputElement>('textbox')[0]!
    await waitFor(() => expect(name()).toBeTruthy())
    change(name(), typed)
    const at = currentNav()
    click('ログアウト')
    await expectLeaveDialog('ログアウトの前', logoutTitle)
    discard('入力を捨ててログアウトする')
    await screen.findByText(/ログアウトできませんでした/)
    expect(currentNav()).toEqual(at)
    expect(name().value).toBe(typed)
    await expectAsks('ログアウトの失敗の後')
    fireEvent.click(navButton('受付一覧'))
    await expectLeaveDialog('ログアウトの失敗の後')
    discard()
    await waitFor(() => expect(currentNav()).toEqual(['受付一覧']))
  })
})
