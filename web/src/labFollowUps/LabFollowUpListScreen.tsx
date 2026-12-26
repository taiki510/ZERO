// 対応待ちの一覧（LF1）と、結び付けの取消の知らせ（docs/specs/lab-result-followups.md 13.2・13.3・13.8・13.9。見本 design/mocks/lf-list.html・lf-notices.html・lf-dialogs.html の3）。
// 患者を開かずに気づくための画面。器は一覧の型（未確認の結果の一覧 LabPendingScreen と同じ）：①見出しの行 ②範囲 ③知らせ ④一覧 ⑤選んだ行の帯。
// - 行と知らせの患者は、応答の行の中の組のまま出す（ほかの行と組み替えない。FS-4・HZ-010）。選んだ行は指示の ID で持ち、読み直しで消えたら選びを外す。
// - ［患者を開いて対応する］は患者を開く口を通し、選んだ指示の詳細（LF2）を出す（HZ-006・HZ-570。開く処理は枠が持つ）。
// - 一覧と帯からは何も記録しない（13.2）。書き込むのは、取消の知らせを確かめたと記録する窓だけ。送る患者と指示は知らせのもの（開いている患者ではない）。
import { Fragment, useCallback, useContext, useEffect, useRef, useState, type RefObject } from 'react'
import { rolesText } from '../auth/roles'
import { UnauthorizedError } from '../auth/session'
import { itemsText } from '../labResults/labText'
import { ForbiddenError, NetworkError, type IdentityRow, type PatientId } from '../patients/api'
import { identityText, PatientsEnvContext } from '../patients/env'
import { formatBirth, sexLabels } from '../patients/format'
import { RowIdentityMarks } from '../patients/RowIdentityMarks'
import {
  Button,
  Dialog,
  DialogActions,
  DialogBody,
  DialogPatient,
  formatDate,
  formatDateTime,
  formatPatientNumber,
  formatTime,
  Mark,
  Notice,
  PatientNumber,
  StateLabel,
  Table,
  TextArea,
  ZeroLook,
  type Column,
} from '../ui'
import { ackUnlink, type UnlinkAckedBy } from './api'
import { getFollowUpCount, getFollowUpList, type FollowUpCount, type FollowUpList, type FollowUpNotice, type FollowUpQuery, type FollowUpRow, type FollowUpStaff, type NoticeRecord } from './listApi'
import styles from './LabFollowUpListScreen.module.css'
import { doubtMark, doubtNext } from './specimenDoubt'
import { alreadyAckedText, followUpStateKind, followUpStateText, lostNoteText, METHOD_TEXT, RESULT_TEXT, toldText } from './state'

/** 範囲（13.3 の2）。role は自分の職種の開いているもの、instructed は自分が指示した（医師だけ）、closed は自分の職種の閉じたもの。 */
export type LabFollowUpScope = 'role' | 'instructed' | 'notices' | 'closed'

export type OpenLabFollowUp = { patientId: PatientId; identity: string; name: string; followUpId: string }

type Props = {
  /** 職員の職種（範囲の名前と「自分が指示した」を出すかに使う。許可の判断はサーバー）。 */
  roles: readonly string[]
  initialScope: LabFollowUpScope
  onScopeChange: (scope: LabFollowUpScope) => void
  /** 行・知らせから、患者を開いてその指示の詳細を出す。 */
  onOpen: (target: OpenLabFollowUp) => void
  /** 一覧と一緒に読んだ件数（読めなければ 'error'）。左の列にも同じ数を出し、範囲の件数と食い違わせない。 */
  onCounts: (counts: FollowUpCount | 'error') => void
}

/** どの読みの答えか。範囲を変えた後に、前の範囲の行を出さない。知らせは開いているものの一覧に付いてくる。 */
const queryOf = (scope: LabFollowUpScope): FollowUpQuery => ({ scope: scope === 'instructed' ? 'instructed' : 'role', include: scope === 'closed' ? 'closed' : 'open' })
const sameQuery = (a: FollowUpQuery, b: FollowUpQuery) => a.scope === b.scope && a.include === b.include

type Loaded = { query: FollowUpQuery; list: FollowUpList; at: Date }

const failedText = '対応待ちを読み込めませんでした。通信を確かめて、［一覧を読み直す］を押してください。'
const deniedText = 'この画面を使う権限がありません。必要なら管理者に頼んでください。'

