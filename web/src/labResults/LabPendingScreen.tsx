// 未確認の結果の一覧（LP）と知らせ（lab-results-review.md 13.7。見本 design/mocks/lab-pending.html・lab-notices.html・lab-notice-confirm.html）。
// 器は一覧の型（受付一覧と同じ）：①見出しの行 ②絞り込みの行（範囲の切り替え）③知らせ ④一覧（列の見出しを留める）⑤選んだ行の帯。
// - 行と知らせの患者は 7.3 の行の中の組のまま出す（ほかの行と組み替えない。LS-7・HZ-010）。選んだ行は報告 ID で持ち、読み直しで消えたら選びを外す。
// - ［結果を開く］は行の患者 ID で患者を開く口を通し、開いた後に検査結果の画面（LR）がその患者の ID で読む（LS-4。開く処理は枠が持つ）。
// - ［確認済みにする］は一覧にも帯にも置かない（UI-5-9。確認は報告を開いた表示からだけ）。
// - 知らせの［確かめたと記録する］は、取り込めていない訂正なら窓を出さずに送り、結び付けの取消なら確かめの窓を出す（13.7。必須2）。
import { useCallback, useContext, useEffect, useRef, useState, type ReactNode } from 'react'
import { UnauthorizedError } from '../auth/session'
import { ForbiddenError, NetworkError, type PatientId } from '../patients/api'
import { identityText, PatientsEnvContext } from '../patients/env'
import { formatBirth, sexLabels } from '../patients/format'
import { RowIdentityMarks } from '../patients/RowIdentityMarks'
import {
  Button,
  Dialog,
  DialogActions,
  DialogBody,
  DialogContext,
  DialogPatient,
  formatDate,
  formatDateOf,
  formatDateTime,
  formatPatientNumber,
  formatTime,
  Notice,
  PatientNumber,
  StateLabel,
  Table,
  ZeroLook,
  type Column,
} from '../ui'
import { CitedVersionList } from './CitedVersions'
import { myPrintsText } from './citedVersions'
import { ReportMarks, ReviewStateLabel } from './LabReport'
import { blockedReasonText, itemsText } from './labText'
import {
  getPending,
  getPendingCount,
  postBlockedAck,
  postUnlinkAck,
  type BlockedNotice,
  type PendingCount,
  type PendingList,
  type PendingRow,
  type RemainingAfterUnlink,
  type UnlinkNotice,
} from './pendingApi'
import { sortRemaining } from './sameSpecimen'
import { RemainingLine } from './SameSpecimenNotices'
import styles from './LabPendingScreen.module.css'

/** 範囲（13.7 の絞り込みの行）。notices は［知らせ］（中身は scope=mine の応答の知らせ）。 */
export type LabPendingScope = 'mine' | 'all' | 'notices'

export type OpenPatientHistory = { patientId: PatientId; identity: string; name: string; withVoided: boolean }

export type OpenLabReport = { patientId: PatientId; identity: string; name: string; reportId: string }

type Props = {
  initialScope: LabPendingScope
  /** 行・知らせから結果を開く（患者を開く口を通し、開いた後に LR でこの報告を開く。LS-4）。 */
  onOpenReport: (target: OpenLabReport) => void
  /** 知らせの患者を開き、過去の記録を出す（引用した記録の版を確かめる・刷るため。documents.md 23節）。withVoided は、取り消した記録も出す。 */
  onOpenHistory?: (target: OpenPatientHistory) => void
  /** 一覧・知らせが変わった（左の列の件数を読み直す）。 */
  onChanged: () => void
}

type Loaded = { list: PendingList; counts: PendingCount | null; at: Date }

export const pendingFailedText = '未確認の結果を読み込めませんでした。［一覧を読み直す］を押してください。'
const goneText = '選んだ結果は一覧にありません（確認済みになったか、結び付けが変わりました）。'

/** 月日だけ（一覧の列。見本のとおり）。 */
function monthDay(date: string): string {
  return formatDate(date).slice(5)
}

function staffText(name: string | null | undefined): string {
  return name ?? '不明な職員'
}

/** 日数の文（「8日（12/04から）」。UW-4-5）。起点は日本の日付。2段にして、印の列に幅を譲る（V-09。#1145）。 */
function DaysText({ row }: { row: PendingRow }) {
  return (
    <span className={styles.nowrap}>
      {`${row.pendingDays}日`}
      <br />
      {`（${formatDateOf(row.pendingSince).slice(5)}から）`}
    </span>
  )
}

/** 患者の組の1行（患者ID・氏名（カナ）・生年月日（満年齢）・性別。13.7 の選んだ行の帯と知らせ）。 */
function WhoLine({ who }: { who: PendingRow | UnlinkNotice | BlockedNotice }) {
  return (
    <>
      患者ID <PatientNumber value={who.patientNumber} />
      {`　${who.name}（${who.nameKana}）　${formatBirth(who.birthDate, who.age)}　${sexLabels[who.sex]}`}
    </>
  )
}

