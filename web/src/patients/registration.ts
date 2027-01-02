// 登録の画面の状態と、送る前の検査（docs/specs/patients-ui.md 4.2〜4.4節）。
import type { Candidate, Demographics, PatientId, Registered } from './api'
import { normalizeKana, parseBirthDate, type Sex } from './format'

export type RegForm = {
  name: string
  nameKana: string
  birth: string
  sex: Sex | ''
  postalCode: string
  address: string
  phone: string
}

export type RegPhase = 'input' | 'sending' | 'candidates' | 'unknown' | 'reused'

export type RegState = {
  requestId: string
  form: RegForm
  phase: RegPhase
  errors: Record<string, string>
  formError: string | null
  candidates: readonly Candidate[]
  truncated: boolean
  shownIds: readonly PatientId[]
  addedIds: readonly PatientId[]
  checkedDifferent: readonly PatientId[]
  reused: Registered | null
  early: string | null
  earlyKey: string
  /** 最後に送った要求が「別人として登録する」だったか（結果が分からないとき、同じ内容で送り直すため）。 */
  lastDecision: boolean
  /** 最後に送った時刻（まだ送っていなければ null）。離れた後の結果の知らせで、どの登録かを名指しする。 */
  sentAt: string | null
  /** この識別子の前の送信の結果が分かっていない（既に登録されていることがある）。 */
  mayBeRegistered: boolean
  /**
   * 新しい患者の登録の止まり（患者番号の門。#1643、patients-ui.md 4.4節の4）。opened は画面を開いたときに分かった、sent は送って断られた（登録していない）。
   */
  stopped: 'opened' | 'sent' | null
}

export function newRegState(): RegState {
  return {
    requestId: crypto.randomUUID(),
    form: { name: '', nameKana: '', birth: '', sex: '', postalCode: '', address: '', phone: '' },
    phase: 'input',
    errors: {},
    formError: null,
    candidates: [],
    truncated: false,
    shownIds: [],
    addedIds: [],
    checkedDifferent: [],
    reused: null,
    early: null,
    earlyKey: '',
    lastDecision: false,
    sentAt: null,
    mayBeRegistered: false,
    stopped: null,
  }
}

export function hasInput(state: RegState): boolean {
  return Object.values(state.form).some((v) => v.trim() !== '')
}

export const fieldOrder = ['name', 'nameKana', 'birthDate', 'sex', 'postalCode', 'address', 'phone'] as const

const blank = (v: string) => (v.trim() === '' ? null : v.trim())

/** 送る前の画面の検査（4.2節）。誤りがなければ送る本文を返す。最後の判定はサーバー。 */
export function validateForm(form: RegForm): { errors: Record<string, string>; body: Demographics | null } {
  const errors: Record<string, string> = {}
  if (form.name.trim() === '') errors.name = '氏名を入れてください'
  const kana = normalizeKana(form.nameKana)
  if (kana.value === '') errors.nameKana = 'カナを入れてください'
  else if (kana.invalid !== '') errors.nameKana = `カナには全角カタカナと空白だけを入れてください（入っている文字：${kana.invalid}）`
  const birth = parseBirthDate(form.birth)
  if (birth.kind === 'empty') errors.birthDate = '生年月日を入れてください'
  if (birth.kind === 'error') errors.birthDate = birth.message
  if (form.sex === '') errors.sex = '性別を選んでください'
  if (form.postalCode.trim() !== '' && !/^\d{7}$/.test(form.postalCode.normalize('NFKC').replace(/[\s\-‐−ー]/g, ''))) {
    errors.postalCode = '郵便番号は7桁の数字で入れてください'
  }
  if (Object.keys(errors).length > 0 || birth.kind !== 'ok' || form.sex === '') return { errors, body: null }
  return {
    errors,
    body: {
      name: form.name.trim(),
      nameKana: kana.value,
      birthDate: birth.iso,
      sex: form.sex,
      postalCode: blank(form.postalCode),
      address: blank(form.address),
      phone: blank(form.phone),
    },
  }
}

