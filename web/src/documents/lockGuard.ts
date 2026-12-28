// ロックの前に書きかけの文書を保存し、消えた入力があったことだけを、解いた後に知らせるための約束（docs/specs/documents.md 28節。HZ-110）。
// App が1つ持ち、文書を書く画面（DW）が登録する。患者も中身も持たない（あったかどうかだけ）。

export type LockGuard = {
  /** ロックの直前に呼ぶ保存。答えが true なら、失われた入力がある。返り値で登録を外す。 */
  readonly register: (save: () => Promise<boolean>) => () => void
  /** 保存していない入力があるか（サーバーの側で先にロックされ、保存を送れないときのため）。 */
  readonly setDirty: (dirty: boolean) => void
}

export class LockGuardStore implements LockGuard {
  private save: (() => Promise<boolean>) | null = null
  private dirty = false
  readonly register = (save: () => Promise<boolean>): (() => void) => {
    this.save = save
    return () => {
      if (this.save === save) this.save = null
    }
  }
  readonly setDirty = (dirty: boolean): void => {
    this.dirty = dirty
  }
  readonly isDirty = (): boolean => this.dirty
  /** 送る。登録がなければ、失うものはない。 */
  readonly saveNow = (): Promise<boolean> => this.save?.() ?? Promise.resolve(false)
}

/** 解いた後の知らせ（患者の氏名も中身も出さない）。 */
export const DOCUMENT_LOST = '文書を書く画面に、保存していない入力がありました。画面のロックで消えています。患者の「文書」から開き直して、足りない所を確かめてください。'