export function LabPendingScreen({ initialScope, onOpenReport, onOpenHistory, onChanged }: Props) {
  const env = useContext(PatientsEnvContext)
  const [scope, setScope] = useState<LabPendingScope>(initialScope)
  const [data, setData] = useState<Loaded | null>(null)
  const [busy, setBusy] = useState(true)
  const [failed, setFailed] = useState<string | null>(null)
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const [message, setMessage] = useState<{ kind: 'done' | 'warning' | 'error'; text: string } | null>(null)
  const [confirmTarget, setConfirmTarget] = useState<UnlinkNotice | null>(null)
  const [sending, setSending] = useState<string | null>(null)
  const generation = useRef(0)
  const selectedRef = useRef<string | null>(null)
  useEffect(() => {
    selectedRef.current = selectedId
  }, [selectedId])
  const headingRef = useRef<HTMLHeadingElement>(null)
  const listRef = useRef<HTMLDivElement>(null)
  // 知らせを記録した後のフォーカスの置き場（UI-7-6）。押したボタン（窓を開いた元）は、読み直しで知らせごと消えるので、
  // フォーカスがページの外（body）に落ちる。読み直しが済み、窓が閉じた後に1回だけ、残っている知らせの最初の操作へ、なければ見出しへ移す。
  // 求めは当てたら空に戻す（部品が消えてまた出ても、もう一度当てない）。
  const refocusPending = useRef(false)
  const [refocus, setRefocus] = useState(0)
  useEffect(() => {
    if (!refocusPending.current || confirmTarget !== null) return
    refocusPending.current = false
    const active = document.activeElement
    // 職員がその間に別の所へフォーカスを移していたら、動かさない。
    if (active !== null && active !== document.body && active.isConnected) return
    const next = scope === 'notices' ? listRef.current?.querySelector<HTMLButtonElement>('button:not([disabled])') : null
    ;(next ?? headingRef.current)?.focus()
  }, [refocus, confirmTarget, scope])

  const passToShell = useCallback(
    (e: unknown): boolean => {
      if (e instanceof UnauthorizedError) {
        env.onUnauthorized()
        return true
      }
      if (e instanceof ForbiddenError) {
        env.onForbidden()
        return true
      }
      return false
    },
    [env],
  )

  /** 読む（範囲の切り替え・読み直し）。後から頼んだ読みだけを当てる。 */
  const load = useCallback(
    async (target: LabPendingScope) => {
      const mine = ++generation.current
      setBusy(true)
      try {
        const [listResult, countResult] = await Promise.all([getPending(target === 'all' ? 'all' : 'mine'), getPendingCount().catch(() => null)])
        if (mine !== generation.current) return
        if (!listResult.ok) {
          setFailed(pendingFailedText)
          return
        }
        setFailed(null)
        const list = listResult.value
        setData({ list, counts: countResult !== null && countResult.ok ? countResult.value : null, at: new Date() })
        // 選んだ行が読み直しで消えたら選びを外し、そのことを知らせる（13.9 の「同時に別の人が変えた」）。
        const selected = selectedRef.current
        if (target !== 'notices' && selected !== null && !list.items.some((r) => r.reportId === selected)) {
          setSelectedId(null)
          setMessage({ kind: 'warning', text: goneText })
        }
      } catch (e) {
        if (mine !== generation.current) return
        passToShell(e)
        setFailed(pendingFailedText)
      } finally {
        if (mine === generation.current) setBusy(false)
      }
    },
    [passToShell],
  )

  useEffect(() => {
    const gen = generation
    void (async () => {
      await load(scope)
    })()
    // 範囲を変えた・画面を離れたら、届いていない読みの応答を捨てる。
    return () => {
      gen.current++
    }
  }, [load, scope])

  const choose = (next: LabPendingScope) => {
    if (next === scope) return
    setMessage(null)
    setSelectedId(null)
    setScope(next)
  }

  const reload = () => {
    setMessage(null)
    void load(scope)
    onChanged()
  }

  /** 知らせを確かめたと記録する。送る患者は知らせの応答の患者（開いている患者と照らさない。サーバーが結び付けと照らす。13.7）。 */
  // 送れなかったときは誤りの文を返す（取消の知らせは窓の中に、取り込めていない訂正は画面の知らせに出す）。
  const ack = async (kind: 'unlink' | 'blocked', notice: UnlinkNotice | BlockedNotice, requestId: string): Promise<{ ok: true } | { ok: false; text: string }> => {
    const key = `${kind}:${notice.reportId}`
    setSending(key)
    setMessage(null)
    try {
      const body = { requestId, patientId: notice.patientId }
      const result =
        kind === 'unlink'
          ? await postUnlinkAck(notice.reportId, (notice as UnlinkNotice).linkNo, body)
          : await postBlockedAck(notice.reportId, (notice as BlockedNotice).rejectionId, body)
      if (!result.ok) {
        // 409 lab-result-context-mismatch などは、何も書かれていない。読み直して今の知らせを出す（13.7）。
        void load(scope)
        return { ok: false, text: '記録できませんでした。知らせを読み直してください。' }
      }
      setMessage({
        kind: 'done',
        text: `知らせを確かめたと記録しました：${notice.name}（患者ID ${formatPatientNumber(notice.patientNumber)}）（${formatTime(new Date().toISOString())}）。`,
      })
      void load(scope).then(() => {
        refocusPending.current = true
        setRefocus((n) => n + 1)
      })
      onChanged()
      return { ok: true }
    } catch (e) {
      if (e instanceof NetworkError) {
        return { ok: false, text: '記録できたか分かりません（通信が切れました）。もう一度［確かめたと記録する］を押してください。同じ操作として送るので、二重には記録されません。' }
      }
      if (e instanceof ForbiddenError) {
        env.onForbidden()
        return { ok: false, text: 'この操作の権限がありません。必要なら管理者に頼んでください。' }
      }
      passToShell(e)
      return { ok: false, text: '記録できませんでした。知らせを読み直してください。' }
    } finally {
      setSending(null)
    }
  }

  // 取り込めていない訂正の知らせ：窓を出さずに送る（軽い操作。UI-5-8）。送り直しで同じ requestId を使うよう、知らせごとに覚える。
  const blockedRequests = useRef(new Map<string, string>())
  const ackBlocked = async (n: BlockedNotice) => {
    const key = `${n.reportId}:${n.rejectionId}`
    const requestId = blockedRequests.current.get(key) ?? crypto.randomUUID()
    blockedRequests.current.set(key, requestId)
    const outcome = await ack('blocked', n, requestId)
    if (outcome.ok) blockedRequests.current.delete(key)
    else setMessage({ kind: 'error', text: outcome.text })
  }

  const list = data?.list ?? null
  const counts = data?.counts ?? null
  const items = list?.items ?? []
  const selected = items.find((r) => r.reportId === selectedId) ?? null
  const unlinkCount = counts?.unlinkNotices ?? list?.unlinkNotices.length ?? 0
  const blockedCount = counts?.blockedNotices ?? list?.blockedNotices.length ?? 0
  const noticeCount = unlinkCount + blockedCount
  const showAll = scope === 'all'

  const countLabel = (n: number | undefined) => (n === undefined ? '' : `（${n}件）`)
  const scopeLabels: Record<LabPendingScope, string> = {
    mine: `自分が確認する結果${countLabel(counts?.mine)}`,
    all:
      counts === null
        ? '全部の未確認'
        : `全部の未確認（${counts.all}件${counts.reviewerInactive > 0 ? `。確認する医師が使っていない ${counts.reviewerInactive}件` : ''}）`,
    notices: `知らせ${countLabel(counts === null ? undefined : noticeCount)}`,
  }

  const columns: Column<PendingRow>[] = [
    { key: 'patientNumber', header: '患者ID', noWrap: true, sticky: true, keepClear: true, cell: (r) => <PatientNumber value={r.patientNumber} /> },
    {
      key: 'name',
      header: '氏名（カナ）',
      sticky: true,
      keepClear: true,
      cell: (r) => (
        <span className={styles.stack}>
          <span className={styles.nowrap}>{r.name}</span>
          <span className={`${styles.nowrap} ${styles.sub}`}>{r.nameKana}</span>
          <RowIdentityMarks row={r} />
        </span>
      ),
    },
    { key: 'birth', header: '生年月日', noWrap: true, keepClear: true, cell: (r) => formatBirth(r.birthDate, r.age) },
    { key: 'sex', header: '性別', noWrap: true, cell: (r) => sexLabels[r.sex] },
    {
      key: 'test',
      header: '検査',
      cell: (r) => (
        <span className={styles.stack}>
          <span className={styles.oneLine}>{itemsText(r.itemNames)}</span>
          <span className={styles.sub}>{r.sourceName}</span>
          {showAll && (
            <span className={styles.sub}>
              確認する医師：{staffText(r.reviewer?.displayName)}
              {r.reviewerActive === false && '（使っていない）'}
            </span>
          )}
        </span>
      ),
    },
    { key: 'collected', header: '採取日', noWrap: true, numeric: true, cell: (r) => monthDay(r.collectedOn) },
    { key: 'reported', header: '届いた日', noWrap: true, numeric: true, cell: (r) => monthDay(r.reportedOn) },
    {
      key: 'state',
      header: '状態',
      cell: (r) => (
        <span className={styles.stack}>
          <ReviewStateLabel state={r.reviewState} />
          {r.reviewedByMe && r.reviewState !== 'reviewed' && <span className={styles.sub}>前に確認：あなた</span>}
        </span>
      ),
    },
    { key: 'marks', header: '印', cell: (r) => <span className={styles.rowMarks}><ReportMarks urgent={r.hasUrgentFlag} outside={r.hasOutOfReference} blocked={r.blockedCorrection !== null} unlinkedElsewhere={r.sameSpecimenUnlinked} /></span> },
    {
      key: 'days',
      header: '残っている日数',
      numeric: true,
      cell: (r) => (
        <span className={styles.stack}>
          {r.overdue && list?.highlightAfterDays != null && <StateLabel kind="plain">{`${list.highlightAfterDays}日を過ぎた`}</StateLabel>}
          <DaysText row={r} />
        </span>
      ),
    },
  ]

  /** 行・知らせの患者で、その報告を開く。reportId を渡すと、同じ患者の別の報告（取消の知らせの、残っている報告）を開く。 */
  const open = (r: PendingRow | BlockedNotice | UnlinkNotice, reportId = r.reportId) => onOpenReport({ patientId: r.patientId, identity: identityText(r), name: r.name, reportId })

  const urgentText = list === null ? '' : `${list.totalCount}件（うち検査会社の緊急の印あり ${list.urgentCount}件）`
  const cutText = list !== null && items.length < list.totalCount ? `上の ${items.length}件を出しています（全部で ${list.totalCount}件）` : null
  const highlightText =
    list === null
      ? ''
      : list.highlightSource === 'failSafe'
        ? '目立たせる日数：設定が読めないため、いまは目立たせていません'
        : list.highlightAfterDays !== null
          ? `目立たせる日数：${list.highlightAfterDays}日（設定）`
          : ''

  return (
    <section aria-labelledby="lab-pending-title" className={styles.screen}>
      <ZeroLook>
        {/* ① 見出しの行 */}
        <div className={styles.head}>
          <h1 id="lab-pending-title" ref={headingRef} tabIndex={-1} className={styles.title}>
            未確認の結果
          </h1>
          {list !== null && scope !== 'notices' && <span className={styles.headItem}>{urgentText}</span>}
          {cutText !== null && scope !== 'notices' && <span className={styles.headItem}>{cutText}</span>}
          <span role="status" className={styles.asOf}>
            {busy ? '読み込んでいます…' : data === null ? '' : failed !== null ? `${formatTime(data.at.toISOString())} 時点の内容（読み直しに失敗）` : `${formatTime(data.at.toISOString())} 時点の内容`}
          </span>
          <Button onClick={reload} disabled={busy}>
            一覧を読み直す
          </Button>
        </div>
        {/* ② 絞り込みの行：範囲の切り替え */}
        <div className={styles.filters}>
          <span className={styles.seg} role="group" aria-label="範囲">
            {(['mine', 'all', 'notices'] as const).map((s) => (
              <button key={s} type="button" aria-pressed={scope === s} onClick={() => choose(s)}>
                {scopeLabels[s]}
              </button>
            ))}
          </span>
          {scope === 'notices' ? (
            <span className={styles.sub}>あなたが確認する・確認した結果に起きたこと。確かめたと記録するまで出し続けます。</span>
          ) : (
            <span className={styles.sub}>
              並び：{showAll ? '緊急の印 → 確認する医師が使っていない → 取り込めていない訂正 → 古い順' : '緊急の印 → 古い順'}
              {highlightText !== '' && `。${highlightText}`}
            </span>
          )}
        </div>
        {/* ③ 知らせ（あるときだけ）。一覧と一緒にスクロールさせない */}
        {(message !== null || failed !== null || (scope !== 'notices' && noticeCount > 0)) && (
          <div className={styles.notices}>
            {message !== null && <Notice kind={message.kind}>{message.text}</Notice>}
            {failed !== null && <Notice kind="error">{failed}</Notice>}
            {scope !== 'notices' && noticeCount > 0 && (
              <Notice kind="warning">
                <span className={styles.noticeLine}>
                  <span>
                    確かめていない知らせが {noticeCount}件あります（結び付けの取消 {unlinkCount}件・取り込めていない訂正 {blockedCount}件）。
                  </span>
                  <Button onClick={() => choose('notices')}>知らせを開く</Button>
                </span>
              </Notice>
            )}
          </div>
        )}
        {/* ④ 一覧・知らせの並び（この区画だけスクロールする） */}
        <div ref={listRef} className={styles.list}>
          {data === null && busy && (
            <p role="status" className={styles.message}>
              未確認の結果を読み込んでいます…
            </p>
          )}
          {list !== null && scope !== 'notices' && (
            <Table
              caption={showAll ? '全部の未確認（緊急の印・古い順）。↑↓ で行を選び、Enter で結果を開きます' : '自分が確認する結果（緊急の印・古い順）。↑↓ で行を選び、Enter で結果を開きます'}
              captionHidden
              columns={columns}
              rows={items}
              rowKey={(r) => r.reportId}
              rowLabel={(r) => `${identityText(r)}  採取 ${formatDate(r.collectedOn)}  ${itemsText(r.itemNames)}`}
              emptyText={showAll ? '医療機関の未確認の結果はありません。' : '自分が確認する未確認の結果はありません。'}
              selectedKey={selectedId}
              onSelect={(r) => setSelectedId(r.reportId)}
              onRowFocus={(r) => setSelectedId(r.reportId)}
              onOpen={(r) => open(r)}
            />
          )}
          {list !== null && scope === 'notices' && (
            <NoticeList
              list={list}
              sending={sending}
              onOpen={open}
              onOpenHistory={onOpenHistory === undefined ? undefined : (n) => onOpenHistory({ patientId: n.patientId, identity: identityText(n), name: n.name, withVoided: citedRecords(n).some((v) => v.cancelled !== false) })}
              onAckBlocked={(n) => void ackBlocked(n)}
              onAckUnlink={setConfirmTarget}
            />
          )}
        </div>
        {/* ⑤ 選んだ行の帯（一覧のときだけ）。確認済みにする操作は置かない（UI-5-9） */}
        {list !== null && scope !== 'notices' && (
          <section aria-label="選んだ行の操作" className={styles.band}>
            <p className={styles.bandIdentity}>
              {selected === null ? (
                '結果を選んでいません。一覧の行を選んでください。'
              ) : (
                <>
                  選んだ行：<WhoLine who={selected} />
                  {`　採取 ${monthDay(selected.collectedOn)}　${itemsText(selected.itemNames)}`}
                </>
              )}
            </p>
            <div className={styles.bandActions}>
              <Button variant="primary" disabled={selected === null} onClick={() => selected !== null && open(selected)}>
                結果を開く
              </Button>
              <span className={styles.sub}>患者を開き、検査結果の画面でこの報告を開きます。確認済みにするのは、その画面からです。</span>
            </div>
          </section>
        )}
      </ZeroLook>
      {confirmTarget !== null && (
        // 見た目の決まりの形の窓だけが、長い理由の区画を縮めて、患者・「元に戻せません」・ボタンを画面の中に保つ（LI-V22）
        <ZeroLook>
          <UnlinkAckDialog
            notice={confirmTarget}
            busy={sending !== null}
            onCancel={() => setConfirmTarget(null)}
            onSend={async (requestId) => {
              const outcome = await ack('unlink', confirmTarget, requestId)
              if (outcome.ok) setConfirmTarget(null)
              return outcome.ok ? null : outcome.text
            }}
          />
        </ZeroLook>
      )}
    </section>
  )
}

