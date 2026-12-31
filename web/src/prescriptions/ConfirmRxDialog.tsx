// 処方の確定の窓（画面P3。docs/specs/prescriptions-ui.md 5節）と、訂正の形（14.5）。見本 design/mocks/pc-correct-confirm.html。
// 中身はサーバーから読み直した下書き（confirm.draft）だけで出す。確定の要求は、この下書きの版・試み・revision を指す（UI-5-2）。
import { useLayoutEffect, useRef } from 'react'
import type { PatientDetail } from '../patients/api'
import { formatBirth, sexLabels } from '../patients/format'
import type { EncounterDetail, StatusLabels } from '../reception/api'
import { Button, Dialog, DialogActions, DialogBody, DialogCannot, DialogCompare, DialogContext, DialogPatient, Mark, Notice, PatientNumber, ZeroLook } from '../ui'
import type { DraftBase, FinalizeBody, MyRxDraft, ReviewLine, RxLine } from './api'
import { changedParts, changesTitle, copiedFromText, copySourceGoneText, diffLines, dispensingText, encounterLineText, fullText, viewOfLine } from './correctionText'
import { durationText, perLabels, quantityText, timedText, totalText } from './format'
import type { CreateDoubt } from './PrescriptionPanel'
import { KeepPairs } from './KeepPairs'
import panelStyles from './PrescriptionPanel.module.css'
import styles from './RxDialogs.module.css'

export type ConfirmRxState = {
  readonly prescriptionId: string
  readonly draft: MyRxDraft
  readonly requestId: string
  readonly acks: readonly number[]
  readonly phase: 'confirm' | 'sending' | 'unknown'
  /** 結果が分からない間の文。 */
  readonly notice: string | null
  /** 結果が分からない確定の本文。あるあいだは、これと同じ本文だけを送る（PU-12）。 */
  readonly sent: FinalizeBody | null
}

type Props = {
  confirm: ConfirmRxState
  patient: PatientDetail
  encounter: EncounterDetail
  statusLabels: StatusLabels
  today: string
  allergyText: string
  /** 写した元の処方が、写す元の一覧に今はない（訂正・取消された。窓を開いた後に分かることもある。HZ-140）。 */
  sourceGone: boolean
  /** 処方を作る・写す操作の今（見比べる件数に足りないものがあるかもしれない。#821）。 */
  createDoubt: CreateDoubt
  /** この受付のほかの確定した処方の件数。一覧を読めていなければ null（「0件」と読ませない）。 */
  otherFinalized: number | null
  otherDrafts: number
  onAck: (lineNo: number, checked: boolean) => void
  onCancel: () => void
  onSend: () => void
}

