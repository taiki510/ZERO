// #1386 の実装で足した振る舞いの試験（受入条件1〜3・HZ-110）。受入テスト（unsavedRecords・unsavedStayed）が見ていない道だけを置く：
// 同じ段の置き換え、診察画面を開き直す操作、続けての確かめ、記録できたか分からないときの文、登録の途中のログアウトの失敗。
import { configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { jst, openFromReception, openQuestionnaire, problem, questionnaire, reply, type Json, type Server } from '../questionnaires/testkit.test'
import { expectAsks, expectNoAsk } from '../testing/leaveSite.test'
import {
  before, change, click, clinicDoctor, clinicNurse, currentNav, discard, expectLeaveDialog, logoutTitle, navButton, openBasics, openContactForm, openHistoryInExam, sectionOf, serveClinic, settle, stay, writes,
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
    expect(within(section()).getAllByRole('textbox').length).toBeGreaterThan(0)
    expect(writes(server)).toEqual([])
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
    expect(second.textContent).toContain('架空　春子')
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