/** 月日と時刻（一覧の2段目。年は省く。見本のとおり）。 */
const shortDateTime = (at: string) => formatDateTime(at).slice(5)

/** 職員の表示：氏名と、その操作をした時点の職種（7.1）。職種が分からなければ氏名だけ。 */
function staffText(s: FollowUpStaff | null): string {
  const name = s?.displayName ?? '不明な職員'
  return s !== null && s.roles.length > 0 ? `${name}（${rolesText(s.roles)}）` : name
}

/** 知らせの文に出す患者。 */
const whoText = (who: IdentityRow) => `${who.name}（患者ID ${formatPatientNumber(who.patientNumber)}）`

/** 患者の組の1行（患者ID・氏名（カナ）・生年月日（満年齢）・性別と、取り違えの印）。 */
function WhoLine({ who }: { who: IdentityRow }) {
  return (
    <>
      <span>
        患者ID <PatientNumber value={who.patientNumber} />
      </span>{' '}
      <span>{who.name}</span>（{who.nameKana}） <span className={styles.nowrap}>{formatBirth(who.birthDate, who.age)}</span> <span>{sexLabels[who.sex]}</span> <RowIdentityMarks row={who} />
    </>
  )
}

/** 確かめの印。next は、印の下に出す、次にすることの1行。 */
type Check = { readonly text: string; readonly next: string | null }

/**
 * 確かめの印（13.5 の下の表）。当てはまるものすべてを、取り違えの疑いから順に（13.6 の優先の順）。帯には先頭の1つを出す。
 * 取り違えの疑いもある行では、同じ検体の取消の次の1行を出さない（「伝えないでください」と「伝えてよいか確かめる」を並べない）。
 */
function checksOf(row: FollowUpRow, physician: boolean): Check[] {
  const blocked = row.blockedCorrection
  const suspect = blocked?.identitySuspect === true
  const plain = (text: string): Check => ({ text, next: null })
  return [
    ...(suspect ? [plain('検体の取り違えの疑い')] : []),
    ...(row.specimenDoubt !== null ? [{ text: doubtMark(row.specimenDoubt), next: suspect ? null : doubtNext(row.specimenDoubt, row.state, physician) }] : []),
    ...(blocked !== null ? [plain(`取り込めていない訂正あり${blocked.acknowledged ? '（見たと記録済み）' : ''}`)] : []),
    ...(row.corrected ? [plain('結果が訂正された')] : []),
    ...(row.awaitsReview ? [plain('医師が訂正後の値をまだ確認していません')] : []),
  ]
}

const checkText = (c: Check) => (c.next === null ? c.text : `${c.text} ${c.next}`)

/** 状態の2段目（13.5 の表）。 */
function stateDetail(row: FollowUpRow): string | null {
  switch (row.state) {
    case 'unreached':
      return row.lastAttempt === null ? `${row.attemptCount}回` : `${row.attemptCount}回・最後 ${shortDateTime(row.lastAttempt.occurredAt)} ${RESULT_TEXT[row.lastAttempt.result ?? ''] ?? '結果は不明'}`
    case 'completed':
      if (row.unlinkedAt !== null) return `取消 ${shortDateTime(row.unlinkedAt)}`
      return row.completion === null ? null : `${toldText(row.completion.method)}${row.completion.occurredAt !== null ? ` ${shortDateTime(row.completion.occurredAt)}` : ''}`
    case 'stopped_by_unlink':
      return row.attemptCount === 0 ? '連絡の記録なし' : `連絡の記録 ${row.attemptCount}件`
    default:
      return null
  }
}