/** 残っている報告の呼び方：知らせでは並びが下に、窓では上に来るので、窓では「残っている報告」と書く。 */
const belowText = '下の報告'
const remainingText = '残っている報告'

/**
 * この知らせが、なぜこの医師に出ているか（basis）。残る報告の側の知らせで「確認済みにした結果です」と読ませない。
 * 前の結び付けだけに関わった医師にも出る（#1199）。reviewedByMe・concernsMe・reviewedAt は、今の（取り消した）結び付けだけの値なので、どれも当たらなければ
 * 前の結び付けのことを書く。応答は、前に確認したのか指示したのかを分けないので、文も分けない。
 */
function concernText(n: UnlinkNotice, others: string): string {
  if (n.basis === 'remaining-report') {
    const why = n.remaining.some((x) => x.reviewedByMe)
      ? 'を確認しています。'
      : n.remaining.every((x) => x.concernsMe === false)
        ? 'が前にこの患者に結び付いていたときに、確認したか、対応を指示しました。'
        : 'に対応を指示しています。'
    return `あなたは、この報告でなく、${others}${why}`
  }
  if (n.reviewedAt !== null) return `あなたが ${formatDateTime(n.reviewedAt)} に確認済みにした結果です。`
  // 取り消した結び付けに指示だけを出した医師と、前の結び付けだけに関わった医師。応答では分けられないので、どちらでも正しい文にする
  return 'あなたは、この結果がこの患者に結び付いていたとき（前の結び付けを含みます）に、確認したか、対応を指示しました。'
}

