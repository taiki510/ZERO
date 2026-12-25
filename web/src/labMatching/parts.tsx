// LM2・LM3 で共通の表示（docs/specs/lab-results-import.md 13.7 の「今の状態の文」・lab-results-review.md 13.12）。
import type { ReactNode, Ref } from 'react'
import type { PatientId } from '../patients/api'
import { Button, formatDate, formatDateTime, formatTime, Notice, PatientNumber } from '../ui'
import { RemainingLine } from '../labResults/SameSpecimenNotices'
import { sameGroundsText, type SameSpecimenUnlink } from '../labResults/sameSpecimen'
import { liveLink, unlinked, type FoundReport, type LinkedPatient, type RemainingAtPatient, type RemainingLink, type ReportLink } from './api'
import styles from './labMatching.module.css'
import type { FreshRead } from './reader'
import { actorText, staffText } from './text'

type Named = Pick<LinkedPatient, 'patientNumber' | 'name'>

/** 患者を名指す形。いつも患者IDと氏名で書く（氏名も読みも同じ患者がいる。HZ-010）。 */
export function Who({ patient }: { patient: Named }) {
  return (
    <strong>
      患者ID <PatientNumber value={patient.patientNumber} />　{patient.name}
    </strong>
  )
}

/** 知らせの列。操作の結果が出たらここへフォーカスを移す（UI-6-9・7-6）。 */
export function NoticeArea({ ref, children }: { ref?: Ref<HTMLDivElement>; children: ReactNode }) {
  return (
    <div ref={ref} tabIndex={-1} className={styles.notices}>
      {children}
    </div>
  )
}

/**
 * 「この結果は、患者ID …に結び付いています。架空 美咲が 15:24 に結び付けました。確認する医師：…」
 * withDate：いまの操作の前後の話ではないとき（いつ結び付いたか分からない報告を開いたとき）は、日付も書く。
 */
export function LinkedSentence({ link, withDate = false }: { link: ReportLink; withDate?: boolean }) {
  const at = withDate ? formatDateTime(link.linkedAt) : formatTime(link.linkedAt)
  return (
    <>
      この結果は、
      <Who patient={link.patient} />（{formatDate(link.patient.birthDate)}）に結び付いています。
      {link.method === 'auto' ? `${at} に自動で結び付きました。` : `${actorText(link.linkedBy, link.byMe)}が ${at} に結び付けました。`}確認する医師：{staffText(link.reviewer)}
    </>
  )
}

/** 「架空 美咲が 2026/12/22 15:30 に取り消しました。理由：…」。前の職員が書いた理由を、次の職員が決める場所で見せる（HZ-528）。 */
function Unlinked({ link }: { link: ReportLink }) {
  const undo = link.unlink
  if (undo === null) return null
  return (
    <>
      {actorText(undo.unlinkedBy, undo.byMe)}が {formatDateTime(undo.unlinkedAt)} に取り消しました。理由：{undo.reason}
    </>
  )
}

/** 患者を選ぶ前：この報告の、取り消した結び付けのすべて（13.6）。 */
export function PastUnlinked({ links }: { links: readonly ReportLink[] }) {
  const past = unlinked(links)
  if (past.length === 0) return null
  return (
    <Notice kind="warning">
      <span className={styles.stack}>
        {past.map((l) => (
          <span key={l.linkNo} className={styles.breakAll}>
            前に結び付けを取り消しています：
            <Who patient={l.patient} />（{formatDate(l.patient.birthDate)}）。
            <Unlinked link={l} />
          </span>
        ))}
      </span>
    </Notice>
  )
}

/** 選んだ患者と、窓 LC1 の患者：この患者との結び付けが前に取り消されていること（13.6・13.7）。 */
export function UnlinkedBefore({ links, patientId }: { links: readonly ReportLink[]; patientId: PatientId }) {
  const past = unlinked(links, patientId)
  if (past.length === 0) return null
  return (
    <Notice kind="warning">
      <span className={styles.stack}>
        <strong>この患者との結び付けは、前に取り消されています。</strong>
        {past.map((l) => (
          <span key={l.linkNo} className={styles.breakAll}>
            <Unlinked link={l} />
          </span>
        ))}
      </span>
    </Notice>
  )
}

/**
 * 選んだ患者と、窓 LC1 の患者：同じ検体かもしれない別の報告で、この患者との結び付けが前に取り消されていること（6.2.1・13.6・13.7。HZ-528）。
 * 結び付け直されていないときは何も足さない（別の患者に結び付いているかは応答にない。推測で書かない）。
 */