/** 列。確かめの印の次の1行だけが、医師とほかの担当で違う。 */
const columnsFor = (physician: boolean): Column<FollowUpRow>[] => [
  { key: 'patientNumber', header: '患者ID', noWrap: true, sticky: true, cell: (r) => <PatientNumber value={r.patientNumber} /> },
  {
    key: 'name',
    header: '氏名（カナ）',
    sticky: true,
    cell: (r) => (
      <span className={styles.stack}>
        <span className={styles.nowrap}>{r.name}</span>
        <span className={`${styles.nowrap} ${styles.sub}`}>{r.nameKana}</span>
        <RowIdentityMarks row={r} />
      </span>
    ),
  },
  { key: 'birth', header: '生年月日', noWrap: true, cell: (r) => formatBirth(r.birthDate) },
  { key: 'sex', header: '性別', noWrap: true, cell: (r) => sexLabels[r.sex] },
  {
    key: 'kind',
    header: '対応',
    cell: (r) => (
      <span className={`${styles.stack} ${styles.kind}`}>
        <span>{r.kindName}</span>
        <span className={styles.memo}>{r.memo ?? '（メモなし）'}</span>
      </span>
    ),
  },
  {
    key: 'result',
    header: '結果',
    cell: (r) => (
      <span className={`${styles.stack} ${styles.result}`}>
        <span className={styles.nowrap}>{r.collectedOn === null ? '採取日は不明' : `${formatDate(r.collectedOn).slice(5)} 採取`}</span>
        <span className={styles.second}>{itemsText(r.itemNames)}</span>
      </span>
    ),
  },
  {
    key: 'instructed',
    header: '指示',
    cell: (r) => (
      <span className={`${styles.stack} ${styles.instructed}`}>
        <span>{r.instructedBy?.displayName ?? '不明な職員'}</span>
        <span className={`${styles.nowrap} ${styles.second}`}>{shortDateTime(r.instructedAt)}</span>
      </span>
    ),
  },
  {
    key: 'state',
    header: '状態',
    cell: (r) => {
      const detail = stateDetail(r)
      return (
        <span className={`${styles.stack} ${styles.state}`}>
          <StateLabel kind={followUpStateKind(r.state)}>{followUpStateText(r.state, r.unlinkedAt !== null)}</StateLabel>
          {detail !== null && <span className={styles.second}>{detail}</span>}
        </span>
      )
    },
  },
  {
    key: 'checks',
    header: '確かめ',
    cell: (r) => {
      const checks = checksOf(r, physician)
      return (
        <span className={`${styles.stack} ${styles.marks}`}>
          {checks.length === 0 ? (
            <span className={styles.sub}>印なし</span>
          ) : (
            checks.map((c) => (
              <Fragment key={c.text}>
                <Mark kind="caution">{c.text}</Mark>
                {c.next !== null && <span className={styles.second}>{c.next}</span>}
              </Fragment>
            ))
          )}
        </span>
      )
    },
  },
]
const staffColumns = columnsFor(false)
const physicianColumns = columnsFor(true)