/** この結果か、残っている報告を引用した記録の版。 */
const citedRecords = (n: UnlinkNotice) => [n, ...n.remaining].flatMap((x) => x.recordVersions ?? [])

/** 自分が、この結果か残っている報告を引用した記録を刷ったこと。どの検体の結果を載せた紙かを、受付番号で分ける。 */
function printedText(n: UnlinkNotice, others: string): string {
  const own = myPrintsText(n)
  const texts = [
    ...(own === null ? [] : [`あなたは、この結果を引用した記録を印刷しました（${own}）。`]),
    ...sortRemaining(n.remaining).flatMap((x) => {
      const mine = myPrintsText(x)
      return mine === null ? [] : [`あなたは、受付番号 ${x.accessionNo} の結果を引用した記録を印刷しました（${mine}）。この結果と同じ検体かもしれない結果です。`]
    }),
  ]
  if (texts.length > 0) return texts.join('')
  return `あなたは、${n.remaining.length > 0 ? `この結果か、${others}` : 'この結果'}を引用した記録を印刷しました。`
}

/** なぜこの医師に出ているか。していないことを「した」と書かない（myInvolvement。documents.md 7.4.4）。 */
function involvedText(n: UnlinkNotice, others: string): string {
  if (n.myInvolvement === null) return concernText(n, others)
  const acted = n.myInvolvement.includes('reviewed-or-instructed')
  const printed = n.myInvolvement.includes('record-printed')
  if (!acted && !printed) return 'この結果に関わる医師として、あなたに出しています。'
  // 刷ったので basis が this-report になり、確認・指示は残っている報告だけのことがある。応答では分けられないので、どちらでも正しい文にする
  const unsure = printed && n.basis === 'this-report' && n.reviewedAt === null && n.remaining.length > 0
  const action = !acted ? '' : unsure ? `あなたは、この結果か、${others}を、確認したか、対応を指示しました。` : concernText(n, others)
  return `${action}${printed ? printedText(n, others) : ''}`
}

