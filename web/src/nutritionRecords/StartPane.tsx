// 栄養指導の記録を書き始める前（docs/specs/nutrition-records.md 15.4）：自分の書きかけの並びと、受付・依頼の選び。
// 依頼の結び付けは後から変えられない（ADR-0053）ので、受付・依頼・患者を1つの画面に並べてから書き始める。
import { useEffect, useRef } from 'react'
import { WrittenText } from '../nutritionRequests/RequestParts'
import { isEncounterStatus } from '../reception/api'
import { formatServiceDate } from '../reception/format'
import { useStatusLabels } from '../reception/statusLabelsContext'
import { Button, formatDate, formatTime, Notice, StateLabel } from '../ui'
import type { EncounterView, Linkable, LinkableItem, OpenDraft, RequestLink } from './api'
import styles from './nutrition.module.css'
import { dateTimeNear, encounterText, isAfter, requestText, staffName } from './text'

export type DraftRow = Pick<OpenDraft, 'recordId' | 'versionNumber' | 'draftStartedAt' | 'lastDraftedAt' | 'nutritionRequest'>

/** 自分の書きかけの行（15.4 の0）。chosen は、依頼の画面で選んで来た依頼（その依頼と違う書きかけに印を付ける。HZ-532）。 */
export function DraftRows({ rows, encounterOf, chosen, now, onOpen }: { rows: readonly DraftRow[]; encounterOf: (row: DraftRow) => EncounterView | null; chosen: string | null; now: string; onOpen: (row: DraftRow) => void }) {
  return (
    <ul className={styles.rows}>
      {rows.map((d) => {
        const e = encounterOf(d)
        return (
          <li key={`${d.recordId}:${d.versionNumber}`}>
            <span className={styles.line}>
              {e !== null && (
                <span>
                  {formatServiceDate(e.serviceDate)} {formatTime(e.acceptedAt)} 受付　{e.departmentName ?? '診療科は未記入'}
                </span>
              )}
              <StateLabel kind="draft">{d.versionNumber >= 2 ? `訂正の下書き（第${d.versionNumber}版）` : '下書き'}</StateLabel>
              {chosen !== null && <span className={styles.caution}>{d.nutritionRequest === null ? '依頼なしの書きかけ' : '別の依頼の書きかけ'}</span>}
              <span>{d.nutritionRequest === null ? '依頼なし' : `依頼：${requestText(d.nutritionRequest, now)}`}</span>
              <span>{d.draftStartedAt === null ? `最後に保存 ${dateTimeNear(d.lastDraftedAt, now)}` : `書き始め ${dateTimeNear(d.draftStartedAt, now)}`}</span>
            </span>
            <Button onClick={() => onOpen(d)}>開く</Button>
          </li>
        )
      })}
    </ul>
  )
}

type DraftsProps = {
  link: Linkable
  /** 依頼の画面で選んで来た依頼（なければ null）。 */
  chosen: LinkableItem | null
  today: readonly EncounterView[]
  onOpen: (d: OpenDraft) => void
  onNew: () => void
}

export function DraftsPane({ link, chosen, today, onOpen, onNew }: DraftsProps) {
  const now = link.serverNow
  const blocked = today.filter((e) => link.myOpenDrafts.some((d) => d.encounter.encounterId === e.encounterId))
  const link_: RequestLink | null = chosen
  return (
    <div className={styles.pad} data-focus="drafts" tabIndex={-1}>
      {link_ !== null ? (
        <Notice kind="warning">選んだ依頼（{requestText(link_, now)}）とは別の書きかけがあります。選んだ依頼の指導を、この書きかけに書かないでください。</Notice>
      ) : (
        <Notice kind="info">この患者には、あなたの書きかけの記録があります。同じ指導の続きなら、書きかけを開いてください。</Notice>
      )}
      <DraftRows
        rows={link.myOpenDrafts}
        encounterOf={(row) => link.myOpenDrafts.find((d) => d.recordId === row.recordId)?.encounter ?? null}
        chosen={chosen === null ? null : chosen.nutritionRequestId}
        now={now}
        onOpen={(row) => {
          const d = link.myOpenDrafts.find((x) => x.recordId === row.recordId)
          if (d !== undefined) onOpen(d)
        }}
      />
      <div className={styles.line}>
        <Button onClick={onNew}>別の指導の記録を新しく書く</Button>
      </div>
      {blocked.map((e) => (
        <p key={e.encounterId}>本日 {formatTime(e.acceptedAt)} の受付では、この書きかけを確定するか破棄するまで、新しい記録を書き始められません。</p>
      ))}
    </div>
  )
}