export function LabFollowUpListScreen({ roles, initialScope, onScopeChange, onOpen, onCounts }: Props) {
  const env = useContext(PatientsEnvContext)
  const [scope, setScope] = useState<LabFollowUpScope>(initialScope)
  const [data, setData] = useState<Loaded | null>(null)
  /** 7.3a の件数。null はまだ読んでいない、'error' は読めなかった（0件と見分ける。UI-6-10）。 */
  const [counts, setCounts] = useState<FollowUpCount | 'error' | null>(null)
  const [busy, setBusy] = useState(true)
  const [failure, setFailure] = useState<'failed' | 'denied' | null>(null)
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const [message, setMessage] = useState<{ kind: 'done' | 'warning'; text: string } | null>(null)
  /** 確かめの窓を開いている知らせ。n は開くたびに変え、窓（メモ・要求の ID）を作り直す（前の知らせのメモを持ち越さない。HZ-572）。 */
  const [target, setTarget] = useState<{ notice: FollowUpNotice; n: number } | null>(null)
  const generation = useRef(0)
  const selectedRef = useRef<string | null>(null)
  useEffect(() => {
    selectedRef.current = selectedId
  }, [selectedId])

  const physician = roles.includes('physician')
  const headingRef = useRef<HTMLHeadingElement>(null)
  const noticesButtonRef = useRef<HTMLButtonElement>(null)
  const listRef = useRef<HTMLDivElement>(null)
  /**
   * 窓を閉じた後のフォーカス（13.8・UI-7-6）。記録した知らせは［確かめたと記録する］ごと消えるので、フォーカスがページの外（body）に落ちる。
   * 落ちていたら、その知らせの次（なければ最後）の知らせの同じ操作へ、知らせが残っていなければ見出しへ移す。
   * 失敗の後に［やめる］で閉じたときは、閉じた時点では元のボタンがあり、その後の読み直しで消えることがある。求めは読み直しが終わるまで残す。
   */
  const refocusAt = useRef<number | null>(null)
  const [closed, setClosed] = useState(0)
  useEffect(() => {
    const at = refocusAt.current
    if (at === null || target !== null) return
    if (!busy) refocusAt.current = null
    if (document.activeElement !== null && document.activeElement !== document.body) return
    const buttons = Array.from(listRef.current?.querySelectorAll<HTMLButtonElement>('button[data-ack]') ?? [])
    ;(buttons[Math.min(at, buttons.length - 1)] ?? headingRef.current)?.focus()
  }, [closed, target, busy, data])
  /**
   * 記録できたか分からないまま窓を閉じた知らせ（指示の ID ごと。2件続けて分からなくなっても、両方を覚えておく）。
   * 知らせの範囲を読めたときにだけ外し、消えていたものは、記録されていたことを患者ごとに伝える（黙って消さない。PR #1047 の R4・R5・R7）。
   * 読み直しの失敗・範囲の切り替えでは外さない。
   */
  const unsure = useRef(new Map<string, FollowUpNotice>())

  /** 読む（範囲の切り替え・読み直し）。後から頼んだ読みだけを当てる（遅れて届いた前の範囲の行を出さない）。 */
  const load = useCallback(
    async (next: LabFollowUpScope) => {
      const mine = ++generation.current
      const query = queryOf(next)
      setBusy(true)
      const countRead = getFollowUpCount().then(
        (r) => (r.ok ? r.value : 'error' as const),
        () => 'error' as const,
      )
      try {
        const [result, count] = await Promise.all([getFollowUpList(query), countRead])
        if (mine !== generation.current) return
        setCounts(count)
        onCounts(count)
        if (!result.ok) {
          setFailure('failed')
          return
        }
        setFailure(null)
        setData({ query, list: result.value, at: new Date() })
        if (next === 'notices' && unsure.current.size > 0) {
          const gone = [...unsure.current.values()].filter((left) => !result.value.notices.some((n) => n.followUpId === left.followUpId))
          unsure.current.clear()
          if (gone.length > 0) setMessage({ kind: 'warning', text: `${alreadyAckedText.unknown}：${gone.map(whoText).join('、')}。${lostNoteText('unknown')}` })
        }
        const selected = selectedRef.current
        if (next !== 'notices' && selected !== null && !result.value.items.some((r) => r.followUpId === selected)) {
          setSelectedId(null)
          setMessage({ kind: 'warning', text: '選んだ行は、読み直しで一覧から消えました。' })
        }
      } catch (e) {
        if (mine !== generation.current) return
        if (e instanceof ForbiddenError) {
          // 権限がない・ロックされた：前に読んだ患者の行も残さない（13.9）。セッションは枠が問い直す（UI-6-6）
          setData(null)
          setSelectedId(null)
          setFailure('denied')
          env.onForbidden()
          return
        }
        if (e instanceof UnauthorizedError) env.onUnauthorized()
        setFailure('failed')
      } finally {
        if (mine === generation.current) setBusy(false)
      }
    },
    [env, onCounts],
  )

  useEffect(() => {
    const gen = generation
    void (async () => {
      await load(scope)
    })()
    return () => {
      gen.current++
    }
  }, [load, scope])

  const choose = (next: LabFollowUpScope) => {
    if (next === scope) return
    setMessage(null)
    setSelectedId(null)
    refocusAt.current = null
    setScope(next)
    onScopeChange(next)
  }

  const reread = () => void load(scope)

  const loaded = data !== null && sameQuery(data.query, queryOf(scope)) ? data : null
  const list = loaded?.list ?? null
  const items = list?.items ?? []
  const selected = items.find((r) => r.followUpId === selectedId) ?? null
  // 患者に伝えていた知らせを先に、中止になった知らせを後に（13.3 の8）
  const told = list?.notices.filter((n) => n.contactedPatient) ?? []
  const stopped = list?.notices.filter((n) => !n.contactedPatient) ?? []
  const notices = [...told, ...stopped]
  // 一覧の上の1行は、どの範囲でも 7.3a の unlinkNotices で出す（範囲の［知らせ（N件）］・開いた先と同じ数）。一覧の応答に付いてくる知らせでは数えない：
  // 「自分が指示した」には自分が指示した知らせ（ほかの職種の担当を含む）が付き、「閉じたもの」には付かない（13.3 の3・HZ-572）
  const noticeCount = counts === 'error' ? 'error' : (counts?.unlinkNotices ?? 0)
  const showsNoticeLine = scope !== 'notices' && noticeCount !== 0 && failure !== 'denied'

  const roleName = rolesText(roles.filter((r) => r === 'physician' || r === 'nurse' || r === 'clerk'))
  const countLabel = (of: 'role' | 'instructed' | 'unlinkNotices') => (counts === null ? '' : counts === 'error' ? '（件数を読み込めません）' : `（${counts[of]}件）`)
  const scopes: { scope: LabFollowUpScope; label: string }[] = [
    { scope: 'role', label: `${roleName}の対応待ち${countLabel('role')}` },
    ...(physician ? [{ scope: 'instructed' as const, label: `自分が指示した${countLabel('instructed')}` }] : []),
    { scope: 'notices', label: `知らせ${countLabel('unlinkNotices')}` },
    { scope: 'closed', label: '閉じたもの' },
  ]
  const emptyText: Record<Exclude<LabFollowUpScope, 'notices'>, string> = {
    role: `${roleName}の対応待ちはありません（絞り込み：開いているもの）。`,
    instructed: '自分が指示した対応はありません（絞り込み：開いているもの）。',
    closed: `${roleName}の対応はありません（絞り込み：閉じたもの）。`,
  }

  /** 見出しの件数（13.3 の1）。行から数え直さず API の件数を出す。0件の項目は出さない。 */
  const headText = (l: FollowUpList) => {
    if (scope === 'notices') return `知らせ ${l.notices.length}件${told.length > 0 ? `（うち患者に伝えていた ${told.length}件）` : ''}`
    const checks = [
      ...(l.specimenDoubtCount > 0 ? [`検体の確かめ待ち ${l.specimenDoubtCount}件`] : []),
      ...(l.correctionMarkCount > 0 ? [`結果が訂正された ${l.correctionMarkCount}件`] : []),
      ...(l.blockedCorrectionCount > 0 ? [`取り込めていない訂正 ${l.blockedCorrectionCount}件`] : []),
    ]
    return `${l.totalCount}件${checks.length > 0 ? `（${checks.join('・')}）` : ''}`
  }

  const open = (r: FollowUpRow | FollowUpNotice) => onOpen({ patientId: r.patientId, identity: identityText(r), name: r.name, followUpId: r.followUpId })

  /** changed：送ったので、一覧を読み直す。unknown：記録できたか分からないまま閉じた。 */
  const closeDialog = (changed: boolean, unknown = false) => {
    if (target === null) return
    if (unknown) unsure.current.set(target.notice.followUpId, target.notice)
    else if (changed) unsure.current.delete(target.notice.followUpId)
    refocusAt.current = Math.max(0, notices.findIndex((n) => n.followUpId === target.notice.followUpId))
    setTarget(null)
    setClosed((n) => n + 1)
    if (changed) reread()
  }

  const recorded = (notice: FollowUpNotice, by: UnlinkAckedBy) => {
    closeDialog(true)
    // 記録した知らせは、読み直しを待たずに外す（もう一度押させない）。残りは読み直しの答えで置き換わる
    setData((d) => (d === null ? d : { ...d, list: { ...d.list, notices: d.list.notices.filter((n) => n.followUpId !== notice.followUpId) } }))
    const who = whoText(notice)
    setMessage(
      by === 'this-request'
        ? { kind: 'done', text: `知らせを確かめたと記録しました：${who}（${formatTime(new Date())}）。` }
        : { kind: 'warning', text: `${alreadyAckedText[by]}：${who}。${lostNoteText(by)}` },
    )
  }

  return (
    <section aria-labelledby="lab-followup-list-title" className={styles.screen}>
      <ZeroLook>
        {/* ① 見出しの行 */}
        <div className={styles.head}>
          <h1 id="lab-followup-list-title" ref={headingRef} tabIndex={-1} className={styles.title}>
            対応待ち
          </h1>
          {list !== null && <span>{headText(list)}</span>}
          {list !== null && scope !== 'notices' && items.length < list.totalCount && (
            <span>
              上の {items.length}件を出しています（全部で {list.totalCount}件）
            </span>
          )}
          <span role="status" className={`${styles.muted} ${styles.nowrap}`}>
            {busy ? '読み込んでいます…' : loaded === null ? '' : `${formatTime(loaded.at)} 時点の内容${failure !== null ? '（読み直しに失敗）' : ''}`}
          </span>
          {/* 読み込み中も押せなくしない（押したボタンからフォーカスが落ちる。後から頼んだ読みだけが当たる） */}
          <Button
            onClick={() => {
              setMessage(null)
              reread()
            }}
          >
            一覧を読み直す
          </Button>
        </div>
        {/* ② 範囲の切り替え */}
        <div className={styles.filters}>
          <span className={styles.seg} role="group" aria-label="範囲">
            {scopes.map((s) => (
              <button key={s.scope} type="button" ref={s.scope === 'notices' ? noticesButtonRef : undefined} aria-pressed={scope === s.scope} onClick={() => choose(s.scope)}>
                {s.label}
              </button>
            ))}
          </span>
          <span className={styles.sub}>
            {scope === 'notices' ? '結び付けを取り消した結果への対応です。確かめたと記録するまで出し続けます。' : scope === 'closed' ? '並び：指示の古い順' : '並び：確かめが要るもの → 指示の古い順'}
          </span>
        </div>
        {/* ③ 知らせ。一覧と一緒にスクロールさせない */}
        {(message !== null || failure !== null || showsNoticeLine) && (
          <div className={styles.notices}>
            {message !== null && <Notice kind={message.kind}>{message.text}</Notice>}
            {failure !== null && <Notice kind="error">{failure === 'denied' ? deniedText : failedText}</Notice>}
            {showsNoticeLine && (
              <Notice kind="warning">
                <span className={styles.noticeLine}>
                  <span>
                    {noticeCount === 'error'
                      ? '知らせの件数を読み込めませんでした。［知らせを開く］で確かめてください。'
                      : `確かめていない知らせが ${noticeCount}件あります（結び付けの取消）。患者に別の人の結果を伝えた可能性があります。`}
                  </span>
                  <Button
                    onClick={() => {
                      choose('notices')
                      // このボタンは知らせの範囲では出ないので、フォーカスを範囲の［知らせ］に置く（UI-7-6）
                      noticesButtonRef.current?.focus()
                    }}
                  >
                    知らせを開く
                  </Button>
                </span>
              </Notice>
            )}
          </div>
        )}
        {/* ④ 一覧・知らせの並び（この区画だけスクロールする） */}
        <div ref={listRef} className={styles.list}>
          {list === null && busy && (
            <p role="status" className={styles.message}>
              対応待ちを読み込んでいます…
            </p>
          )}
          {list !== null && scope !== 'notices' && (
            <Table
              caption={`${scopes.find((s) => s.scope === scope)?.label ?? ''}。↑↓ で行を選び、Enter で患者を開いて対応します`}
              captionHidden
              columns={physician ? physicianColumns : staffColumns}
              rows={items}
              rowKey={(r) => r.followUpId}
              rowLabel={(r) => `${identityText(r)}  ${r.kindName}  ${followUpStateText(r.state, r.unlinkedAt !== null)}  ${checksOf(r, physician).map(checkText).join('、') || '印なし'}`}
              emptyText={emptyText[scope]}
              selectedKey={selectedId}
              onSelect={(r) => setSelectedId(r.followUpId)}
              onRowFocus={(r) => setSelectedId(r.followUpId)}
              onOpen={open}
            />
          )}
          {list !== null && scope === 'notices' && notices.length === 0 && <p className={styles.message}>確かめていない知らせはありません。</p>}
          {list !== null && scope === 'notices' && notices.length > 0 && (
            <div role="region" aria-label={`知らせ（${notices.length}件）`} className={styles.noticeList}>
              {told.length > 0 && <h2 className={styles.noticeGroup}>患者に伝えていた（{told.length}件）</h2>}
              {told.map((n) => (
                <NoticeItem key={n.followUpId} notice={n} onOpen={() => open(n)} onAck={() => setTarget((t) => ({ notice: n, n: (t?.n ?? closed) + 1 }))} />
              ))}
              {stopped.length > 0 && <h2 className={styles.noticeGroup}>中止になった（{stopped.length}件）</h2>}
              {stopped.map((n) => (
                <NoticeItem key={n.followUpId} notice={n} onAck={() => setTarget((t) => ({ notice: n, n: (t?.n ?? closed) + 1 }))} />
              ))}
            </div>
          )}
        </div>
        {/* ⑤ 選んだ行の帯（一覧のときだけ）。記録・完了の操作は置かない（13.2） */}
        {list !== null && scope !== 'notices' && (
          <section aria-label="選んだ行の操作" className={styles.band}>
            <div className={styles.bandIdentity}>
              {selected === null ? (
                '行を選んでいません。一覧の行を選んでください。'
              ) : (
                <>
                  <WhoLine who={selected} />
                  <span>{selected.kindName}</span>
                  {bandCheck(selected, physician)}
                </>
              )}
            </div>
            <div className={styles.noticeLine}>
              <Button variant="primary" disabled={selected === null} onClick={() => selected !== null && open(selected)}>
                患者を開いて対応する
              </Button>
              <span className={styles.sub}>患者を開き、この指示の詳細を出します。電話と記録は、その画面からです。</span>
            </div>
          </section>
        )}
        {target !== null && (
          <UnlinkAckDialog key={`${target.notice.followUpId}:${target.n}`} notice={target.notice} onClose={closeDialog} onRecorded={(by) => recorded(target.notice, by)} />
        )}
      </ZeroLook>
    </section>
  )
}