/** 患者に伝えたこと・渡した紙の文の前半。どの結果をもとに伝えたことかを、残る報告を含めて言う。 */
function toldText(n: UnlinkNotice, others: string): string {
  const source = n.basis === 'remaining-report' ? `${others}の結果` : n.remaining.length > 0 ? `この結果や${others}の結果` : 'この結果'
  return `${source}をもとに患者に伝えたことや、渡した紙・写しがあれば、`
}

function Relinked({ n }: { n: UnlinkNotice }) {
  if (!n.nowLinkedToThisPatient) return null
  return (
    <span>
      <strong>その後、この患者に結び付け直されています。</strong>取り違えの疑いが解けたとは限りません。
    </span>
  )
}

function remainingState(x: RemainingAfterUnlink): string {
  if (x.reviewState === 'reviewed') return x.reviewedByMe ? '確認済み（あなたが確認）' : '確認済み'
  return x.reviewState === 'pending-corrected' ? '未確認（訂正あり）' : '未確認'
}

/** 同じ検体かもしれないのに、この患者に結び付いたままの報告（取り込みメモ 6.4.1。HZ-528）。children は、報告ごとに右に置く操作。 */
function Remaining({ n, children }: { n: UnlinkNotice; children?: (x: RemainingAfterUnlink) => ReactNode }) {
  if (n.remaining.length === 0) return null
  return (
    <>
      <strong>同じ検体かもしれない別の報告が、この患者に結び付いたままです（{n.remaining.length}件）。</strong>
      {sortRemaining(n.remaining).map((x) => (
        <div key={x.reportId} className={styles.remaining}>
          <div className={styles.noticeLine}>
            <RemainingLine r={x} subject="取り消した結果">
              {remainingState(x)}。{x.toldPatient === true && <strong>患者に伝えた記録があります。</strong>}
              {x.concernsMe === false && 'この報告への対応は、今は、あなたの記録では変わりません。'}
            </RemainingLine>
            {children?.(x)}
          </div>
          <CitedVersionList versions={x} />
        </div>
      ))}
    </>
  )
}

