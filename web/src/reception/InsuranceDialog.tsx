// 受付の保険と資格確認（docs/specs/reception-insurance.md 6節。#530）。受付一覧の「選んだ行の操作の帯」から開く。
// 画面の細部（13節）は画面設計担当がまだ書いていないので、画面の共通の決まり（ui-guidelines.md）に沿って仮に作った。
// - 候補の保険は、受付の応答の患者IDで読む（画面が開いている患者の値でなく。13節の申し送り4）。応答の患者が受付の行の患者と違えば捨てる。
// - 期間外・期間の記録なしは文字で出す（色だけに頼らない）。選ぶことは止めない（REQ-207 の2）。
// - 保険を指さない「確認できなかった」は、主保険についてか公費についてかを必ず選ばせる。既定値で埋めない（13節の申し送り2）。
// - 見出しの下に、対象の患者の患者ID・氏名・生年月日・性別を出す（同じ読みの患者を見分ける。UI-3-7。#657 の画面の確認の必須 M1）。
// - 保険は番号・記号・期間まで出して見分ける。今の選択は、選んだときの版の番号で出す（#657 の画面の確認の必須 M2、HZ-145）。
// - 操作の結果の知らせ（完了・注意・誤り）は、押したボタンのすぐ下に出し、見える所まで動かす。対話はスクロールするので、
//   上端に出すと押した位置から見えず、記録できなかったのに閉じてしまう（UI-6-2・6-9、UI-4-7。#657 の画面の確認の必須 M6）。
// 許可の判断はサーバーが行う（ADR-0005）。
import { useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react'
import { ForbiddenError, NetworkError, type AccessReason } from '../patients/api'
import { useFailureText } from '../patients/env'
import { formatBirth, formatDate, sexLabels } from '../patients/format'
import { Button, Dialog, DialogActions, DialogBody, DialogPatient, formatDateOf, Mark, Notice, PatientNumber } from '../ui'
import type { EncounterRow } from './api'
import { formatTime } from './format'
import {
  eligibilityLabels,
  fetchCandidates,
  fetchEncounterInsurance,
  methodLabels,
  recordEligibilityCheck,
  selectInsurance,
  validityLabels,
  validityOn,
  verificationMethods,
  type CandidateInsurance,
  type CandidateList,
  type EncounterInsurance,
  type InsuranceKind,
  type SelectionMember,
  type Validity,
  type VerificationMethod,
} from './insuranceApi'
import styles from './InsuranceDialog.module.css'

const MAX_PUBLIC = 4

type Props = {
  row: Pick<EncounterRow, 'encounterId' | 'patientId' | 'patientNumber' | 'name' | 'nameKana' | 'birthDate' | 'age' | 'sex' | 'hasSameKana' | 'hasActiveIdentityLink'> & { readonly acceptedAt: string | null; readonly department: { readonly name: string } | null }
  /** 前の日の受付なら、その診療日（処方箋の画面から開いたとき。prescription-slips.md 17.6）。今日の受付なら null。 */
  pastServiceDate?: string | null
  /** 患者を開いたときの理由（候補の保険の読みに付ける）。受付一覧から開くときは要らない（今日の受付がある）。 */
  accessReason?: AccessReason | null
  /** 開く理由を選ばせる窓（処方箋の画面から開いたとき。枠が持つ）。開いた後に今日の受付が取消された・日付が変わったときの 403 で使う（17.6・17.13）。 */
  askReason?: () => Promise<AccessReason | null>
  /** 閉じる。changed は、選択か資格確認を書いた（一覧を読み直す）。 */
  onClose: (changed: boolean) => void
}

type Loaded = { readonly encounter: EncounterInsurance; readonly candidates: readonly CandidateInsurance[]; readonly list: Omit<CandidateList, 'patientId'> }

const emptyList: Omit<CandidateList, 'patientId'> = { insurances: [], versions: [] }

/** 期間の判定の注記。期間の記録なしは名前（periodText）に書いてあるので重ねない。 */
function validityNote(v: Validity | null): string {
  return v === null || v === 'unspecified' ? '' : `（${validityLabels[v]}）`
}

/** 送った結果が分からない失敗（通信の失敗・サーバーの障害）の知らせ（UI-6-2。#657 の画面の確認の必須 M4）。requestId は作り直していないので「二重にはならない」と書ける。 */
const unknownOutcomeTexts = {
  check: '資格確認を記録できたかどうか確かめられませんでした。入力は残っています。通信を確かめて、もう一度［資格確認を記録する］を押してください（同じ内容で送り直しても、二重にはなりません）。',
  select: '保険を選べたかどうか確かめられませんでした。選んだ内容は残っています。通信を確かめて、もう一度［この保険で受け付ける］を押してください（同じ内容で送り直しても、二重にはなりません）。',
  none: '「保険なし」にできたかどうか確かめられませんでした。通信を確かめて、もう一度［保険なしで受け付ける］を押してください（送り直しても、二重にはなりません）。',
  clear: '保険の選択を外せたかどうか確かめられませんでした。通信を確かめて、もう一度［保険の選択を外す］を押してください（送り直しても、二重にはなりません）。',
} as const

/** 通信の失敗以外の、予期しない失敗（応答の形が違う、など）の知らせ。useFailureText が「。時間をおいてもう一度試してください。」を足す。 */
const unexpectedTexts = {
  check: '資格確認を記録できたかどうか確かめられませんでした。入力は残っています',
  select: '保険を選べたかどうか確かめられませんでした。選んだ内容は残っています',
  clear: '保険の選択を外せたかどうか確かめられませんでした',
  none: '「保険なし」にできたかどうか確かめられませんでした',
} as const

/** 知らせを出す場所（押したボタン）。M6。 */
type MessageAt = 'select' | 'clear' | 'none' | 'check'

type Message = { readonly at: MessageAt; readonly kind: 'error' | 'warning' | 'done'; readonly text: string }

/** 保険を指さない「確認できなかった」の対象（種類）か、保険の件。 */
type Target = { kind: 'insurance'; insuranceId: string } | { kind: 'none'; targetKind: InsuranceKind }

const problemTexts: Record<string, string> = {
  'insurance-selection-conflict': '別の端末で先に保険が選ばれました。読み直しました。内容を確かめて、もう一度選んでください。',
  'insurance-version-stale': '保険が直されています。読み直しました。もう一度選んでください。',
  'insurance-retracted': '取り消された保険が含まれています。読み直しました。',
  'insurance-not-available': 'この患者の保険として見つかりません。読み直しました。',
  'insurance-kind-mismatch': '主保険と公費の選び方が違います。',
  'encounter-cancelled': '取り消された受付です。',
  'record-context-mismatch': '一覧の内容が古くなっています。一覧を読み直してください。',
  'request-id-reused': 'この操作は既に別の内容で記録しています。読み直しました。',
}

/**
 * 選ぶ欄の初めの値。今の選択の版のうち、候補（有効な件の今の版）にあるものだけを入れる（HZ-145。#657 のレビュー）。
 * 取り消された件・直されて古くなった版を入れると、画面に外すチェックがないまま送られ、409 を繰り返すため。
 * 古い版を同じ件の今の版に黙って置き換えることはしない（職員が見ていない内容を選んだことになるため）。外した数を返し、画面が知らせる。
 */
function startingChoice(
  members: readonly SelectionMember[],
  candidates: readonly CandidateInsurance[],
): { medical: string | null; publics: string[]; dropped: number } {
  const usable = (m: SelectionMember) => candidates.some((c) => c.versionId === m.insuranceVersionId && c.kind === m.kind)
  const medicalMember = members.find((m) => m.position === 0)
  const publicMembers = members.filter((m) => m.position > 0).sort((x, y) => x.position - y.position)
  const medical = medicalMember !== undefined && usable(medicalMember) ? medicalMember.insuranceVersionId : null
  const publics = publicMembers.filter(usable).map((m) => m.insuranceVersionId).slice(0, MAX_PUBLIC)
  return { medical, publics, dropped: members.length - (medical === null ? 0 : 1) - publics.length }
}

export function InsuranceDialog({ row, pastServiceDate = null, accessReason = null, askReason, onClose }: Props) {
  const failureText = useFailureText()
  const [loaded, setLoaded] = useState<Loaded | null>(null)
  const [loadError, setLoadError] = useState<string | null>(null)
  const [changed, setChanged] = useState(false)
  const [busy, setBusy] = useState(false)
  const [message, setMessage] = useState<Message | null>(null)
  /** 出した知らせの枠。出したら見える所まで動かす（M6）。 */
  const messageRef = useRef<HTMLDivElement>(null)
  const [medical, setMedical] = useState<string | null>(null)
  const [publics, setPublics] = useState<readonly string[]>([])
  const [selectRequest, setSelectRequest] = useState(() => crypto.randomUUID())
  const [outcome, setOutcome] = useState<'verified' | 'not_verified' | null>(null)
  const [method, setMethod] = useState<VerificationMethod | ''>('')
  const [target, setTarget] = useState<Target | null>(null)
  const [checkRequest, setCheckRequest] = useState(() => crypto.randomUUID())
  /** 今の選択のうち、候補にない（取り消された・直されて古い版になった）ため選ぶ欄に入れなかった数（HZ-145）。 */
  const [dropped, setDropped] = useState(0)

  /** 読み直しの回数（書いた後・409 の後に増やす）。 */
  const [loadCount, setLoadCount] = useState(0)
  const load = useCallback(() => setLoadCount((n) => n + 1), [])

  /** 候補の保険の読みに付ける理由。選び直したら、続く読み直しにも使う（二度聞かない）。 */
  const reasonRef = useRef(accessReason)
  const askRef = useRef(askReason)
  useEffect(() => {
    askRef.current = askReason
  })

  useEffect(() => {
    let live = true
    const read = async (): Promise<{ loaded: Loaded } | { error: string }> => {
      const e = await fetchEncounterInsurance(row.encounterId)
      if (!e.ok) return { error: '受付を読めませんでした。一覧を読み直してください。' }
      // 受付の患者が一覧の行の患者と違う応答は使わない（HZ-006・007）。
      if (e.value.patientId !== row.patientId) return { error: '一覧の内容が古くなっています。一覧を読み直してください。' }
      if (e.value.checks === null) return { loaded: { encounter: e.value, candidates: [], list: emptyList } }
      const candidatesOf = (reason: AccessReason | null) => fetchCandidates(e.value.patientId, reason)
      let c: Awaited<ReturnType<typeof candidatesOf>>
      try {
        c = await candidatesOf(reasonRef.current)
      } catch (error) {
        if (!(error instanceof ForbiddenError && error.reasonRequired) || askRef.current === undefined || !live) throw error
        const chosen = await askRef.current()
        if (chosen === null) return { error: 'この患者を開く理由を選んでいないため、保険を出していません。［読み直す］を押すと、理由を選べます。' }
        reasonRef.current = chosen
        c = await candidatesOf(chosen)
      }
      if (!c.ok) return { error: '患者の保険を読めませんでした。' }
      if (c.value.patientId !== e.value.patientId) return { error: '一覧の内容が古くなっています。一覧を読み直してください。' }
      return { loaded: { encounter: e.value, candidates: c.value.insurances, list: c.value } }
    }
    read()
      .then((r) => {
        if (!live) return
        if ('error' in r) {
          setLoadError(r.error)
          return
        }
        setLoadError(null)
        setLoaded(r.loaded)
        const start = startingChoice(r.loaded.encounter.selection?.members ?? [], r.loaded.candidates)
        setMedical(start.medical)
        setPublics(start.publics)
        setDropped(start.dropped)
      })
      .catch((error: unknown) => {
        if (!live) return
        const text = failureText(error, '保険と資格確認を読み込めませんでした')
        if (text === '') return
        setLoadError(error instanceof NetworkError ? '保険と資格確認を読み込めませんでした。通信を確かめて、［読み直す］を押してください。' : text)
      })
    return () => {
      live = false
    }
  }, [row.encounterId, row.patientId, failureText, loadCount])

  const kindText = (k: InsuranceKind) => (k === 'medical' ? '主保険' : '公費')

  /** 資格確認の記録の行の保険（件の今の版の名前。取り消された件は最後の版の番号で出し、取り消されたと書く。推奨5）。 */
  const labelOf = (insuranceId: string, k: InsuranceKind): string => {
    const active = loaded?.candidates.find((c) => c.insuranceId === insuranceId)
    if (active !== undefined) return active.label
    const last = loaded?.list.versions.find((v) => v.insuranceId === insuranceId)
    return last !== undefined ? `${last.label}（取り消された保険）` : `${kindText(k)}（取り消された保険。番号を読めません）`
  }

  /** 今の選択の行の保険。選んだときの版の番号で出す（直された後に今の番号を出すと、選んでいない番号を選んだと読めるため。M2、HZ-145）。 */
  const memberLabel = (m: SelectionMember): string =>
    loaded?.list.versions.find((v) => v.versionId === m.insuranceVersionId)?.label ?? `${kindText(m.kind)}（番号を読めません）`

  /** 直された件の今の版（何が直ったかを見比べるため。M2）。 */
  const currentOf = (m: SelectionMember): CandidateInsurance | undefined => loaded?.candidates.find((c) => c.insuranceId === m.insuranceId)

  const problemText = (type: string, fallback: string) => problemTexts[type] ?? fallback

  /** 何も選んでいない（主保険も公費も）。選ぶ操作は押せない（M3）。選択を外すのは［保険の選択を外す］だけ。 */
  const nothingChosen = medical === null && publics.length === 0
  const hasSelection = loaded !== null && loaded.encounter.selection !== null && loaded.encounter.selection.members.length > 0

  /** mode が clear・none のときは空の組を送る：今の選択を外す（設計 6.1節）／まだ選んでいない受付を「保険なし」にする（prescription-slips.md 17.6）。 */
  const submitSelection = async (mode: 'select' | 'clear' | 'none') => {
    if (loaded === null || busy) return
    if (mode === 'select' && nothingChosen) return
    setBusy(true)
    setMessage(null)
    try {
      const r = await selectInsurance(row.encounterId, {
        patientId: loaded.encounter.patientId,
        requestId: selectRequest,
        expectedSelectionId: loaded.encounter.selection?.selectionId ?? null,
        medical: mode !== 'select' ? null : medical,
        publicExpenses: mode !== 'select' ? [] : publics,
      })
      if (r.ok) {
        setSelectRequest(crypto.randomUUID())
        setChanged(true)
        const outside = r.value.members.filter((m) => m.validity === 'expired' || m.validity === 'not_yet_valid').length
        if (mode === 'clear') setMessage({ at: mode, kind: 'done', text: '保険の選択を外しました。この受付は「保険なし」になります。' })
        else if (mode === 'none') setMessage({ at: mode, kind: 'done', text: '「保険なし」にしました。この受付では保険を使いません。' })
        else setMessage({ at: mode, kind: outside > 0 ? 'warning' : 'done', text: outside > 0 ? `保険を選びました。受付の診療日に期間外の保険が ${outside} 件あります。` : '保険を選びました。' })
        load()
        return
      }
      // サーバーの障害は、書けたかどうか分からない。requestId を保ち、送り直しても二重にしない（UI-6-2。M4）。
      if (r.problem.status >= 500) {
        setMessage({ at: mode, kind: 'error', text: unknownOutcomeTexts[mode] })
        return
      }
      setSelectRequest(crypto.randomUUID())
      setMessage({ at: mode, kind: 'error', text: problemText(r.problem.type, r.problem.errors.publicExpenses ?? (mode === 'clear' ? '保険の選択を外せませんでした。内容を確かめてください。' : mode === 'none' ? '「保険なし」にできませんでした。内容を確かめてください。' : '選べませんでした。内容を確かめてください。')) })
      if (r.problem.status === 409) load()
    } catch (error) {
      const text = failureText(error, unexpectedTexts[mode])
      if (text !== '') setMessage({ at: mode, kind: 'error', text: error instanceof NetworkError ? unknownOutcomeTexts[mode] : text })
    } finally {
      setBusy(false)
    }
  }

  const checkReady = outcome !== null && target !== null && (outcome === 'not_verified' || (method !== '' && target.kind === 'insurance'))

  const submitCheck = async () => {
    if (loaded === null || busy || !checkReady || outcome === null || target === null) return
    setBusy(true)
    setMessage(null)
    try {
      const r = await recordEligibilityCheck(row.encounterId, {
        patientId: loaded.encounter.patientId,
        requestId: checkRequest,
        outcome,
        method: method === '' ? null : method,
        insuranceId: target.kind === 'insurance' ? target.insuranceId : null,
        targetKind: target.kind === 'none' ? target.targetKind : null,
      })
      if (r.ok) {
        setCheckRequest(crypto.randomUUID())
        setChanged(true)
        const notes: string[] = ['資格確認を記録しました。']
        if (r.value.insuranceValidity === 'expired' || r.value.insuranceValidity === 'not_yet_valid') {
          notes.push(`確かめた保険は、受付の診療日に${validityLabels[r.value.insuranceValidity]}です。`)
        }
        if (r.value.outcome === 'verified' && !r.value.insuranceVerificationRecorded) {
          notes.push('保険の「最後に確かめた日」は更新していません（保険の記録の権限がないため）。医事職員が保険の画面で確かめを記録してください。')
        }
        setMessage({ at: 'check', kind: notes.length > 1 ? 'warning' : 'done', text: notes.join('') })
        setOutcome(null)
        setMethod('')
        setTarget(null)
        load()
        return
      }
      if (r.problem.status >= 500) {
        setMessage({ at: 'check', kind: 'error', text: unknownOutcomeTexts.check })
        return
      }
      setCheckRequest(crypto.randomUUID())
      setMessage({ at: 'check', kind: 'error', text: problemText(r.problem.type, '資格確認を記録できませんでした。内容を確かめてください。') })
      if (r.problem.status === 409) load()
    } catch (error) {
      const text = failureText(error, unexpectedTexts.check)
      if (text !== '') setMessage({ at: 'check', kind: 'error', text: error instanceof NetworkError ? unknownOutcomeTexts.check : text })
    } finally {
      setBusy(false)
    }
  }

  // 知らせを出したら、押したボタンの下の知らせが見えるように動かす（すでに見えていれば動かさない。M6）。
  // 知らせを画面に入れたのと同じ描画の中で動かす（描画の後の効果に回すと、知らせが見えてから動くまでに間ができ、
  // 動く前に次の操作や確かめが入ることがある。#738）。
  useLayoutEffect(() => {
    const el = messageRef.current
    if (message === null || el === null || typeof el.scrollIntoView !== 'function') return
    el.scrollIntoView({ block: 'nearest' })
  }, [message])

  /** 押したボタンの下に出す知らせ（M6）。 */
  const noticeAt = (at: MessageAt) =>
    message !== null &&
    message.at === at && (
      <div ref={messageRef}>
        <Notice kind={message.kind}>{message.text}</Notice>
      </div>
    )

  const serviceDate = loaded?.encounter.serviceDate ?? ''
  const validityText = (c: CandidateInsurance) => validityNote(validityOn(c.validFrom, c.validTo, serviceDate))
  const medicals = loaded?.candidates.filter((c) => c.kind === 'medical') ?? []
  const publicCandidates = loaded?.candidates.filter((c) => c.kind === 'public_expense') ?? []
  const viewOnly = loaded !== null && loaded.encounter.checks === null

  return (
    <Dialog title="保険と資格確認" onCancel={() => onClose(changed)}>
      <DialogPatient
        name={row.name}
        nameKana={row.nameKana}
        patientNumber={<PatientNumber value={row.patientNumber} />}
        birth={formatBirth(row.birthDate, row.age)}
        sex={sexLabels[row.sex]}
        marks={
          <>
            {row.hasSameKana && <Mark kind="identity">同じ読みの患者あり</Mark>}
            {row.hasActiveIdentityLink && <Mark kind="identity">同一人物の疑い</Mark>}
          </>
        }
      />
      <p>
        {pastServiceDate === null ? (
          <>本日 {row.acceptedAt !== null && formatTime(row.acceptedAt)} 受付</>
        ) : (
          <>
            <strong>{formatDate(pastServiceDate)}</strong> {row.acceptedAt !== null && formatTime(row.acceptedAt)} 受付（本日の受付ではありません）
          </>
        )}
        {row.department !== null && <>　{row.department.name}</>}
      </p>
      {loadError !== null && (
        <Notice kind="error">
          {loadError}{' '}
          <Button onClick={load} disabled={busy}>
            読み直す
          </Button>
        </Notice>
      )}
      {loaded === null && loadError === null && <p>読み込んでいます…</p>}
      {loaded !== null && (
        <>
          <p>
            {loaded.encounter.eligibility !== null ? eligibilityLabels[loaded.encounter.eligibility] : '資格確認：（読めません）'}　診療日 {formatDate(serviceDate)}
          </p>
          {viewOnly && <p className={styles.hint}>保険の記録を見る権限がないため、選んだ保険と資格確認の記録は出していません。</p>}
          {!viewOnly && (
            <DialogBody label="保険の選択と資格確認">
              <div className={styles.content}>
              <section aria-label="今の選択">
                <h3>この受付で使う保険（今の選択）</h3>
                {loaded.encounter.selection === null ? (
                  <>
                    <p>保険はまだ選ばれていません。</p>
                    <div className={styles.row}>
                      <Button onClick={() => void submitSelection('none')} disabled={busy || !nothingChosen} aria-describedby={nothingChosen ? undefined : 'insurance-none-hint'}>
                        保険なしで受け付ける
                      </Button>
                      {!nothingChosen && (
                        <span id="insurance-none-hint" className={styles.hint}>
                          下で保険を選んでいる間は押せません。
                        </span>
                      )}
                    </div>
                  </>
                ) : loaded.encounter.selection.members.length === 0 ? (
                  <p>保険なし（この受付では保険を使いません）</p>
                ) : (
                  <ul>
                    {loaded.encounter.selection.members.map((m) => {
                      const now = currentOf(m)
                      return (
                        <li key={m.position}>
                          {memberLabel(m)}
                          {validityNote(m.validity)}
                          {m.insuranceRetracted === true && <strong>　要確認：この保険は取り消されました。選び直してください。</strong>}
                          {m.insuranceRetracted !== true && m.isCurrentVersion === false && (
                            <strong>
                              　要確認：選んだ後に保険が直されました。今の内容は「{now !== undefined ? now.label : '読めません'}」です。見比べて、選び直してください。
                            </strong>
                          )}
                        </li>
                      )
                    })}
                  </ul>
                )}
                {hasSelection && (
                  <div className={styles.row}>
                    <Button onClick={() => void submitSelection('clear')} disabled={busy}>
                      保険の選択を外す
                    </Button>
                  </div>
                )}
                {noticeAt('clear')}
                {noticeAt('none')}
              </section>
              <section aria-label="保険を選ぶ">
                <h3>保険を選ぶ</h3>
                {dropped > 0 && (
                  <p className={styles.hint} role="note">
                    今の選択のうち、取り消された保険・選んだ後に直された保険（{dropped} 件）は、選ぶ欄に入れていません。内容を確かめて選び直し、「この保険で受け付ける」を押してください。
                  </p>
                )}
                {loaded.candidates.length === 0 && <p>この患者の保険は記録されていません。保険は患者の画面で記録します。</p>}
                <fieldset className={styles.choices}>
                  <legend>主保険（1つまで）</legend>
                  <label>
                    <input type="radio" name="medical" checked={medical === null} onChange={() => setMedical(null)} disabled={busy} /> 選ばない
                  </label>
                  {medicals.map((c) => (
                    <label key={c.versionId}>
                      <input type="radio" name="medical" checked={medical === c.versionId} onChange={() => setMedical(c.versionId)} disabled={busy} /> {c.label}
                      {validityText(c)}
                    </label>
                  ))}
                </fieldset>
                <fieldset className={styles.choices}>
                  <legend>公費（{MAX_PUBLIC}つまで。選んだ順に並びます）</legend>
                  {publicCandidates.length === 0 && <p className={styles.hint}>公費は記録されていません。</p>}
                  {publicCandidates.map((c) => {
                    const on = publics.includes(c.versionId)
                    return (
                      <label key={c.versionId}>
                        <input
                          type="checkbox"
                          checked={on}
                          disabled={busy || (!on && publics.length >= MAX_PUBLIC)}
                          onChange={() => setPublics(on ? publics.filter((p) => p !== c.versionId) : [...publics, c.versionId])}
                        />{' '}
                        {c.label}
                        {validityText(c)}
                      </label>
                    )
                  })}
                </fieldset>
                <div className={styles.row}>
                  <Button onClick={() => void submitSelection('select')} disabled={busy || nothingChosen} aria-describedby={nothingChosen ? 'insurance-choose-hint' : undefined}>
                    この保険で受け付ける
                  </Button>
                  {nothingChosen && (
                    <span id="insurance-choose-hint" className={styles.hint}>
                      主保険か公費を1つ以上選ぶと押せます。{hasSelection ? '今の選択を外すときは［保険の選択を外す］を押してください。' : ''}
                    </span>
                  )}
                </div>
                {noticeAt('select')}
              </section>
              {pastServiceDate !== null ? (
                <p>資格確認は、受付の日だけここで記録できます。今日確かめた結果は、患者の保険の画面で記録してください。</p>
              ) : (
              <section aria-label="資格確認を記録する">
                <h3>資格確認を記録する</h3>
                <fieldset>
                  <legend>結果</legend>
                  <label>
                    <input type="radio" name="outcome" checked={outcome === 'verified'} onChange={() => setOutcome('verified')} disabled={busy} /> 確認できた
                  </label>
                  <label>
                    <input type="radio" name="outcome" checked={outcome === 'not_verified'} onChange={() => setOutcome('not_verified')} disabled={busy} /> 確認できなかった
                  </label>
                </fieldset>
                <fieldset>
                  <legend>方法{outcome === 'not_verified' ? '（試みた方法。なければ「なし」）' : ''}</legend>
                  {outcome === 'not_verified' && (
                    <label>
                      <input type="radio" name="method" checked={method === ''} onChange={() => setMethod('')} disabled={busy} /> なし
                    </label>
                  )}
                  {verificationMethods.map((m) => (
                    <label key={m}>
                      <input type="radio" name="method" checked={method === m} onChange={() => setMethod(m)} disabled={busy} /> {methodLabels[m]}
                    </label>
                  ))}
                </fieldset>
                <fieldset className={styles.choices}>
                  <legend>どの保険について</legend>
                  {loaded.candidates.map((c) => (
                    <label key={c.insuranceId}>
                      <input
                        type="radio"
                        name="target"
                        checked={target?.kind === 'insurance' && target.insuranceId === c.insuranceId}
                        onChange={() => setTarget({ kind: 'insurance', insuranceId: c.insuranceId })}
                        disabled={busy}
                      />{' '}
                      {c.label}
                      {validityText(c)}
                    </label>
                  ))}
                  {outcome !== 'verified' && (
                    <>
                      <label>
                        <input
                          type="radio"
                          name="target"
                          checked={target?.kind === 'none' && target.targetKind === 'medical'}
                          onChange={() => setTarget({ kind: 'none', targetKind: 'medical' })}
                          disabled={busy}
                        />{' '}
                        記録のない主保険について（保険証を持ってこなかったなど）
                      </label>
                      <label>
                        <input
                          type="radio"
                          name="target"
                          checked={target?.kind === 'none' && target.targetKind === 'public_expense'}
                          onChange={() => setTarget({ kind: 'none', targetKind: 'public_expense' })}
                          disabled={busy}
                        />{' '}
                        記録のない公費について（受給者証を持ってこなかったなど）
                      </label>
                    </>
                  )}
                </fieldset>
                {outcome === 'verified' && target?.kind === 'none' && <p className={styles.hint}>確認できたときは、確かめた保険を選んでください。</p>}
                <div className={styles.row}>
                  <Button onClick={() => void submitCheck()} disabled={busy || !checkReady}>
                    資格確認を記録する
                  </Button>
                </div>
                {noticeAt('check')}
              </section>
              )}
              {loaded.encounter.checks !== null && loaded.encounter.checks.length > 0 && (
                <section aria-label="資格確認の記録">
                  <h3>この受付の資格確認の記録</h3>
                  <ul>
                    {loaded.encounter.checks.map((c) => (
                      <li key={c.checkId}>
                        {pastServiceDate !== null && `${formatDateOf(c.checkedAt)} `}
                        {formatTime(c.checkedAt)}　{c.outcome === 'verified' ? '確認できた' : '確認できなかった'}　{c.method !== null ? methodLabels[c.method] : '方法なし'}
                        {'　'}
                        {c.insuranceId !== null ? labelOf(c.insuranceId, c.targetKind) : c.targetKind === 'medical' ? '記録のない主保険' : '記録のない公費'}　{c.checkedBy ?? '（名前のない職員）'}
                      </li>
                    ))}
                  </ul>
                </section>
              )}
              </div>
            </DialogBody>
          )}
        </>
      )}
      <DialogActions
        cancel={
          <Button onClick={() => onClose(changed)} disabled={busy}>
            閉じる
          </Button>
        }
        action={null}
      />
    </Dialog>
  )
}