function bandCheck(row: FollowUpRow, physician: boolean) {
  const first = checksOf(row, physician)[0]
  if (first === undefined) return null
  return (
    <>
      <Mark kind="caution">{first.text}</Mark>
      {first.next !== null && <span className={styles.sub}>{first.next}</span>}
    </>
  )
}

/** 取消・対応・取消の時点の記録（知らせと確かめの窓で同じ中身。値は出さない。6.9）。 */
function UnlinkFacts({ notice }: { notice: FollowUpNotice }) {
  return (
    <dl className={styles.facts}>
      <dt>対応</dt>
      <dd>
        {notice.kindName}（指示 {staffText(notice.instructedBy)} {formatDateTime(notice.instructedAt)}）。{notice.collectedOn !== null && `採取 ${formatDate(notice.collectedOn)}　`}
        {itemsText(notice.itemNames)}
      </dd>
      <dt>取消</dt>
      <dd>
        {staffText(notice.unlinkedBy)} {formatDateTime(notice.unlinkedAt)}（理由：{notice.unlinkReason ?? '記録なし'}）
      </dd>
      <dt>連絡の記録</dt>
      <dd>
        {notice.records.length === 0 ? (
          '連絡の記録はありません'
        ) : (
          <ul className={styles.records}>
            {notice.records.map((r) => (
              <li key={r.actionId}>{recordText(r)}</li>
            ))}
          </ul>
        )}
      </dd>
    </dl>
  )
}

