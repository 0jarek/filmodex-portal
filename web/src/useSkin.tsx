import { createContext, useContext, useLayoutEffect, type ReactNode } from 'react'
import { findSkin, type Skin } from './skins'

/** Własny wybór (null, gdy go nie ma) i domyślna skórka portalu. */
export interface SkinChoice {
  own: string | null
  default: string
}

const Context = createContext<Skin>(findSkin())

/** Skórka całego portalu. Przed odpowiedzią API obowiązuje ta, którą ustawił skrypt /api/skin.js. */
export function SkinProvider({ choice, children }: { choice?: SkinChoice; children: ReactNode }) {
  const skin = choice ? findSkin(choice.own, choice.default) : findSkin(document.documentElement.dataset.skin)
  useLayoutEffect(() => {
    document.documentElement.dataset.skin = skin.id
  }, [skin.id])
  return <Context value={skin}>{children}</Context>
}

export const useSkin = () => useContext(Context)
