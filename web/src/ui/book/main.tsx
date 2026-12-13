// 部品の見本帳の入口（#664）。web/ui-book.html だけが読む。本番の画面（index.html → src/main.tsx）からは読まない。
import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import '../tokens.css'
import { UiBook } from './UiBook'

const root = document.getElementById('root')
if (!root) throw new Error('root 要素が見つかりません')

createRoot(root).render(
  <StrictMode>
    <UiBook />
  </StrictMode>,
)
