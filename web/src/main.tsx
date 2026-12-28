import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import './ui/tokens.css'
import './ui/base.css'
import './index.css'
import './prescriptions/slipPrint.css'
import './records/recordPrint.css'
import './documents/documentPrint.css'
import App from './App.tsx'

const root = document.getElementById('root')
if (!root) throw new Error('root 要素が見つかりません')

createRoot(root).render(
  <StrictMode>
    <App />
  </StrictMode>,
)