/** 選んだ受付の記録（あるかどうかと、別の職員の書きかけ）。 */
export type EncounterSummary = { readonly finalizedCount: number; readonly otherAuthors: readonly string[] }

type StartProps = {
  link: Linkable
  /** 自動で決めた受付（今日の受付が1つ）。選ばせるときは null。 */
  autoEncounter: EncounterView | null
  /** 選ばせる受付。 */
  choices: readonly EncounterView[]
  picked: string | null
  onPick: (encounterId: string) => void
  /** ［別の日の受付を選ぶ］を出すか。 */
  canShowOthers: boolean
  onShowOthers: () => void
  request: string | null | undefined
  onRequest: (id: string | null) => void
  encounter: EncounterView | null
  summary: EncounterSummary | null
  onOpenDraft: (encounterId: string, recordId: string) => void
  onShowRecords: () => void
  onOpenWorklist: () => void
}

export function StartPane(p: StartProps) {
  const now = p.link.serverNow
  const labels = useStatusLabels()
  const withoutRef = useRef<HTMLDivElement>(null)
  const without = p.request === null
  // 「依頼なし」の注意は選んだ行の下に出る。依頼の目的が長いと画面の下に隠れるので、見える所まで面を送る（15.4 の2。フォーカスは選んだラジオに残す）
  useEffect(() => {
    if (without) withoutRef.current?.scrollIntoView?.({ block: 'nearest' })
  }, [without])
  const statusText = (s: string) => (isEncounterStatus(s) ? labels[s] : `不明な状態（${s}）`)
  const draftIn = (encounterId: string) => p.link.myOpenDrafts.find((d) => d.encounter.encounterId === encounterId)
  if (p.link.encounters.length === 0)
    return (
      <div className={styles.pad}>
        <Notice kind="warning">
          この患者には、本日と14日前までの受付がないため、記録を書き始められません。受付をした後に［読み直す］を押してください。15日以上前の指導は、この方法では書けません（今日の受付に書くと、今日の指導として残ります）。
        </Notice>
      </div>
    )
  const showOthers = p.canShowOthers && <Button onClick={p.onShowOthers}>別の日の受付を選ぶ</Button>
  return (
    <div className={styles.pad}>
      <section className={styles.card} aria-label="指導した受付">
        <h2 tabIndex={-1} data-focus="start">
          指導した受付
        </h2>
        {p.autoEncounter !== null ? (
          <p className={styles.line}>
            <span>{encounterText(p.autoEncounter, now)}</span>
            <StateLabel kind="plain">{statusText(p.autoEncounter.status)}</StateLabel>
            {showOthers}
          </p>
        ) : (
          <>
            <fieldset className={styles.picks}>
              <legend className="visually-hidden">指導した受付を選んでください</legend>
              {p.choices.map((e) => {
                const mine = draftIn(e.encounterId)
                return (
                  <div key={e.encounterId}>
                    <label className={p.picked === e.encounterId ? `${styles.pick} ${styles.on}` : styles.pick}>
                      <input type="radio" name="nutrition-encounter" checked={p.picked === e.encounterId} disabled={mine !== undefined} onChange={() => p.onPick(e.encounterId)} />
                      <span>
                        {encounterText(e, now)}　{statusText(e.status)}
                      </span>
                    </label>
                    {mine !== undefined && (
                      <p className={styles.under}>
                        あなたの書きかけがあります。確定するか破棄するまで、この受付では書き始められません。
                        <Button onClick={() => p.onOpenDraft(e.encounterId, mine.recordId)}>書きかけの記録を開く</Button>
                      </p>
                    )}
                  </div>
                )
              })}
            </fieldset>
            {showOthers}
          </>
        )}
        {p.summary !== null && p.summary.finalizedCount > 0 && (
          <p className={styles.line}>
            この受付には、確定した記録が {p.summary.finalizedCount}件あります。
            <Button onClick={p.onShowRecords}>確定した記録を見る</Button>
          </p>
        )}
        {p.summary !== null && p.summary.otherAuthors.length > 0 && <p>この受付に、下書きあり（{p.summary.otherAuthors.join('、')}）</p>}
      </section>
      <section className={styles.card} aria-label="どの依頼の指導か">
        <h2>どの依頼の指導ですか（書き始めた後は変えられません）</h2>
        <fieldset className={styles.picks}>
          <legend className="visually-hidden">依頼か「依頼なし」を選んでください</legend>
          {p.link.items.map((i) => (
            <RequestPick key={i.nutritionRequestId} item={i} on={p.request === i.nutritionRequestId} encounter={p.encounter} now={now} onPick={() => p.onRequest(i.nutritionRequestId)} onOpenDraft={p.onOpenDraft} />
          ))}
          <div ref={withoutRef}>
            <label className={without ? `${styles.pick} ${styles.on}` : styles.pick}>
              <input type="radio" name="nutrition-request" checked={without} onChange={() => p.onRequest(null)} />
              <b>依頼なし</b>
            </label>
            {without && <WithoutRequest link={p.link} onOpenWorklist={p.onOpenWorklist} />}
          </div>
        </fieldset>
      </section>
    </div>
  )
}