export function SameSpecimenUnlinked({ undone }: { undone: readonly SameSpecimenUnlink[] }) {
  if (undone.length === 0) return null
  return (
    <Notice kind="warning">
      <span className={styles.stack}>
        <strong>同じ検体かもしれない別の報告で、この患者との結び付けが前に取り消されています。</strong>
        {undone.map((u) => (
          <span key={u.linkId} className={styles.breakAll}>
            受付番号 {u.accessionNo}（{u.sourceName}、採取 {formatDate(u.collectedOn)}。{sameGroundsText(u)}）：{actorText(u.unlinkedBy, u.byMe)}が {formatDateTime(u.unlinkedAt)} に取り消しました。理由：{u.reason}
            {u.nowLinkedToThisPatient && <strong className={styles.block}>受付番号 {u.accessionNo} の報告は、その後、この患者に結び付け直されています。</strong>}
          </span>
        ))}
        <span>この患者の検体か分からないときは、結び付けずに検査会社に問い合わせてください。</span>
      </span>
    </Notice>
  )
}

/** 残る報告の、結び付けた方法と医師の確認（13.9）。 */
function remainingFacts(r: RemainingLink): string {
  const method = r.method === 'auto' ? '自動で結び付き' : r.method === 'manual' ? `${actorText(r.linkedBy, r.byMe)}が手で結び付け` : `不明な方法（${r.method}）で結び付き`
  const review = r.reviewState === 'reviewed' ? '医師が確認済み' : r.reviewState === 'pending-corrected' ? '訂正の後の値は、医師がまだ確認していない' : '医師はまだ確認していない'
  return `${method}。${review}。`
}

/** 窓 LC2：この結び付けを取り消しても、同じ検体かもしれない別の報告が残ること（6.4.1・13.9。HZ-528）。全部を出す。 */
export function RemainsAfterUnlink({ remaining }: { remaining: readonly RemainingLink[] }) {
  if (remaining.length === 0) return null
  return (
    <Notice kind="warning">
      <span className={styles.stack}>
        <strong>この結び付けを取り消しても、同じ検体かもしれない別の報告は、この患者に結び付いたままです（{remaining.length}件）。</strong>
        {remaining.map((r) => (
          <RemainingLine key={r.reportId} r={r}>
            {remainingFacts(r)}
          </RemainingLine>
        ))}
        <span>採り直した正しい検体のこともあります。取り消した後に、その報告を開いて確かめてください。</span>
      </span>
    </Notice>
  )
}

/** 取り消した後の LM3：前の患者に残っている、同じ検体かもしれない別の報告（6.4.1・13.9。HZ-528）。 */
export function RemainsAtPatient({ group, onOpenReport }: { group: RemainingAtPatient; onOpenReport: (reportId: string) => void }) {
  const { patient, reports } = group
  return (
    <Notice kind="warning">
      <span className={styles.stack}>
        <strong>
          同じ検体かもしれない別の報告が、前の患者（患者ID <PatientNumber value={patient.patientNumber} />　{patient.name}）に結び付いたままです（{reports.length}件）。
        </strong>
        {reports.map((r) => (
          <span key={r.reportId} className={styles.stack}>
            <RemainingLine r={r}>{remainingFacts(r)}</RemainingLine>
            <Button onClick={() => onOpenReport(r.reportId)}>受付番号 {r.accessionNo} の報告を開く</Button>
          </span>
        ))}
        <span>採り直した正しい検体のこともあります。この患者の検体でないと確かめられたら、その報告も取り消してください。分からないときは検査会社に問い合わせてください。</span>
      </span>
    </Notice>
  )
}

/** 「選んだ患者（患者ID …）ではありません。」。別の患者に結び付いているのを、自分の操作の結果と読ませない。 */
function NotChosen({ chosen }: { chosen: Named }) {
  return (
    <strong>
      選んだ患者（患者ID <PatientNumber value={chosen.patientNumber} />　{chosen.name}）ではありません。
    </strong>
  )
}

export type Target =
  /** 窓 LC1 に出していた患者。 */
  | { readonly after: 'link'; readonly chosen: Named & { readonly patientId: PatientId } }
  /** 窓 LC2 に出していた結び付け。 */
  | { readonly after: 'unlink'; readonly linkNo: number; readonly patient: Named & { readonly birthDate: string } }

/**
 * 今の状態の文（13.7 の表）。結果が分からないまま窓を閉じた後と、前の操作が先に記録されていたときに、報告を読み直して出す。
 * 結び付いていないときも「結び付いていません」と言い切らない：送った操作が、まだサーバーで処理の途中のことがある。
 */
export function CurrentState({ lead, target, read, busy, onReload, onOpenReport }: { lead: string | null; target: Target; read: FreshRead; busy: boolean; onReload: () => void; onOpenReport?: () => void }) {
  const { kind, body, linked } = describe(target, read)
  return (
    <Notice kind={lead !== null && kind === 'info' ? 'warning' : kind}>
      <span className={styles.stack}>
        {lead !== null && <span>{lead}</span>}
        <span>{body}</span>
        <span className={styles.line}>
          <Button onClick={onReload} busy={busy} busyText="読み直しています…">
            今の状態を読み直す
          </Button>
          {linked && onOpenReport !== undefined && <Button onClick={onOpenReport}>報告を開く</Button>}
        </span>
      </span>
    </Notice>
  )
}

