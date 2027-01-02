// ログイン画面とロック画面で出す、失敗の知らせ。
import { Notice } from '../ui'
import styles from './AuthFrame.module.css'
import type { LoginFailure } from './loginMessages'

export function LoginFailureNotice({ failure }: { failure: LoginFailure }) {
  const { kind, paragraphs } = failure
  return (
    <Notice kind={kind}>
      {paragraphs.length === 1 ? (
        paragraphs[0]
      ) : (
        <div className={styles.paragraphs}>
          {paragraphs.map((text) => (
            <p key={text}>{text}</p>
          ))}
        </div>
      )}
    </Notice>
  )
}
