import { useTranslation } from 'react-i18next'
// Bez wstawiania do kodu strony, bo CSP dopuszcza obrazy tylko z adresu portalu.
import logo from '../assets/tmdb.svg?no-inline'
import { Card } from '../components/Card'
import { RatingCredits } from '../components/RatingCredits'
import { Heading } from '../components/Heading'
import { TvdbSource } from '../components/TvdbSource'
import { skins } from '../skins'
import styles from './About.module.css'

/** Oznaczenia wymagane przez dostawców danych. Zdanie TMDB ma brzmieć dokładnie tak, dlatego nie ma go w słownikach. */
export function About() {
  const { t } = useTranslation()
  return (
    <>
      <Heading level={2} text={t('about.title')} />
      <p>{t('about.jellyfin')}</p>
      <Card>
        <Heading level={3} text={t('about.vod')} />
        <p>{t('about.vodText')}</p>
        <p>{t('vod.source')}</p>
        <img src={logo} alt="TMDB" className={styles.logo} />
        <p lang="en">This application uses TMDB and the TMDB APIs but is not endorsed, certified, or otherwise approved by TMDB.</p>
      </Card>
      <Card>
        <Heading level={3} text={t('about.tvdb')} />
        <p>{t('about.tvdbText')}</p>
        <TvdbSource />
      </Card>
      <Card>
        <Heading level={3} text={t('about.imdb')} />
        <p>{t('about.imdbText')}</p>
        <RatingCredits imdb mdblist={false} />
      </Card>
      <Card>
        <Heading level={3} text={t('about.mdblist')} />
        <p>{t('about.mdblistText')}</p>
        <RatingCredits imdb={false} mdblist />
      </Card>
      <Card>
        <Heading level={3} text={t('about.logos')} />
        <p>
          {t('about.logosText')}{' '}
          <a href="https://creativecommons.org/licenses/by-sa/4.0/" target="_blank" rel="noopener noreferrer">
            CC BY-SA 4.0
          </a>
        </p>
        <Heading level={3} text="Wikidata" />
        <p>{t('works.credits')}</p>
        <a href="https://www.wikidata.org/" target="_blank" rel="noopener noreferrer">
          wikidata.org
        </a>
      </Card>
      <Card>
        <Heading level={3} text={t('about.fonts')} />
        <p>{t('about.fontsText')}</p>
        {skins.map(({ id, font }) => (
          <a key={id} href={font.license} target="_blank" rel="noopener">
            {font.name}: SIL Open Font License 1.1
          </a>
        ))}
      </Card>
    </>
  )
}