/** 知らせの並び（13.7）：種類ごとにまとめ、取消のまとまりを上にする。各知らせの先頭にも種類の言葉を太字で置く。 */
function NoticeList({
  list,
  sending,
  onOpen,
  onOpenHistory,
  onAckBlocked,
  onAckUnlink,
}: {
  list: PendingList
  sending: string | null
  onOpen: (n: BlockedNotice | UnlinkNotice, reportId: string) => void
  onOpenHistory?: (n: UnlinkNotice) => void
  onAckBlocked: (n: BlockedNotice) => void
  onAckUnlink: (n: UnlinkNotice) => void
}) {
  if (list.unlinkNotices.length === 0 && list.blockedNotices.length === 0) return <p className={styles.message}>確かめていない知らせはありません。</p>
  return (
    <div className={styles.noticeList} aria-label={`知らせ（${list.unlinkNotices.length + list.blockedNotices.length}件）`} role="region">
      {list.unlinkNotices.length > 0 && (
        <>
          <h2 className={styles.noticeGroup}>結び付けの取消（{list.unlinkNotices.length}件）</h2>
          {list.unlinkNotices.map((n) => (
            <Notice key={`unlink:${n.reportId}:${n.linkNo}`} kind="warning">
              <div className={styles.noticeBody}>
                <span>
                  {/* 結び付け直されていれば、いまも結び付いているので「前の患者」と言わない */}
                  <strong>結び付けを取り消した結果</strong>　{n.nowLinkedToThisPatient ? '患者：' : '前の患者：'}
                  <WhoLine who={n} /> <RowIdentityMarks row={n} />
                </span>
                <span className={styles.asWritten}>
                  {`採取 ${formatDate(n.collectedOn)}　${itemsText(n.itemNames)}。${involvedText(n, belowText)}${staffText(n.unlinkedBy?.displayName)}が ${formatDateTime(n.unlinkedAt)} に結び付けを取り消しました${n.unlinkReason !== null ? `（理由：${n.unlinkReason}）` : ''}。`}
                </span>
                <CitedVersionList versions={n} withdrawn />
                <Relinked n={n} />
                <Remaining n={n}>
                  {(x) => (
                    <Button disabled={sending !== null} onClick={() => onOpen(n, x.reportId)}>
                      受付番号 {x.accessionNo} の結果を開く
                    </Button>
                  )}
                </Remaining>
                {n.remaining.length > 0 && (
                  <span>採り直した正しい検体のこともあります。結果を開いて確かめ、この患者の検体でなければ、［結び付けを確かめる］から取り消してください。{n.remaining.some((x) => x.concernsMe === true) && 'まだ判断できないときは、記録せずに残してください。担当が対応済みにできないのは、この結果に関わる医師の誰かが記録するまでです。ほかの医師が記録すると、あなたが残していても、対応済みにできるようになります。'}</span>
                )}
                <span>{toldText(n, belowText)}訂正の連絡が要るかを判断してください。</span>
                <span className={styles.noticeActs}>
                  {onOpenHistory !== undefined && citedRecords(n).length > 0 && (
                    <Button disabled={sending !== null} onClick={() => onOpenHistory(n)}>
                      患者を開いて過去の記録を見る
                    </Button>
                  )}
                  <Button disabled={sending !== null} onClick={() => onAckUnlink(n)}>
                    確かめたと記録する
                  </Button>
                </span>
              </div>
            </Notice>
          ))}
        </>
      )}
      {list.blockedNotices.length > 0 && (
        <>
          <h2 className={styles.noticeGroup}>取り込めていない訂正（{list.blockedNotices.length}件）</h2>
          {list.blockedNotices.map((n) => {
            const key = `blocked:${n.reportId}`
            const second =
              n.reason === 'identity-changed'
                ? '患者・検体の情報が前の報告と違う訂正です。この結果がこの患者のものかを、検査会社に確かめてください。'
                : '表の値は訂正の前の値です。訂正の中身は検査会社に確かめてください。'
            return (
              <Notice key={key} kind="warning">
                <div className={styles.noticeBody}>
                  <span>
                    <strong>取り込めていない訂正</strong>　<WhoLine who={n} /> <RowIdentityMarks row={n} />　<ReviewStateLabel state={n.reviewState} />
                    {n.reviewedByMe && '（あなたが確認）'}
                  </span>
                  <span>
                    採取 {formatDate(n.collectedOn)}　{n.sourceName}。検査会社の訂正が {formatDateOf(n.rejectedAt)} に届きましたが、取り込めていません（理由：
                    {blockedReasonText[n.reason] ?? '不明'}）。{second}
                  </span>
                  <span className={styles.noticeActs}>
                    <Button disabled={sending !== null} onClick={() => onOpen(n, n.reportId)}>
                      結果を開く
                    </Button>
                    <Button disabled={sending !== null} busy={sending === key} busyText="記録しています…" onClick={() => onAckBlocked(n)}>
                      確かめたと記録する
                    </Button>
                  </span>
                </div>
              </Notice>
            )
          })}
        </>
      )}
    </div>
  )
}

