// 認証まわり（ログイン・ロック・パスワードの変更・セッションの確かめ中）の共通の枠（#824）。器の外の画面で、帯も左の列もない。
// 淡い地の上寄せ・左右の中央に、製品名（UI-2-8）と白い面を置く。上寄せにするのは、知らせが出入りしても欄とボタンの位置が大きく動かないように。
import type { ReactNode } from 'react'
import { ZeroLook } from '../ui'
import styles from './AuthFrame.module.css'

const productName = 'ZERO（試作・架空データ専用）'

type Props = {
  /** 製品名を画面の見出し（h1）にする（ログイン画面。ほかの画面は、画面の名前が h1）。 */
  productAsHeading?: boolean
  children: ReactNode
}

export function AuthFrame({ productAsHeading = false, children }: Props) {
  const Product = productAsHeading ? 'h1' : 'p'
  return (
    <ZeroLook>
      <main className={styles.page}>
        <div className={styles.column}>
          <Product className={styles.product}>{productName}</Product>
          {children}
        </div>
      </main>
    </ZeroLook>
  )
}
