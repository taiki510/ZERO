// #1386（リスクA）の実装前の受入テスト（受入条件3）：［入力を捨てて移る］を選んだ後に、移るのをやめた・移れなかったとき、残った入力を次も確かめる。
// 実装より先に、実装者とは別に qa が書いた。照らしたもの：#1386 の本文と PM のコメント（開く理由の窓で［やめる］、読み込みの失敗、左の列で今の画面をもう一度押す）、web-shell.md 2.2、UI-3-8・UI-6-3、HZ-110。
// ［入力を捨ててログアウトする］の後にログアウトできなかったときも、同じ「移れなかった」として入れた。
// 左の列で今の画面をもう一度押したときは、PM のコメントの案「同じ行き先なら何もしない」（予診・テンプレートの画面と同じ）を期待にした。
// 結果への対応は labFollowUps/patientSide.acceptance.test.tsx、栄養指導の記録は nutritionRecords/nutritionRecord.acceptance.test.tsx（どちらも名前に「#1386」が入っている）。
import { configure, fireEvent, render, screen, waitFor, within } from '@testing-library/react'
import { describe, expect, it, vi } from 'vitest'
import type { Session } from '../auth/session'
import { mulberry32 } from '../questionnaires/itemsKit.test'
import { chooseReason, openFromReception, openQuestionnaire, problem, questionnaire, visits, type Server } from '../questionnaires/testkit.test'
import { openP } from '../records/preinterviewEditKit.test'
import { expectAsks, expectNoAsk } from '../testing/leaveSite.test'
import {
  addressForm, asAdmin, banner, before, careTaskPatient, change, click, clinicDoctor, clinicNurse, currentNav, discard, expectLeaveDialog, facilityName, leaveDialog, logoutTitle, navButton, nextOpenOfP2, openBasics, openContactForm, openHistoryInExam, openLinkedPatient, sectionOf,
  serveClinic, settle, stay, writes,
} from './unsavedKit.test'
import { Workspace } from './Workspace'

configure({ asyncUtilTimeout: 5000 })
vi.setConfig({ testTimeout: 30000 })

const typed = '架空の書きかけ'
const haruko = '架空　春子'
const text = (name: string | RegExp, scope: HTMLElement = document.body) => within(scope).getByRole<HTMLInputElement>('textbox', { name })
const allergy = () => sectionOf(/^アレルギー/)
const medical = () => sectionOf(/^既往歴・他院の処方薬/)

/** ログアウトの要求は、いつも失敗する（この画面のまま知らせる）。 */
const show = (who: Session) => render(<Workspace session={who} patient={null} onUnauthorized={() => undefined} onLock={() => undefined} onLogout={() => Promise.reject(new Error('架空の失敗'))} />)