function describe(target: Target, read: FreshRead): { kind: 'error' | 'warning' | 'info'; body: ReactNode; linked: boolean } {
  if (read.kind !== 'ok') return { kind: 'error', body: 'いまの状態を確かめられませんでした。送った操作が、記録されていることがあります。', linked: false }
  const live = liveLink(read.detail)
  const at = formatTime(read.at)
  if (target.after === 'link') {
    if (live === null)
      return {
        kind: 'warning',
        body: (
          <>
            {at} の時点では、どの患者にも結び付いていません。<strong>送った操作が、後から記録されることがあります。</strong>
            患者を間違えて送ったときは、少し待ってから読み直して確かめてください。
          </>
        ),
        linked: false,
      }
    const same = live.patient.patientId === target.chosen.patientId
    return {
      kind: same ? 'info' : 'warning',
      body: (
        <>
          {!same && <NotChosen chosen={target.chosen} />}
          <LinkedSentence link={live} />
        </>
      ),
      linked: true,
    }
  }
  if (live?.linkNo === target.linkNo)
    return {
      kind: 'warning',
      body: (
        <>
          {at} の時点では、まだ <Who patient={target.patient} />（{formatDate(target.patient.birthDate)}）に結び付いています。送った取消が、後から記録されることがあります。
        </>
      ),
      linked: false,
    }
  const undo = read.detail.links.find((l) => l.linkNo === target.linkNo)?.unlink ?? null
  return {
    // 別の患者に結び付け直されていれば、注意の形にする。
    kind: live === null ? 'info' : 'warning',
    body: (
      <>
        <Who patient={target.patient} />（{formatDate(target.patient.birthDate)}）との結び付けは、取り消されています。
        {undo !== null && `${actorText(undo.unlinkedBy, undo.byMe)}が ${formatTime(undo.unlinkedAt)} に取り消しました。理由：${undo.reason}`}
        {live !== null && (
          <span className={styles.block}>
            <LinkedSentence link={live} />
          </span>
        )}
      </>
    ),
    linked: false,
  }
}

/** 409 の後の文（13.7）：別の操作が先に記録されていた。いまの操作は記録していない。 */
export function AlreadyLinked({ link, chosen }: { link: ReportLink; chosen: Named & { readonly patientId: PatientId } }) {
  const same = link.patient.patientId === chosen.patientId
  return (
    <span>
      {!same && <NotChosen chosen={chosen} />}
      この結果は、{actorText(link.linkedBy, link.byMe)}が先に結び付けています（{formatTime(link.linkedAt)}。
      <Who patient={link.patient} />
      ）。いまの操作では記録していません。確認する医師：{staffText(link.reviewer)}
    </span>
  )
}

/** 409 already-unlinked の後の文（13.9）。理由は、記録されたものを出す（いま書いた理由で記録したと読ませない）。 */
export function AlreadyUnlinked({ link, live }: { link: ReportLink; live: ReportLink | null }) {
  const undo = link.unlink
  if (undo === null) return <span>この結び付けは、先に取り消されています。いまの操作では記録していません。</span>
  return (
    <span className={styles.stack}>
      <span>
        この結び付けは、{actorText(undo.unlinkedBy, undo.byMe)}が先に取り消しています（{formatTime(undo.unlinkedAt)}）。いまの操作では記録していません。
      </span>
      <span>記録された理由：{undo.reason}</span>
      {live !== null && (
        <span>
          <LinkedSentence link={live} />
        </span>
      )}
    </span>
  )
}

/**
 * 患者・検体の情報が違う訂正が届いている報告の注意（HZ-540。lab-results-review.md 13.12）。
 * short は取消の窓の短い形（13.9）。最後の括弧は、値の表が出ている画面だけに付ける。
 */
export function IdentityChanged({ short = false, withValues = false }: { short?: boolean; withValues?: boolean }) {
  return (
    <Notice kind="warning">
      <strong>患者・検体の情報が違う訂正が届いています。検体の取り違えの疑いがあります。</strong>
      {!short && '検査会社に確かめ、前の患者の結果でないと分かったら、結び付けを理由つきで取り消してください。'}
      取り消した報告を、別の患者に結び付け直さないでください{withValues ? '（表の値は、検査会社が誤りとした値です）' : ''}。
    </Notice>
  )
}

/** 同じ受付番号の報告が複数の検査会社にあるときの選び（自動でどちらかを開かない）。 */
export function ReportChoices({ found, onOpenReport }: { found: readonly FoundReport[]; onOpenReport: (reportId: string) => void }) {
  return (
    <span className={styles.stack} role="group" aria-label="同じ受付番号の報告">
      <span>同じ受付番号の報告が {found.length}件あります。開く報告を選んでください。</span>
      {found.map((f) => (
        <Button key={f.reportId} onClick={() => onOpenReport(f.reportId)}>
          {f.sourceName}　採取 {formatDate(f.collectedOn)} の報告を開く
        </Button>
      ))}
    </span>
  )
}