export function ConfirmRxDialog({ confirm, patient, encounter, statusLabels, today, allergyText, sourceGone, createDoubt, otherFinalized, otherDrafts, onAck, onCancel, onSend }: Props) {
  const d = confirm.draft
  const correction = d.versionNumber > 1
  const flagged = d.review.filter((r) => r.noteHasQuantity).map((r) => r.lineNo)
  const missing = flagged.filter((n) => !confirm.acks.includes(n))
  const sending = confirm.phase === 'sending'
  const unknown = confirm.sent !== null
  const now = `第${d.versionNumber}版`
  // 写した元がない注意が、窓を開いた後に届いた：下へ送っていても見えるよう、区画を先頭まで送る（フォーカスは動かさない）
  const contentRef = useRef<HTMLDivElement>(null)
  useLayoutEffect(() => {
    const pane = sourceGone ? contentRef.current?.parentElement : null
    if (pane != null) pane.scrollTop = 0
  }, [sourceGone])
  return (
    <ZeroLook>
      <Dialog title={correction ? '処方の訂正を確定する' : '処方を確定する'} onCancel={sending ? undefined : onCancel} focusTitle fit>
        <DialogPatient
          label="対象の患者："
          name={patient.name}
          nameKana={patient.nameKana}
          patientNumber={<PatientNumber value={patient.patientNumber} />}
          birth={formatBirth(patient.birthDate, patient.age)}
          sex={sexLabels[patient.sex]}
          marks={patient.hasSameKana ? <Mark kind="identity">同じ読みの患者あり</Mark> : undefined}
        />
        <DialogContext>
          <p className={styles.line}>{encounterLineText(encounter, today, statusLabels)}</p>
          <p className={`rx-confirm-allergy ${styles.line}`}>{allergyText}</p>
        </DialogContext>
        {correction && d.base !== null ? (
          <p className={styles.strong}>
            {`${dispensingText(d.base.dispensing)}　第${d.base.versionNumber}版 → ${dispensingText(d.dispensing)}　${now}（第${d.base.versionNumber}版は「訂正済み」として残り、書き換えられません）。受付の状態は変わりません。`}
          </p>
        ) : (
          <>
            <p className={styles.line}>
              {dispensingText(d.dispensing)}
              {d.copiedFrom !== null && `　${copiedFromText(d.copiedFrom)}`}
            </p>
            <p className={styles.line}>確定すると、この処方は書き換えられません（直すときは訂正として新しい版になります）。受付の状態は変わりません。</p>
          </>
        )}
        <DialogBody label="確定する内容">
          <div className={styles.content} ref={contentRef}>
            {/* 区画の外に留めると、1366×660 で内容の区画が 96px を下回る（87px。#821 の決定）ので、区画の先頭に置く */}
            {sourceGone && <Notice kind="warning">{copySourceGoneText}</Notice>}
            {correction && (
              <>
                <h3 className={styles.sectionTitle}>訂正の理由</h3>
                <p className={styles.reasonText}>{d.correctionReason ?? ''}</p>
              </>
            )}
            {correction && d.base !== null && <Changes base={d.base} draft={d} />}
            {correction && <h3 className={styles.sectionTitle}>{now}の全体（確定する内容）</h3>}
            <table className={styles.table}>
              <thead>
                <tr>
                  <th scope="col">行</th>
                  <th scope="col">薬</th>
                  <th scope="col">1回量</th>
                  <th scope="col">1日量</th>
                  <th scope="col">投与総量</th>
                  <th scope="col">用法</th>
                  <th scope="col">日数</th>
                </tr>
              </thead>
              <tbody>
                {d.lines.map((l) => (
                  <ConfirmRow
                    key={l.lineNo}
                    line={l}
                    review={d.review.find((x) => x.lineNo === l.lineNo) ?? null}
                    acked={confirm.acks.includes(l.lineNo)}
                    disabled={sending || unknown}
                    onAck={(checked) => onAck(l.lineNo, checked)}
                  />
                ))}
              </tbody>
            </table>
            <DialogCompare title="見比べるための内容（確定するものではありません）">
              <p className={styles.line}>
                この受付の他の処方（見比べるため）：
                {otherFinalized === null || createDoubt === 'unread'
                  ? '確かめられていません（処方の一覧を読み込めていません）。'
                  : `確定 ${otherFinalized} 件・あなたの下書き ${Math.max(otherDrafts, 0)} 件${createDoubt === 'unsure' ? '。' : ''}`}
                {createDoubt === 'unsure' && '前の操作で処方を作れたか確かめられていません。'}
              </p>
            </DialogCompare>
          </div>
        </DialogBody>
        {confirm.notice !== null && !sending && <Notice kind="warning">{confirm.notice}</Notice>}
        {missing.length > 0 && <DialogCannot>{`確定できない理由：${missing.map((n) => `行${n}の補足の量を確かめていません`).join('／')}`}</DialogCannot>}
        <DialogActions
          cancel={
            <Button disabled={sending} onClick={onCancel}>
              やめる
            </Button>
          }
          action={
            unknown ? (
              <Button variant="heavy" busy={sending} busyText="確かめています…" onClick={onSend}>
                確定されたか確かめる
              </Button>
            ) : (
              <Button variant="heavy" busy={sending} busyText="確定しています…" disabled={missing.length > 0} onClick={onSend}>
                {correction ? '訂正を確定する' : '確定する'}
              </Button>
            )
          }
        />
      </Dialog>
    </ZeroLook>
  )
}