/** 文に当てはまる報告だけを、受付番号で名指しする。3件以上は先頭と件数（全部は上の区画で読める）。 */
function accessionsText(reports: readonly RemainingAfterUnlink[]): string {
  const sorted = sortRemaining(reports).map((x) => x.accessionNo)
  return `受付番号 ${sorted.length > 2 ? `${sorted[0]} ほか ${sorted.length - 1}件` : sorted.join(' と ')}`
}

const GONE = '記録すると、この知らせは消え、元に戻せません。'

/** 記録すると、残っている報告への対応の何が変わるか（lab-results-review.md 13.7。HZ-572）。当てはまる文だけを、当てはまる報告の受付番号で書く。 */
function AckEffects({ remaining, readable }: { remaining: readonly RemainingAfterUnlink[]; readable: boolean }) {
  if (!readable)
    return (
      <p>
        {GONE}
        <strong>残っている報告への対応を読み込めていません。</strong>［やめる］で閉じ、［一覧を読み直す］を押してください。
      </p>
    )
  const mine = remaining.filter((x) => x.concernsMe === true)
  const told = remaining.filter((x) => x.toldPatient === true)
  const both = mine.filter((x) => x.toldPatient === true)
  return (
    <>
      {/* 1つ目の文と同じ段落に続ける（段落を分けると、失敗の知らせが出たときに 1366×660 でボタンがはみ出す。LI-V22） */}
      {mine.length === 0 ? (
        <p>{GONE}</p>
      ) : (
        <p>
          {GONE}
          <strong>{accessionsText(mine)} の結果への対応を、担当が対応済みにできるようになります。</strong>
          この患者の検体でなければ、記録の前に［やめる］で閉じ、その結果を開いて［結び付けを確かめる］から取り消してください。
        </p>
      )}
      {told.length > 0 && <p>{accessionsText(told)} の結果は、患者に伝えた記録があります。伝え直しが要るかを判断してから記録してください。</p>}
      {both.length > 0 && <p>記録すると、{accessionsText(both)} の対応済みの対応は、担当の一覧の先頭に出なくなります。</p>}
    </>
  )
}