/** unsure：離れる前の保存の結果が分からない（500）。右のボタンは［入力を捨てて…］でなく［このまま…］になる（#1521）。 */
type Scene = { unsure?: true; who: Session; patient: string | null; to: string; open: (server: Server) => Promise<unknown>; field: () => HTMLInputElement; empty: string; clear?: () => void }
const patientScenes: Record<string, Scene> = {
  '問診（主訴）': {
    who: clinicNurse, patient: haruko, to: '受付一覧', empty: 'のどが渇く', field: () => text('主訴'),
    open: async () => {
      await openQuestionnaire('e-1')
      await waitFor(() => expect(text('主訴').value).toBe('のどが渇く'))
    },
  },
  '基本情報（住所・電話番号の変更）': {
    who: clinicNurse, patient: haruko, to: '受付一覧', empty: '', field: () => screen.getByLabelText<HTMLInputElement>('住所'), clear: () => click('やめる', addressForm()),
    open: async () => {
      await openBasics('e-1')
      click('住所・電話番号を変更する')
    },
  },
  'アレルギーを記録する（原因）': {
    who: clinicNurse, patient: haruko, to: '受付一覧', empty: '', field: () => text(/^原因/, allergy()),
    open: async () => {
      await openBasics('e-1')
      click('＋薬のアレルギーを記録する')
    },
  },
  '診察画面で既往を記録する（病名）': {
    who: clinicDoctor, patient: haruko, to: '受付一覧', empty: '', field: () => text(/^病名/, medical()),
    open: async () => {
      await openFromReception('e-1', '診察画面を開く')
      await openHistoryInExam()
      click('＋既往を記録する')
    },
  },
  '予診（聞き取り。前から確かめが出る画面）': { who: clinicNurse, patient: haruko, to: '受付一覧', empty: '', field: () => text('聞き取り'), open: () => openP('e-1') },
}
/** 診察の記録：離れる前の保存が 500 で終わり続ける。下書きは保存できるまで「入力なし」に戻せないので、消した後の確かめは試さない。 */
const examScene: Scene = {
  unsure: true,
  who: clinicDoctor, patient: null, to: '受付一覧', empty: '', field: () => text(/^S（患者の訴え）/),
  open: async (server) => {
    before(server, (c) => (c.method === 'POST' && c.path === '/api/encounters/e-1/records' ? problem(500, 'internal-error') : undefined))
    await openFromReception('e-1', '診察画面を開く')
    await screen.findByRole('textbox', { name: /^S（患者の訴え）/ })
  },
}
const setting = (name: string, field: () => HTMLInputElement, empty: string): Scene => ({
  who: asAdmin, patient: null, to: '継続管理の設定', field, empty,
  open: async () => {
    fireEvent.click(navButton(name))
    await waitFor(() => expect(field().value).toBe(empty))
  },
})
const settings: Record<string, Scene> = {
  '会計連携の設定（変える理由）': setting('会計連携の設定', () => text(/^変える理由/), ''),
  '受付の状態の名前（新しい名前）': setting('受付の状態の名前の設定', () => text('診察中の新しい名前'), '診察中'),
  '医療機関の情報（名称）': setting('医療機関の情報の設定', () => text(/^名称/), facilityName),
}
const careScene: Scene = {
  who: clinicNurse, patient: careTaskPatient.name, to: '受付一覧', empty: '', open: openContactForm, field: () => text(/^メモ/, screen.getByRole('group', { name: /への連絡を記録する$/ })),
}

const start = async (scene: Scene, value = typed): Promise<Server> => {
  const { server } = serveClinic()
  server.at['e-1'].questionnaire = questionnaire('q-1')
  server.at['e-2'].questionnaire = questionnaire('q-2')
  show(scene.who)
  await scene.open(server)
  change(scene.field(), value)
  await settle()
  return server
}

// ---- 移れなかった場面 ----

const reasonDialog = () => screen.findByRole('dialog', { name: /この患者を開く理由を選んでください/ })
/** 書きかけの画面から P2 を直に開き、［入力を捨てて移る］を選ぶ。P2 の読みは answer で終わる。 */
const openP2AndDiscard = async (server: Server, answer: () => Response, where: string, unsure = false) => {
  nextOpenOfP2(server, answer)
  openLinkedPatient('e-2')
  await expectLeaveDialog(where)
  discard(unsure ? 'このまま移る' : undefined)
  await waitFor(() => expect(leaveDialog()).toBeNull())
}
const failures: Record<string, (server: Server, unsure?: boolean) => Promise<void>> = {
  '別の患者を開く理由の窓で［やめる］': async (server, unsure) => {
    await openP2AndDiscard(server, () => problem(403, 'access-reason-required'), '理由の窓の前', unsure)
    click('やめる', await reasonDialog())
    await waitFor(() => expect(screen.queryByRole('dialog')).toBeNull())
  },
  '別の患者の読み込みの失敗（500）': async (server, unsure) => {
    await openP2AndDiscard(server, () => problem(500, 'internal-error'), '読み込みの前', unsure)
    await screen.findByText(/患者の基本情報を読み込めませんでした/)
  },
  '別の患者の読み込みの失敗（通信が切れた）': async (server, unsure) => {
    await openP2AndDiscard(server, () => { throw new TypeError('offline') }, '読み込みの前', unsure)
    await screen.findByText(/患者の基本情報を読み込めませんでした。通信を確かめて/)
  },
  '別の患者を開けない（404）': async (server, unsure) => {
    await openP2AndDiscard(server, () => problem(404, 'not-found'), '読み込みの前', unsure)
    await screen.findByText(/この患者を開けませんでした/)
  },
}
const failLogout = async (unsure = false) => {
  click('ログアウト')
  await expectLeaveDialog('ログアウトの前', logoutTitle)
  discard(unsure ? 'このままログアウトする' : '入力を捨ててログアウトする')
  await screen.findByText(/ログアウトできませんでした/)
}
/** 画面に残った入力が、次の移動・再読み込みの前にも確かめられる。残った入力に続きを書いても同じ。 */
const expectStillGuarded = async (scene: Scene, where: string, value = typed) => {
  expect(scene.field().value, `${where}：移っていないのに入力が消えた`).toBe(value)
  await expectAsks(where)
  for (const next of [value, `${value}の続き`]) {
    change(scene.field(), next)
    await settle()
    await expectAsks(`${where}（${next}）`)
    fireEvent.click(navButton(scene.to))
    const dialog = await expectLeaveDialog(`${where}（${next}）`)
    if (scene.patient !== null) expect(dialog.textContent).toContain(scene.patient)
    await stay()
    expect(scene.field().value).toBe(next)
  }
}
/** 残った入力をなくせば、確かめは出ない（受入条件4）。 */
const expectReleased = async (scene: Scene, where: string) => {
  if (scene.clear !== undefined) scene.clear()
  else change(scene.field(), scene.empty)
  await expectNoAsk(`${where}の後に入力をなくした`)
  fireEvent.click(navButton(scene.to))
  await settle()
  expect(screen.queryByRole('dialog')).toBeNull()
  await waitFor(() => expect(currentNav()).toEqual([scene.to]))
}

