// 「次回の目安があり、予約がない患者」の一覧（画面 NV1。docs/specs/next-visit-guide.md 14.6。REQ-605 の5。見本 design/mocks/next-visit-unbooked.html）。
// 器は一覧の型：①見出しの行 ②条件の行 ③知らせ ④一覧 ⑤選んだ行の帯。④の区画だけがスクロールする。
// - 条件（rules）と設定の状態をいつも一覧の上に出す。知らない符号は欠けたまま出さず、誤りの知らせにする。
// - 「過ぎた」の印のない行も隠さず、同じ表の別のまとまりに出す（3.6）。行の順は応答の順。
// - 選んだ行は患者ID で持ち、読み直しで行が消えたら選びを外す。［次の予約を取る］は行の受付 ID を渡す（14.5。HZ-550・HZ-551）。
import { useCallback, useContext, useEffect, useRef, useState } from 'react'
import { cancelReasonLabels } from '../appointments/format'
import { UnauthorizedError } from '../auth/session'
import { useHasPermission } from '../auth/permissions'
import { ForbiddenError } from '../patients/api'
import { identityText, PatientsEnvContext } from '../patients/env'
import { formatBirth, sexLabels } from '../patients/format'
import { RowIdentityMarks } from '../patients/RowIdentityMarks'
import { formatServiceDate } from '../reception/format'
import { Button, formatDate, formatDateOf, formatTime, Mark, Notice, PatientNumber, Table, ZeroLook, type Column } from '../ui'
import { fetchUnbooked, type UnbookedList, type UnbookedRow } from './api'
import { guideText, shortDay } from './format'
import styles from './UnbookedListScreen.module.css'

type Props = {
  onOpenPatient: (row: UnbookedRow) => void
  /** ［次の予約を取る］：行の患者を開き、行の受付の目安から予約を作る段を開く。 */
  onBookNext: (row: UnbookedRow) => void
}

/** 条件の符号ごとの文（14.6 の表）。 */
const ruleTexts: Record<string, string> = {
  latest_guide_per_patient:
    '患者ごとに、いちばん新しい受診の次回の目安を見ます。取り違えで取り除いた目安と、取り消した受付の目安は除きます。いちばん新しい受診で次回の目安を出さないことにした患者は載りません。',
  same_day_set_over_withdrawn: '同じ日に受診が2つあれば、次回の目安を記録した方を見ます。',
  appointment_after_guide_visit_date: '目安を記録した受診の日より後の予約だけを数えます（同じ日の予約は数えません）。',
  noshow_counts_as_booked: '予約に来なかった（来院せず）予約も、予約があるものとして数えます。',
  visited_appointment_not_counted: '来院した・受診済みの予約は数えません。',
  any_appointment_kind: '予約の種類（診察・検査のみ・栄養指導）は問いません。',
}

const categoryLabels: Record<UnbookedRow['category'], string> = { not_booked: '予約を取らなかった', cancelled: '予約を取り消した' }

function pastText(days: number): string {
  return days === 0 ? '今日' : days > 0 ? `${days}日前` : `あと${-days}日`
}

function reasonText(kind: string | null): string {
  if (kind === null) return '理由の記録なし'
  return kind in cancelReasonLabels ? cancelReasonLabels[kind as keyof typeof cancelReasonLabels] : '画面が知らない理由'
}

type Failure = 'failed' | 'forbidden'