/** 結び付けの取消の知らせを確かめたと記録する窓（13.7。重い操作。最初のフォーカスは［やめる］。見本 lab-notice-confirm.html）。 */
function UnlinkAckDialog({ notice, busy, onCancel, onSend }: { notice: UnlinkNotice; busy: boolean; onCancel: () => void; onSend: (requestId: string) => Promise<string | null> }) {
  const cancelRef = useRef<HTMLButtonElement>(null)
  // 窓を開いたときに作り、送り直しでは同じものを使う（6.7 の既読は同じ requestId なら同じ結果）。
  const requestId = useRef(crypto.randomUUID())
  const [error, setError] = useState<string | null>(null)
  // 記録で何が変わるかを読めていなければ、記録させない（担当の止めを外す記録だと知らせないまま、記録させない）
  const readable = notice.remaining.every((x) => x.concernsMe !== null && x.toldPatient !== null)
  return (
    // 広い形：記録すると何が変わるかの文（スクロールしない所）が最も長く、失敗の知らせも出たとき、720px では 1366×660 で2つのボタンがはみ出す（LI-V22。#1169）
    <Dialog title="結び付けの取消の知らせを確かめたと記録する" onCancel={busy ? undefined : onCancel} initialFocus={cancelRef} wide>
      <DialogPatient
        name={notice.name}
        nameKana={notice.nameKana}
        patientNumber={<PatientNumber value={notice.patientNumber} />}
        birth={formatBirth(notice.birthDate, notice.age)}
        sex={sexLabels[notice.sex]}
      />
      <DialogContext>
        <p>
          {notice.nowLinkedToThisPatient ? '取り消した結び付けの患者です。' : '前の患者（結び付けを取り消す前の患者）です。'}
          <RowIdentityMarks row={notice} />
        </p>
      </DialogContext>
      {/* 理由（500字まで）と残っている報告は長くなるので、スクロールする区画に置く（患者・「元に戻せません」・ボタンを窓の外へ押し出さない。UI-5-1） */}
      <DialogBody label="確かめる知らせ">
        <div className={styles.noticeBody}>
          <Relinked n={notice} />
          <Remaining n={notice} />
          <span>
            検査：採取 {formatDate(notice.collectedOn)}　{itemsText(notice.itemNames)}。{involvedText(notice, remainingText)}
          </span>
          <span className={styles.asWritten}>
            {`取消：${staffText(notice.unlinkedBy?.displayName)}　${formatDateTime(notice.unlinkedAt)}${notice.unlinkReason !== null ? `（理由：${notice.unlinkReason}）` : ''}`}
          </span>
          <CitedVersionList versions={notice} withdrawn />
        </div>
      </DialogBody>
      <div className={styles.effects}>
        <AckEffects remaining={notice.remaining} readable={readable} />
        <p>{toldText(notice, remainingText)}訂正の連絡が要るかを判断してから記録してください。</p>
      </div>
      {error !== null && <Notice kind="error">{error}</Notice>}
      <DialogActions
        cancel={
          <Button ref={cancelRef} onClick={onCancel} disabled={busy}>
            やめる
          </Button>
        }
        action={
          <Button
            variant="heavy"
            busy={busy}
            busyText="記録しています…"
            disabled={!readable}
            onClick={() => {
              setError(null)
              void onSend(requestId.current).then(setError)
            }}
          >
            記録する
          </Button>
        }
      />
    </Dialog>
  )
}