/** 元の版からの変更（14.5）。院外・院内の違いは表の先頭の行に出す（薬の行だけを見て「同じ」と読ませない。HZ-560・HZ-561）。 */
function Changes({ base, draft }: { base: DraftBase; draft: MyRxDraft }) {
  const lines = diffLines(base.lines.map(viewOfLine), draft.lines.map(viewOfLine)).filter((x) => x.kind !== 'same')
  const dispensingChanged = base.dispensing !== draft.dispensing
  const title = changesTitle(base.versionNumber, dispensingChanged, lines.length)
  if (title === null) return <p className={styles.line}>{`院外・院内も、薬の行も、第${base.versionNumber}版と同じです。`}</p>
  return (
    <>
      <h3 className={styles.sectionTitle}>{title}</h3>
      <table className={styles.table}>
        <thead>
          <tr>
            <th scope="col">所</th>
            <th scope="col">第{base.versionNumber}版（元）</th>
            <th scope="col">第{draft.versionNumber}版（確定する内容）</th>
          </tr>
        </thead>
        <tbody>
          {dispensingChanged && (
            <tr>
              <td>院外・院内　変更あり</td>
              <td>{dispensingText(base.dispensing)}</td>
              <td className={styles.next}>{dispensingText(draft.dispensing)}</td>
            </tr>
          )}
          {lines.map((x, i) => {
            if (x.kind === 'added')
              return (
                <tr key={i}>
                  <td>{x.next.drug}　足した行</td>
                  <td>（なし）</td>
                  <td className={styles.next}>
                    <KeepPairs>{fullText({ ...x.next, drug: '' })}</KeepPairs>
                  </td>
                </tr>
              )
            if (x.kind === 'removed')
              return (
                <tr key={i}>
                  <td>{x.base.drug}　消した行</td>
                  <td>
                    <KeepPairs>{fullText({ ...x.base, drug: '' })}</KeepPairs>
                  </td>
                  <td className={styles.next}>（なし）</td>
                </tr>
              )
            const parts = changedParts(x.base, x.next)
            return (
              <tr key={i}>
                <td>{x.next.drug}　変更あり</td>
                <td>
                  <KeepPairs>{parts.base}</KeepPairs>
                </td>
                <td className={styles.next}>
                  <KeepPairs>{parts.next}</KeepPairs>
                </td>
              </tr>
            )
          })}
        </tbody>
      </table>
    </>
  )
}

function ConfirmRow({ line, review, acked, disabled, onAck }: { line: RxLine; review: ReviewLine | null; acked: boolean; disabled: boolean; onAck: (checked: boolean) => void }) {
  const cell = (q: ReviewLine['once'] | undefined) =>
    q === undefined ? (
      '—'
    ) : (
      <>
        {q.kind !== 'none' && q.entered ? (
          <strong>
            <KeepPairs>{quantityText(q)}</KeepPairs>
          </strong>
        ) : (
          <KeepPairs>{quantityText(q)}</KeepPairs>
        )}
        {q.kind !== 'none' && q.entered && <small>　入れた量</small>}
      </>
    )
  const ingredient = review?.ingredient
  return (
    <>
      <tr>
        <td>{line.lineNo}</td>
        <td>
          {line.drugName}（{line.drugCode}）
        </td>
        <td>{cell(review?.once)}</td>
        <td>{cell(review?.daily)}</td>
        {/* 投与総量は review の total のまま並べる。1日量×日数との比べ・計算はしない（prescription-slips.md 3.4・17.11） */}
        <td>
          {review?.total != null ? (
            totalText(review.total)
          ) : review?.totalRequired === true ? (
            <span className={panelStyles.totalMissing}>未入力</span>
          ) : (
            '―'
          )}
        </td>
        <td>{line.usageName ?? '—'}</td>
        <td>{line.duration === null ? '—' : durationText(line.duration.kind, line.duration.value)}</td>
      </tr>
      {(ingredient !== undefined && ingredient.kind !== 'none') || line.note !== '' ? (
        <tr className="rx-line-sub">
          <td />
          <td colSpan={6}>
            {ingredient !== undefined && ingredient.kind !== 'none' && (
              <span>
                {ingredient.substance === 'ingredient' ? '成分量にすると' : '製剤量にすると'}{' '}
                {ingredient.kind === 'timed' ? <KeepPairs>{timedText(ingredient.doses, ingredient.unitLabel)}</KeepPairs> : `${perLabels[ingredient.per] === '1回量' ? '1回' : '1日'} ${ingredient.amount}${ingredient.unitLabel}`}
                （入れた{ingredient.kind === 'timed' ? '時点ごとの量' : perLabels[ingredient.per]}から）　一覧：{line.drugSource ?? ''} {line.drugVersion ?? ''}
              </span>
            )}
            {line.note !== '' && <span>　補足：「{line.note}」</span>}
            {review?.noteHasQuantity === true && (
              <label>
                　<input type="checkbox" checked={acked} disabled={disabled} onChange={(e) => onAck(e.target.checked)} />行{line.lineNo}の補足の量を確かめた（構造化した量と食い違っていない）
              </label>
            )}
          </td>
        </tr>
      ) : null}
    </>
  )
}
