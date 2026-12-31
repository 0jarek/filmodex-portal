import { Component, type ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import { Link } from 'react-router'
import { Button } from '../components/Button'
import { Empty } from '../components/Empty'
import { Stage } from '../components/Stage'

/** Strona błędu na scenie skórki: nieznany adres albo awaria samej strony. */
export function Failure({ kind }: { kind: 'notFound' | 'crash' }) {
  const { t } = useTranslation()
  return (
    <Stage>
      <Empty picture="lost" title={t(`failure.${kind}`)} text={t(`failure.${kind}Text`)}>
        {kind === 'crash' ? <Button onClick={() => window.location.reload()}>{t('failure.reload')}</Button> : <Link to="/">{t('failure.home')}</Link>}
      </Empty>
    </Stage>
  )
}

/** Bez tego błąd w jednym ekranie zostawiłby pustą stronę. Zmiana adresu (key) daje ekranowi nową szansę. */
export class CrashGuard extends Component<{ children: ReactNode }, { crashed: boolean }> {
  state = { crashed: false }

  static getDerivedStateFromError() {
    return { crashed: true }
  }

  render() {
    return this.state.crashed ? <Failure kind="crash" /> : this.props.children
  }
}
