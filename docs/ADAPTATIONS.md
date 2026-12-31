# Adaptations and remakes (beta)

*[Wersja polska](pl/ADAPTACJE.md)*

The links come from Wikidata and may be incomplete or wrong. That is why this part of the portal is labelled **beta**.

The portal has two kinds of collections. A **series** is a set of consecutive parts, such as “Toy Story” 1, 2 and 3. **Adaptations and remakes** are different films and series made from the same book, play or earlier film.

| | Series | Adaptations and remakes |
|---|---|---|
| What they share | They are consecutive parts | They tell the same story |
| Order | Part by part | Newest first |
| How the portal knows | TMDB | Wikidata |
| Contents | Films | Films and series |
| Label | Collection name | A book or film icon and the line “Based on: title, author” |
| Where | **Collections**, **Series** tab | **Collections**, **Adaptations and remakes** tab |

One film can be in a series and in adaptations and remakes.

## How the portal knows what belongs together

[Wikidata](https://www.wikidata.org/) is the open database behind Wikipedia. It is free, needs no key, and its data can be used freely (CC0 licence). A film there has a **“based on”** field and its IMDb and TMDB numbers, so the portal does not have to guess from titles.

```mermaid
flowchart TD
    a["Film in the catalogue<br/>IMDb or TMDB number"] --> b["Wikidata: based on what?"]
    b --> c["A Christmas Carol<br/>Charles Dickens"]
    c --> d["Wikidata: what else<br/>is based on it?"]
    d --> e["List of films and series<br/>with TMDB and IMDb numbers"]
    e --> f{"In the catalogue?"}
    f -- "yes" --> g["Ordinary tile:<br/>quality, servers, rating"]
    f -- "no, has a TMDB number" --> k["The portal adds it<br/>with poster and description"]
    f -- "no TMDB number" --> h["Tile with the title<br/>and a Send request button"]
    g --> i["Collection<br/>Based on: A Christmas Carol"]
    k --> i
    h --> i
```

**Example**, checked on 28.12.2026: Wikidata knows 89 works based on Dickens’s “A Christmas Carol”, and 68 of them have a TMDB number. They include versions from 1938, 1951 and 2009, but also “The Muppet Christmas Carol”.

**Second example: a new version of a film.** In Wikidata, “Funny Games U.S.” (2007) is marked as based on “Funny Games” (1997). There is no book, so the collection is called “Versions of the film: Funny Games”. It also contains the first film, marked **Original**.

## When a collection appears

- There must be **at least two titles**, and at least one must be in the catalogue.
- When the shared work is itself a film or series, it belongs to the collection too. One new version is therefore enough.
- A film based on another film also belongs to the book where it all began.
- Versions of a film that fit entirely inside a book’s collection do not form a separate one.
- A film based on two books is in both collections.
- A title with no year and no TMDB number stands at the end and is not counted.

**What the portal does not do:** a collection is made only from a book, story, play, comic, film or series. There are no collections of mythology, religious texts, real events, people or characters, because they would join titles that have nothing in common. There are also no collections of fictional worlds, games, brands or franchises, and none longer than 500 titles. Single episodes and adult films are left out.

The portal does not show a collection when all its titles are already in one ordinary series. One additional title is enough for the collection to stay. A moderator can bring it back by changing anything under **Correct the collection**.

When the numbers in Wikidata lead to two different titles in the catalogue, one of them is wrong. The portal leaves such an entry out, and a moderator sees it marked **Wrong numbers in Wikidata**.

## The portal adds missing titles by itself

When at least one title of the collection is on a server, was requested by somebody or is waiting for its premiere, the others with a TMDB number enter the catalogue with a poster, description and ratings. A part of an ordinary series shows its collection but adds no new titles. The portal adds up to 100 such titles an hour. They do not appear in new arrivals, notifications or the premiere calendar, and they do not open further collections.

A title leaves when nothing needs it any more: the last title that started the collection has left the catalogue, a moderator has hidden the collection or removed the title from it, or Wikidata has been turned off. This happens within an hour. Titles that somebody has rated, tracks or keeps on a list stay.

## What you can do

- **See the whole collection:** in **Collections**, on the **Adaptations and remakes** tab, or on a title page, in the **Adaptations and remakes** row.
- **Search:** “adaptations of Dickens” or “based on A Christmas Carol”. Both the author and the title work.
- **Request a missing title or track it.** Titles with a TMDB number can be tracked.

## What a moderator can do

On the collection page, under **Correct the collection**:

- change the title, author and kind, or hide the whole collection,
- add a title from the catalogue, remove it from the collection and restore it,
- join two collections when Wikidata lists the same work twice, and separate them,
- split some titles off into a new collection.

A collection for a work that is not in Wikidata is added on the **Adaptations and remakes** tab. A moderator’s changes take priority over Wikidata and stay after every check. Each one is in the **Change history** and can be undone there.

## How often the portal asks

The portal asks in the background, at most once every 10 seconds. One query covers up to 100 titles or up to 10 works. It asks about the same thing again after about 60 days. When an answer is incomplete, the portal does not save it, splits the query into smaller ones and tries again. When Wikidata asks for a pause, the portal waits as long as needed.

## What to expect

- **The data comes from volunteers.** It is rich for well-known works, and links are often missing for less known ones. For example, on 28.12.2026 “The Karate Kid” from 2010 was not marked as a new version of the 1984 film.
- **Loose reworkings and parodies turn up**, because they are also “based on” something.
- **Suggestions will not fill up with one story.** Two versions of the same thing do not stand next to each other there.

## Privacy

The source is off by default. The main administrator turns it on in **Keys and connections**. The portal sends `query.wikidata.org` only the numbers of films and series in the catalogue and the Wikidata numbers of works. It introduces itself as “Filmodex-bot”, without the address or details of your portal. It sends nothing about people, servers or who watches what.

After you turn it off, the portal stops asking. The collections stay, but titles added only because of them leave the catalogue.