/** 取消の時点の記録の1行：日時・方法・結果・職員。取消の後に付いた誤記の印は、理由・職員・日時を並べる（6.7）。 */
function recordText(r: NoticeRecord): string {
  const at = r.occurredAt !== null ? formatDateTime(r.occurredAt) : '日時は不明'
  const what = r.entryKind === 'completion' ? `${toldText(r.method)}（対応済み）` : `${METHOD_TEXT[r.method ?? ''] ?? '方法は不明'}・${RESULT_TEXT[r.result ?? ''] ?? '結果は不明'}`
  const x = r.retraction
  const mark = x === null ? '' : `　誤記の印：${x.note ?? '理由なし'}（${staffText(x.recordedBy)}${x.recordedAt !== null ? ` ${formatDateTime(x.recordedAt)}` : ''}）`
  return `${at} ${what}　${staffText(r.recordedBy)}${mark}`
}

/** 知らせ1件。患者に伝えていたものは、訂正の連絡の判断を促し、前の患者を開く入口を置く（13.3 の8）。 */
function NoticeItem({ notice, onOpen, onAck }: { notice: FollowUpNotice; onOpen?: () => void; onAck: () => void }) {
  return (
    <div className={notice.contactedPatient ? styles.suspect : undefined}>
      <Notice kind="warning">
        <div className={styles.noticeBody}>
          {/* 操作は右上（見本 lf-notices.html）。取消の理由や記録が長くても、画面の外に出ない */}
          <div>
            <strong>
              {notice.contactedPatient ? 'この患者に、別の患者の結果を伝えた可能性があります。訂正の連絡が要るかを判断してください。' : '結び付けの取消により、対応を中止しました。'}
            </strong>
            <div>
              前の患者：
              <WhoLine who={notice} />
            </div>
          </div>
          <div className={styles.acts}>
            {onOpen !== undefined && <Button onClick={onOpen}>患者を開く</Button>}
            <Button data-ack="" onClick={onAck}>
              確かめたと記録する
            </Button>
          </div>
          <UnlinkFacts notice={notice} />
        </div>
      </Notice>
    </div>
  )
}

