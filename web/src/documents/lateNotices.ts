// 画面を離れた後に届いた、文書の書き込みの結果の知らせ（枠の知らせ。docs/specs/documents.md 20.13 の5・30節）。
import type { LateWrite } from './draftSession'

/** late が null なら、文書の作成。 */
export type DocumentLate = { readonly patientId: string; readonly late: LateWrite | null }

/** 読まないと紙や文が失われる知らせは、職員が閉じるまで、次の知らせと並べて残す（HZ-592・HZ-110）。ほかは最後の1つだけ。 */
const stays = ({ late }: DocumentLate): boolean => late !== null && (late.write === '交付の記録' || late.saveFailed)
const sameAs = (a: DocumentLate, b: DocumentLate): boolean => a.patientId === b.patientId && a.late?.documentName === b.late?.documentName && a.late?.write === b.late?.write

export const addDocumentLate = (all: readonly DocumentLate[], next: DocumentLate): readonly DocumentLate[] => [...all.filter((l) => stays(l) && !sameAs(l, next)), next]