describe('#1386 受入条件3（UI-3-8・UI-6-3・HZ-110）：捨てて移るを選んだ後に、別の患者を開くのをやめた・開けなかった', () => {
  describe.each(Object.entries(failures))('%s', (how, fail) => {
    it.each(Object.entries({ ...patientScenes, '診察の記録（保存できない S）': examScene }))('%s：P1 のまま入力が残り、次に移る前にも確かめが出る', async (name, scene) => {
      const server = await start(scene)
      const at = currentNav()
      await fail(server, scene.unsure)
      expect(banner().textContent).toContain(visits['e-1'].number)
      expect(currentNav()).toEqual(at)
      await expectStillGuarded(scene, `${name}・${how}`)
      if (scene !== examScene) {
        await expectReleased(scene, `${name}・${how}`)
        expect(writes(server)).toEqual([])
      }
    })
  })

  it.each(Object.entries(patientScenes).slice(0, 4))('%s：理由の窓で［やめる］の後、もう一度開いて理由を選ぶと P2 が開く。P1 の書きかけも確かめの印も、P2 に引き継がない（HZ-006）', async (name, scene) => {
    const server = await start(scene)
    await failures['別の患者を開く理由の窓で［やめる］']!(server)
    await openP2AndDiscard(server, () => problem(403, 'access-reason-required'), `${name}：やめた後の2回目`)
    await chooseReason()
    await waitFor(() => expect(banner().textContent).toContain(visits['e-2'].number))
    await expectNoAsk('P2 を開いた後')
    expect(document.body.textContent).not.toContain(typed)
    expect(screen.queryAllByRole<HTMLInputElement>('textbox').map((b) => b.value)).not.toContain(typed)
    fireEvent.click(navButton('受付一覧'))
    await settle()
    expect(leaveDialog()).toBeNull()
    expect(writes(server)).toEqual([])
  })
})

describe('#1386 受入条件3：入力を捨ててログアウトするを選んだ後に、ログアウトできなかった', () => {
  it.each(Object.entries({ ...patientScenes, ...settings, 継続管理の連絡の記録: careScene, '診察の記録（保存できない S）': examScene }))('%s：入力が残り、次に移る前にも確かめが出る', async (name, scene) => {
    await start(scene)
    await failLogout(scene.unsure)
    await expectStillGuarded(scene, `${name}・ログアウトの失敗`)
    if (scene !== examScene) await expectReleased(scene, `${name}・ログアウトの失敗`)
  })
})

describe('#1386 受入条件3（PM のコメントの案「同じ行き先なら何もしない」）：左の列で、今出ている画面をもう一度押した', () => {
  it.each(Object.entries({ ...patientScenes, ...settings, '診察の記録（保存できない S）': examScene }))('%s：離れないので「捨てて移る」の確かめを出さず、入力が残る。次に移る前には確かめが出る', async (name, scene) => {
    await start(scene)
    const at = currentNav()
    fireEvent.click(navButton(at[0]!))
    await settle()
    expect(leaveDialog(), '移らないのに、捨てて移るかを尋ねた').toBeNull()
    expect(currentNav()).toEqual(at)
    await expectStillGuarded(scene, `${name}・今の画面をもう一度押した`)
    if (scene !== examScene) await expectReleased(scene, `${name}・今の画面をもう一度押した`)
  })
})