export function UnbookedListScreen({ onOpenPatient, onBookNext }: Props) {
  const env = useContext(PatientsEnvContext)
  const canBook = useHasPermission('appointment.manage')
  const [data, setData] = useState<{ list: UnbookedList; at: Date } | null>(null)
  const [busy, setBusy] = useState(true)
  const [failure, setFailure] = useState<Failure | null>(null)
  const [selectedId, setSelectedId] = useState<string | null>(null)
  const generation = useRef(0)

  /** 読む。後から頼んだ読みだけを当てる。 */
  const load = useCallback(async () => {
    const mine = ++generation.current
    setBusy(true)
    let failed: Failure | null = 'failed'
    try {
      const result = await fetchUnbooked()
      if (mine !== generation.current) return
      if (result.ok) {
        failed = null
        setData({ list: result.value, at: new Date() })
        setSelectedId((id) => (id !== null && result.value.rows.some((r) => r.patientId === id) ? id : null))
      }
    } catch (e) {
      if (mine !== generation.current) return
      if (e instanceof UnauthorizedError) env.onUnauthorized()
      if (e instanceof ForbiddenError) {
        failed = 'forbidden'
        env.onForbidden()
      }
    }
    setFailure(failed)
    setBusy(false)
  }, [env])
  useEffect(() => {
    const gen = generation
    void (async () => {
      await load()
    })()
    return () => {
      gen.current++
    }
  }, [load])

  const list = data?.list ?? null
  const asOf = data === null || list === null ? '' : `${formatServiceDate(list.serverToday)}${formatTime(data.at)}`
  const condition = list?.condition ?? null
  const days = condition !== null && condition.settingState === 'set' ? condition.overdueAfterDays : null
  const unknownRules = condition?.rules.filter((r) => !(r in ruleTexts)) ?? []
  const selected = list?.rows.find((r) => r.patientId === selectedId) ?? null

  const columns: Column<UnbookedRow>[] = [
    {
      key: 'category',
      header: '区分',
      noWrap: true,
      cell: (r) => (
        <span className={styles.stack}>
          {r.overdue && days !== null && <Mark kind="caution">{`${days}日以上過ぎた`}</Mark>}
          <span>{categoryLabels[r.category]}</span>
        </span>
      ),
    },
    { key: 'patientNumber', header: '患者ID', noWrap: true, sticky: true, cell: (r) => <PatientNumber value={r.patientNumber} /> },
    {
      key: 'name',
      header: '氏名',
      sticky: true,
      cell: (r) => (
        <>
          <span className={styles.nowrap}>{r.name}</span>
          <RowIdentityMarks row={r} />
        </>
      ),
    },
    { key: 'kana', header: 'カナ', sticky: true, cell: (r) => <span className={styles.kana}>{r.nameKana}</span> },
    { key: 'birth', header: '生年月日（年齢）', noWrap: true, cell: (r) => formatBirth(r.birthDate, r.age) },
    { key: 'sex', header: '性別', noWrap: true, cell: (r) => sexLabels[r.sex] },
    {
      key: 'target',
      header: '次回の目安の日',
      noWrap: true,
      cell: (r) => `${formatDate(r.targetDate)}（${pastText(r.daysPastTarget)}）`,
    },
    { key: 'base', header: '目安を記録した受診', noWrap: true, cell: (r) => formatDate(r.baseDate) },
    { key: 'later', header: '目安の後の受診', noWrap: true, cell: (r) => (r.latestVisitAfterGuide === null ? '―' : formatDate(r.latestVisitAfterGuide)) },
    {
      key: 'cancelled',
      header: '取り消した予約',
      noWrap: true,
      cell: (r) =>
        r.latestCancellation === null || list === null ? (
          '―'
        ) : (
          <span className={styles.stack}>
            <span>予約 {shortDay(r.latestCancellation.appointmentDate, list.serverToday)}</span>
            <span className={styles.sub}>
              {shortDay(formatDateOf(r.latestCancellation.cancelledAt).replaceAll('/', '-'), list.serverToday)} 取消（{reasonText(r.latestCancellation.cancelReasonKind)}）
            </span>
          </span>
        ),
    },
  ]

  return (
    <section aria-labelledby="unbooked-title" className={styles.screen}>
      <ZeroLook>
        <div className={styles.head}>
          <h1 id="unbooked-title" className={styles.title}>
            次回の目安があり、予約がない患者
          </h1>
          {list !== null && (
            <span className={styles.nowrap}>
              {list.total}人{days !== null && `（うち目安の日から${days}日以上過ぎた ${list.overdueCount}人）`}
            </span>
          )}
          <span role="status" className={styles.asOf}>
            {busy ? '読み込んでいます…' : data === null ? '' : `${asOf} 時点の内容${failure !== null ? '（読み直しに失敗）' : ''}`}
          </span>
          <Button onClick={() => void load()} disabled={busy}>
            一覧を読み直す
          </Button>
        </div>
        {condition !== null && (
          <section aria-label="一覧の条件" className={styles.condition}>
            <p>条件：患者ごとに、いちばん新しい受診の次回の目安を見て、その受診の日より後に予約（予約済み・来院せず）がない患者を出します。</p>
            {days !== null && <p>「過ぎた」の印：目安の日から{days}日以上（医療機関の設定）</p>}
            {condition.settingState === 'unset' && <p>「過ぎた」の印：使っていません（医療機関の設定がありません）</p>}
            {condition.settingState === 'unreadable' && <Notice kind="warning">「過ぎた」の日数の設定を読めませんでした。印を付けずに、全員を出しています。管理者に知らせてください。</Notice>}
            {unknownRules.length > 0 && <Notice kind="error">画面が知らない条件があります（{unknownRules.join('、')}）。管理者に知らせてください。</Notice>}
            <details>
              <summary>条件をすべて見る</summary>
              <ul>
                {condition.rules
                  .filter((r) => r in ruleTexts)
                  .map((r) => (
                    <li key={r}>{ruleTexts[r]}</li>
                  ))}
              </ul>
            </details>
          </section>
        )}
        {failure !== null && !busy && (
          <div className={styles.notices}>
            <Notice kind="error">{failure === 'forbidden' ? 'この一覧を見る権限がありません。' : '一覧を読み込めませんでした。［一覧を読み直す］を押してください。'}</Notice>
          </div>
        )}
        <div className={styles.list}>
          {data === null && busy && (
            <p role="status" className={styles.message}>
              一覧を読み込んでいます…
            </p>
          )}
          {list !== null && list.rows.length === 0 && <p className={styles.message}>次回の目安があり、予約がない患者はいません（{asOf} 時点）。</p>}
          {list !== null && list.rows.length > 0 && (
            <Table
              caption="次回の目安があり、予約がない患者。↑↓ で行を選び、Enter で患者を開きます"
              captionHidden
              columns={columns}
              rows={list.rows}
              rowKey={(r) => r.patientId}
              rowLabel={(r) => `${identityText(r)}  ${categoryLabels[r.category]}  次回の目安の日 ${formatDate(r.targetDate)}`}
              emptyText=""
              groupOf={days === null ? undefined : (r) => (r.overdue ? `目安の日から${days}日以上過ぎた（${list.overdueCount}人）` : `そのほか（${list.total - list.overdueCount}人）`)}
              selectedKey={selectedId}
              onSelect={(r) => setSelectedId(r.patientId)}
              onRowFocus={(r) => setSelectedId(r.patientId)}
              onOpen={(r) => {
                if (!busy) onOpenPatient(r)
              }}
            />
          )}
        </div>
        {list !== null && (
          <section aria-label="選んだ行の操作" className={styles.band}>
            <p className={styles.bandIdentity}>
              {selected === null ? (
                '患者を選んでいません。一覧の行を選んでください。'
              ) : (
                <>
                  選んだ行：患者ID <PatientNumber value={selected.patientNumber} />
                  {`　${selected.name}（${selected.nameKana}）　${formatBirth(selected.birthDate, selected.age)}　${sexLabels[selected.sex]}`}
                </>
              )}
            </p>
            <p className={styles.bandNext}>
              {selected !== null && (
                <>
                  <span>
                    次回の目安：{formatDate(selected.baseDate)} の受診　{guideText(selected)}　メモ{selected.hasMemo ? 'あり' : 'なし'}
                  </span>
                  <span>
                    区分：{categoryLabels[selected.category]}
                    {selected.latestCancellation !== null &&
                      `（${shortDay(selected.latestCancellation.appointmentDate, list.serverToday)} の予約を ${shortDay(formatDateOf(selected.latestCancellation.cancelledAt).replaceAll('/', '-'), list.serverToday)} に取消。${reasonText(selected.latestCancellation.cancelReasonKind)}）`}
                  </span>
                  <span>目安の後の受診：{selected.latestVisitAfterGuide === null ? 'なし' : formatDate(selected.latestVisitAfterGuide)}</span>
                  <span>次回の検査あり：{selected.nextVisitLabCount === 0 ? 'なし' : `${selected.nextVisitLabCount}件`}</span>
                </>
              )}
            </p>
            <div className={styles.bandActions}>
              {selected !== null && (
                <>
                  <Button variant="primary" disabled={busy} onClick={() => onOpenPatient(selected)}>
                    患者を開く
                  </Button>
                  {canBook && (
                    <Button disabled={busy} onClick={() => onBookNext(selected)}>
                      次の予約を取る
                    </Button>
                  )}
                </>
              )}
            </div>
          </section>
        )}
      </ZeroLook>
    </section>
  )
}