type AckProblem = { text: string; unknown: boolean }

/**
 * 取消の知らせを確かめたと記録する窓（13.8。重い操作。最初のフォーカスは［やめる］。見本 lf-dialogs.html の3）。
 * 開くたびに作り直す（呼ぶ側の key）。要求の ID はこの窓の間同じものを使い、送り直しで二重に記録しない。
 */
function UnlinkAckDialog({ notice, onClose, onRecorded }: { notice: FollowUpNotice; onClose: (changed: boolean, unknown: boolean) => void; onRecorded: (by: UnlinkAckedBy) => void }) {
  const env = useContext(PatientsEnvContext)
  const cancelRef: RefObject<HTMLButtonElement | null> = useRef(null)
  const [requestId] = useState(() => crypto.randomUUID())
  const [note, setNote] = useState('')
  const [busy, setBusy] = useState(false)
  const inFlight = useRef(false)
  const [problem, setProblem] = useState<AckProblem | null>(null)

  const send = async () => {
    if (inFlight.current) return
    inFlight.current = true
    setBusy(true)
    setProblem(null)
    try {
      const result = await ackUnlink(notice.followUpId, notice.patientId, requestId, note)
      if (result.ok) {
        // 201 は、いま記録した。200 は、すでに記録があった：前に送った自分の記録か、別の記録（今回のメモは残っていない）かは応答の ackedBy で分ける
        onRecorded(result.status === 201 ? 'this-request' : result.value)
        return
      }
      setProblem({ text: ackProblemText(result.problem.type, result.problem.status), unknown: result.problem.status >= 500 })
    } catch (e) {
      if (e instanceof ForbiddenError) {
        env.onForbidden()
        setProblem({ text: 'この操作の権限がありません。必要なら管理者に頼んでください。', unknown: false })
      } else if (e instanceof UnauthorizedError) {
        env.onUnauthorized()
        setProblem({ text: 'ログインし直してください。', unknown: true })
      } else {
        setProblem({
          text: e instanceof NetworkError ? '記録できたか分かりません（通信が切れました）。通信を確かめて、もう一度［記録する］を押してください。同じ操作として送るので、二重には記録されません。' : unknownText,
          unknown: true,
        })
      }
    } finally {
      inFlight.current = false
      setBusy(false)
    }
  }

  const cancel = () => onClose(problem !== null, problem?.unknown === true)

  return (
    // 送信中は閉じない（記録したか分からなくなる。UI-5-6）。失敗の後に閉じたら、一覧を読み直して今の知らせを出す
    <Dialog title="結び付けの取消の知らせを確かめたと記録する" onCancel={busy ? undefined : cancel} initialFocus={cancelRef}>
      <DialogPatient
        label="前の患者："
        name={notice.name}
        nameKana={notice.nameKana}
        patientNumber={<PatientNumber value={notice.patientNumber} />}
        birth={formatBirth(notice.birthDate, notice.age)}
        sex={sexLabels[notice.sex]}
        marks={<RowIdentityMarks row={notice} />}
      />
      <DialogBody label="取り消した結び付けと、この患者への対応">
        <div className={styles.dialogBody}>
          <UnlinkFacts notice={notice} />
          <TextArea
            label="メモ（任意。訂正の連絡が要るかの判断など）"
            rows={2}
            maxLength={500}
            value={note}
            // 送信中も変えられない：書き足した分は送られず、記録が済むと黙って消える
            readOnly={busy || problem?.unknown === true}
            hint={problem?.unknown === true ? '同じ操作として送り直すため、メモは変えられません。' : undefined}
            onChange={(e) => setNote(e.target.value)}
          />
        </div>
      </DialogBody>
      <p>記録すると、この知らせは消え、元に戻せません。この患者に伝えた結果について、訂正の連絡が要るかを判断してから記録してください。</p>
      {problem !== null && <Notice kind="error">{problem.text}</Notice>}
      <DialogActions
        cancel={
          <Button ref={cancelRef} disabled={busy} onClick={cancel}>
            やめる
          </Button>
        }
        action={
          <Button variant="heavy" busy={busy} busyText="記録しています…" onClick={() => void send()}>
            記録する
          </Button>
        }
      />
    </Dialog>
  )
}

const unknownText = '記録できたか分かりません。時間をおいて、もう一度［記録する］を押してください。同じ操作として送るので、二重には記録されません。'

function ackProblemText(type: string, status: number): string {
  if (type === 'lab-result-context-mismatch') return '画面の患者と、この指示の患者が違います。記録していません。［やめる］を押し、読み直した知らせで確かめ直してください。'
  if (status >= 500) return unknownText
  return '記録していません。［やめる］を押し、読み直した知らせで確かめ直してください。'
}
