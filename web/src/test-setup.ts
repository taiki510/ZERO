import { configure } from '@testing-library/react'

// 並列実行やCIで machine が混むと、findBy*/waitFor の既定の待ち時間（1秒）では、
// 応答の反映が間に合わず落ちることがある（#418）。待つ上限だけを広げる。
// 期待する内容は変えない。条件が満たされれば直ちに返るので、通常の速さは変わらない。
configure({ asyncUtilTimeout: 5000 })