function RequestPick({ item, on, encounter, now, onPick, onOpenDraft }: { item: LinkableItem; on: boolean; encounter: EncounterView | null; now: string; onPick: () => void; onOpenDraft: (encounterId: string, recordId: string) => void }) {
  const late = isAfter(item, encounter)
  const mine = item.records.myDrafts
  const others = item.records.otherDraftAuthors
  return (
    <div>
      <label className={on && !late ? `${styles.pick} ${styles.on}` : styles.pick}>
        <input type="radio" name="nutrition-request" checked={on && !late} disabled={late} onChange={onPick} />
        <span>
          <b>
            <WrittenText text={item.purpose} />
          </b>
          <span className={styles.row2}>
            {staffName(item.requestedBy)}　{dateTimeNear(item.finalizedAt, now)} 確定　依頼を出した受付 {formatServiceDate(item.serviceDate)}
          </span>
          {item.records.finalizedCount > 0 && <span className={styles.row2}>確定した記録が {item.records.finalizedCount}件あります</span>}
          {mine.length > 0 && <span className={styles.row2}>あなたの書きかけがあります（{mine.map((d) => `${formatDate(d.serviceDate)} の受付`).join('、')}）</span>}
          {others.length > 0 && <span className={styles.row2}>別の管理栄養士（{others.map(staffName).join('、')}）の書きかけがあります</span>}
          {late && <span className={styles.row2}>この受付の後に出された依頼です</span>}
        </span>
      </label>
      {on &&
        !late &&
        mine.slice(0, 1).map((d) => (
          <p key={d.recordId} className={styles.under}>
            この依頼には、{formatDate(d.serviceDate)} の受付にあなたの書きかけがあります。同じ指導なら、新しく書かずに書きかけを開いてください。
            <Button onClick={() => onOpenDraft(d.encounterId, d.recordId)}>書きかけの記録を開く</Button>
          </p>
        ))}
    </div>
  )
}

/** 「依頼なし」を選んだときだけの知らせ（15.4 の2）。止めない（依頼のない指導は REQ-306 の1 で認めている）。 */
function WithoutRequest({ link, onOpenWorklist }: { link: Linkable; onOpenWorklist: () => void }) {
  return (
    <div className={styles.underNotices}>
      {link.items.length > 0 && <Notice kind="warning">この患者には、引き受けた依頼が {link.items.length}件あります。その依頼の指導なら、依頼を選んでください。</Notice>}
      {link.notAcceptedCount > 0 && (
        <Notice kind="warning">
          この患者には、まだ引き受けていない依頼が {link.notAcceptedCount}件あります。その依頼の指導なら、先に依頼を引き受けてください。{' '}
          <Button onClick={onOpenWorklist}>栄養指導の一覧を開く</Button>
        </Notice>
      )}
      {link.cancelledCount > 0 && <Notice kind="warning">この患者の依頼が {link.cancelledCount}件、取消されています。取消された依頼の内容で指導していないか確かめてください。</Notice>}
    </div>
  )
}
