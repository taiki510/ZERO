import { configure } from '@testing-library/react'

// 並列実行やCIで machine が混むと、findBy*/waitFor の既定の待ち時間（1秒）では、
// 応答の反映が間に合わず落ちることがある（#418）。待つ上限だけを広げる。
// 期待する内容は変えない。条件が満たされれば直ちに返るので、通常の速さは変わらない。
configure({ asyncUtilTimeout: 5000 })
//
// 注意：タイマー（自動保存など）で結果が出る画面では、待ちが長いと操作の不具合
// （結果が出ない、出るのが遅すぎる）が隠れる。そうした試験では、個別に短い待ちを指定する。
// このファイルは全試験に効くため、変更は関門の変更として扱う（scripts/protected-paths.regex）。