// 主な防御（記録していない入力を、確かめなしに捨てない）を、操作の順番を変えて確かめる（design-and-verification.md 3.5）。
describe('#1386・HZ-110（順番を変えても成り立つ）：画面に入力が残っているときだけ、移る前と再読み込みの前に確かめる', () => {
  it.each([1386, 13860, 20261229])('種 %i：書く・消す・残る・捨てて移る・移れない（やめる・読み込みの失敗・ログアウトの失敗・今の画面）をどの順でしても', async (seed) => {
    const random = mulberry32(seed)
    const pick = <T,>(xs: readonly T[]): T => xs[Math.floor(random() * xs.length)]!
    const { server } = serveClinic()
    server.at['e-1'].questionnaire = questionnaire('q-1')
    show(clinicNurse)
    const names = { 問診: '問診（主訴）', 住所: '基本情報（住所・電話番号の変更）', アレルギー: 'アレルギーを記録する（原因）' } as const
    let at: Scene | null = null
    let value = ''
    const dirty = () => at !== null && value !== at.empty
    const log: string[] = []
    const done = new Set<string>()
    const where = () => `種 ${seed}：${log.join(' → ')}`
    /** 画面があるときだけ行う。needsInput は、入力があるときだけ意味のある操作。 */
    const here = (needsInput: boolean, run: (scene: Scene) => Promise<void>) => async () => {
      if (at === null || (needsInput && !dirty())) return false
      await run(at)
      return true
    }
    const open = (key: keyof typeof names) => async () => {
      if (at !== null) return false
      const scene = patientScenes[names[key]]!
      await scene.open(server)
      at = scene
      value = scene.empty
      if (scene.clear !== undefined) {
        value = typed
        change(scene.field(), value)
      }
      return true
    }
    const ops: Record<string, () => Promise<boolean>> = {
      問診を開く: open('問診'),
      '住所の段を開いて書く': open('住所'),
      アレルギーの段を開く: open('アレルギー'),
      書く: here(false, async (s) => {
        value = `${typed}${log.length}`
        change(s.field(), value)
      }),
      消す: async () => {
        if (at === null || at.clear !== undefined) return false
        value = at.empty
        change(at.field(), value)
        return true
      },
      移ろうとして残る: here(true, async (s) => {
        fireEvent.click(navButton(s.to))
        await expectLeaveDialog(where())
        await stay()
      }),
      今の画面をもう一度押す: here(false, async () => {
        fireEvent.click(navButton(currentNav()[0]!))
        await settle()
        expect(leaveDialog(), where()).toBeNull()
      }),
      '理由の窓で［やめる］': here(true, () => failures['別の患者を開く理由の窓で［やめる］']!(server)),
      読み込みの失敗: here(true, () => failures['別の患者の読み込みの失敗（500）']!(server)),
      ログアウトの失敗: here(true, () => failLogout()),
      一覧へ移る: here(false, async (s) => {
        const asked = dirty()
        fireEvent.click(navButton(s.to))
        if (asked) {
          await expectLeaveDialog(where())
          discard()
        }
        await waitFor(() => expect(currentNav(), where()).toEqual([s.to]))
        expect(leaveDialog()).toBeNull()
        at = null
      }),
    }
    const all = Object.keys(ops)
    // 乱数の列に、守りたい順番（移れなかった後に、続きを書かずに移る・別の失敗を重ねる）と、どの操作も1回は通る並びを足す
    const fixed = ['一覧へ移る', '問診を開く', '書く', '理由の窓で［やめる］', '移ろうとして残る', '読み込みの失敗', 'ログアウトの失敗', '今の画面をもう一度押す', '消す', '一覧へ移る', '住所の段を開いて書く', '書く', '読み込みの失敗', '一覧へ移る', 'アレルギーの段を開く', '書く', 'ログアウトの失敗', '移ろうとして残る', '一覧へ移る']
    for (const name of [...Array.from({ length: 30 }, () => pick(all)), ...fixed]) {
      log.push(name)
      if (!(await ops[name]!())) {
        log.pop()
        continue
      }
      done.add(name)
      if (at !== null) expect((at as Scene).field().value, where()).toBe(value)
      if (dirty()) await expectAsks(where())
      else await expectNoAsk(where())
    }
    expect([...done].sort()).toEqual([...all].sort())
    expect(writes(server)).toEqual([])
  }, 90000)
})
