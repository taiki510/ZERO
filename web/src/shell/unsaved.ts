// 失うと困る入力があるか（docs/specs/web-shell.md 2.2。#1363、UI-3-8・UI-6-3、HZ-110）。
// 画面の中の移動を止める確かめ（Workspace の guard）と、再読み込み・閉じる・戻るのブラウザの確かめが、同じ1つの答えを使う。
// 入力のある画面を足したら、ここに足す（片方だけ直して、もう片方で黙って消えないように）。
import { createContext, useContext, useLayoutEffect } from 'react'

/** 枠が知っている、画面ごとの入力の印。 */
export type InputMarks = {
  readonly view: string
  readonly hasPatient: boolean
  readonly exam: boolean
  readonly document: boolean
  readonly nutrition: boolean
  /** 患者の登録。unknown は、登録できたか分からない送信がある。 */
  readonly register: 'none' | 'input' | 'unknown'
  readonly history: boolean
  readonly questionnaire: boolean
  readonly followUp: boolean
  readonly templates: boolean
  readonly questionnaireItems: boolean
  readonly measurementItems: boolean
  /** 文書の設定（様式・渡し方・見直しの月数）。 */
  readonly documentSettings: boolean
  /** 職員の管理（窓の理由・本人確認の方法・登録の欄）。 */
  readonly staff: boolean
  readonly preinterview: boolean
  /** 患者の基本情報の画面の入力（直す・受付・予約の段）。 */
  readonly patient: boolean
  /** 保険・資格確認の入力。段の入力は、同じ患者のまま別の画面へ移っても残る。 */
  readonly insurance: boolean
}

export type UnsavedKind = 'exam' | 'document' | 'nutrition' | 'registerUnknown' | 'register' | 'history' | 'questionnaire' | 'followUp' | 'settings' | 'measurementItems' | 'preinterview' | 'patient'

/** 職員の管理の、入力のある画面。 */
const staffViews: readonly string[] = ['staffList', 'staffDetail', 'staffRegister', 'staffChanges']

/** 離れると失われる入力。どれか1つでもあれば、離れる前に確かめる。 */
export function unsavedInputs(m: InputMarks): ReadonlySet<UnsavedKind> {
  const found: readonly (readonly [UnsavedKind, boolean])[] = [
    ['exam', m.view === 'exam' && m.exam],
    ['document', m.view === 'documentWrite' && m.document],
    ['nutrition', m.view === 'nutritionRecord' && m.nutrition],
    ['registerUnknown', m.register === 'unknown'],
    ['register', m.register === 'input'],
    ['history', m.view === 'history' && m.history && m.hasPatient],
    ['questionnaire', m.view === 'questionnaire' && m.questionnaire && m.hasPatient],
    ['followUp', m.view === 'labFollowUps' && m.followUp && m.hasPatient],
    ['settings', ((m.view === 'recordTemplates' || m.view === 'facilityTemplates') && m.templates) || (m.view === 'questionnaireItems' && m.questionnaireItems) || (m.view === 'documentSettings' && m.documentSettings) || (staffViews.includes(m.view) && m.staff)],
    ['measurementItems', m.view === 'measurementItems' && m.measurementItems],
    ['preinterview', m.view === 'preinterview' && m.preinterview && m.hasPatient],
    ['patient', (m.patient || m.insurance) && m.hasPatient],
  ]
  return new Set(found.filter(([, on]) => on).map(([kind]) => kind))
}

/** 窓の中の入力を枠に知らせる口。返した関数で、入力がなくなったことを伝える。 */
export type HoldUnsaved = () => () => void

export const UnsavedContext = createContext<HoldUnsaved>(() => () => undefined)

/**
 * 窓の中の、閉じる前に確かめる入力（予診の訂正の窓、テンプレートの窓）を枠に知らせる。窓が消えたら、知らせも消える。
 * 窓が出ている間は画面の中の移動を押せないので、使うのはブラウザの確かめだけ。
 */
export function useUnsavedInput(unsaved: boolean): void {
  const hold = useContext(UnsavedContext)
  useLayoutEffect(() => (unsaved ? hold() : undefined), [unsaved, hold])
}

/**
 * 再読み込み・タブを閉じる・戻るの前に、ブラウザの確かめを出す。文と最初のフォーカスはブラウザが決める。
 * 入力がある間だけ登録する（読んだだけの再読み込みで毎回出すと、読まずに押す癖がつく。UI-5-8）。
 * 業務画面の中だけで使う。業務画面が消えると外れ、ロック・ログアウト・失効・利用者の切り替えを止めない。
 */
export function useBrowserLeavePrompt(unsaved: boolean): void {
  useLayoutEffect(() => {
    if (!unsaved) return undefined
    const stop = (e: BeforeUnloadEvent) => e.preventDefault()
    window.addEventListener('beforeunload', stop)
    return () => window.removeEventListener('beforeunload', stop)
  }, [unsaved])
}
