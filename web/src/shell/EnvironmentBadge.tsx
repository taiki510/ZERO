// 写しから戻した環境の札と、その説明の窓（#1643 の画面の設計 3・4節。db-backup-restore.md 6.2、ui-guidelines.md 4節、HZ-321）。
// 帯1の製品名のすぐ右に、全職種の全画面で出す。消す操作は置かない：戻した時点の後の記録の抜けは、何か月後に読んでも残るため。
// 始めからの環境では出さない。ログインの直後に窓を自動で開かない（読まずに閉じる癖を生む。P-07）。
import { useRef, useState } from 'react'
import type { RestoredEnvironment } from '../auth/session'
import { Button, Dialog, DialogActions, DialogBody, formatDateTime, ZeroLook } from '../ui'
import styles from './EnvironmentBadge.module.css'

export function EnvironmentBadge({ environment }: { environment: RestoredEnvironment }) {
  const [opened, setOpened] = useState(false)
  const reviewing = environment.phase === 'reviewing'
  return (
    <>
      <button type="button" className={styles.badge} onClick={() => setOpened(true)}>
        {reviewing ? '使い始める前の確かめ中' : `戻した環境：${formatDateTime(environment.restoredTo)} の時点`}
      </button>
      {opened && (reviewing ? <ReviewDialog restoredTo={environment.restoredTo} onClose={() => setOpened(false)} /> : <RestoredDialog restoredTo={environment.restoredTo} onClose={() => setOpened(false)} />)}
    </>
  )
}

type DialogProps = { readonly onClose: () => void }

/** 説明だけの窓。今の画面と書きかけは後ろに残る。 */
function Explanation({ title, onClose, children }: DialogProps & { title: string; children: React.ReactNode }) {
  const closeRef = useRef<HTMLButtonElement>(null)
  return (
    <ZeroLook>
      <Dialog title={title} onCancel={onClose} initialFocus={closeRef}>
        <DialogBody label={title}>
          <div className={styles.text}>{children}</div>
        </DialogBody>
        <DialogActions
          cancel={
            <Button ref={closeRef} onClick={onClose}>
              閉じる
            </Button>
          }
          action={null}
        />
      </Dialog>
    </ZeroLook>
  )
}

function RestoredDialog({ restoredTo, onClose }: DialogProps & { restoredTo: string }) {
  return (
    <Explanation title="戻した環境について" onClose={onClose}>
      <p>{`この ZERO は、${formatDateTime(restoredTo)} の時点の内容に戻した環境です。`}</p>
      <ul>
        <li>
          この時刻より後に入れた内容は、戻したときに失われました。記録、処方、アレルギー、検査結果、予約、患者の登録などです。見えるのは、その後に入れ直したものだけです。
        </li>
        <li>
          この時刻より後に直した内容は、直す前に戻りました。取消した記録や処方、中止した薬、取り消した検査結果の結び付けが、有効なものとして見えることがあります。
        </li>
        <li>この時刻より後に渡した処方箋は、まだ刷っていないように見えます。</li>
      </ul>
      <p>この時刻より後の受診があった患者は、紙の控えも確かめてください。控えの場所は、管理者に尋ねてください。</p>
    </Explanation>
  )
}

function ReviewDialog({ restoredTo, onClose }: DialogProps & { restoredTo: string | null }) {
  return (
    <Explanation title="使い始める前の確かめ" onClose={onClose}>
      <p>いまは、職員と権限の見直しだけができます。患者の画面は開けません。ほかの職員はログインできません。</p>
      <p>{`戻した時点：${restoredTo === null ? '分かっていません' : formatDateTime(restoredTo)}`}</p>
      <ol>
        <li>
          {restoredTo === null ? '戻した時点より後に' : 'この時刻より後に'}
          行った職員の変更は、元に戻っています。無効・利用停止、職種の変更、パスワードと認証アプリの鍵の再設定です。後から登録した職員は、いなくなっています。画面では見分けられません。人事の記録などと照らして、［職員の管理］で直してください。
        </li>
        <li>
          直せない職種があるときは、その職員の利用を停止してください。1人でできます。承認できる管理者がそろってから、職種を直して停止を解除します。管理者が1人だけのときは、運用者に伝えてください。運用者の操作で、1人でも直せるようになります。
        </li>
        <li>
          {restoredTo === null && <span className={styles.blocked}>この状態では、運用者も始める操作ができません。先に運用者に伝えてください。</span>}
          済んだら、ZERO を動かしている運用者に伝えてください。運用者の操作で、全員がログインできるようになります。この画面も終わり、ログインし直します。
        </li>
      </ol>
    </Explanation>
  )
}
