import { useState, type ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import { Link, useNavigate } from 'react-router'
import { api } from '../api'
import { Actions } from '../components/Actions'
import { PersonAvatar } from '../components/Avatar'
import { Badge } from '../components/Badge'
import { Card } from '../components/Card'
import { Checkbox, Field } from '../components/Field'
import { Findable } from '../components/Findable'
import { Form } from '../components/Form'
import { MyCode, UseCode } from '../components/FriendCode'
import { Heading } from '../components/Heading'
import { PersonServices } from '../components/PersonServices'
import { ListItem } from '../components/ListItem'
import { BlockButton, PersonButton } from '../components/PersonBlock'
import { groupPath, nameOf, type Friend, type PersonName, type TogetherData } from '../together'
import { useAction, useLoad } from '../useAction'
import { useToken } from './Links'

/** Zaproszenia, grupy i znajomi. */
export function Together() {
  const { t } = useTranslation()
  const navigate = useNavigate()
  const { data, reload, alert } = useLoad<TogetherData>('/api/together')
  if (!data) return alert || null
  const { people, groups, invitations } = data
  const waiting = people.received.length + invitations.length

  return (
    <>
      <Heading level={2} text={t('together.title')} />
      <p>{t('together.intro')}</p>
      {alert}
      {waiting > 0 && (
        <Card>
          <Heading level={3} text={t('together.invitations')} />
          {people.received.map((person) => (
            <ListItem key={person.personId} person={person.personId} name={nameOf(t, person.name)} state={null}>
              <p>{t('together.invitesYou')} {t('together.friendMeans')}</p>
              <Answer person={person} path="/api/friends/answer" body={{ personId: person.personId }} onDone={reload}>
                <BlockButton person={person} onDone={reload} />
              </Answer>
            </ListItem>
          ))}
          {invitations.map((group) => (
            <ListItem key={group.groupId} name={group.name} state={<Badge>{t('together.people', { count: group.people })}</Badge>}>
              <p>{group.from !== null && <PersonAvatar person={group.fromId} name={group.from} />} {group.from === null ? t('together.groupInvites') : t('together.groupInvitesFrom', { name: nameOf(t, group.from) })}</p>
              <p>{t('together.groupMeans', { name: nameOf(t, people.name) })}</p>
              <Answer person={{ personId: group.groupId, name: group.name }} path="/api/groups/answer" body={{ groupId: group.groupId }} onDone={reload} />
            </ListItem>
          ))}
        </Card>
      )}

      <Card>
        <Heading level={3} text={t('together.groups')} />
        {groups.length === 0 && <p>{t('together.noGroups')}</p>}
        {groups.map((group) => (
          <ListItem
            key={group.groupId}
            name={group.name}
            state={
              <>
                <Badge>{t('together.people', { count: group.people })}</Badge>
                {group.voting && <Badge tone="current">{t('together.voting')}</Badge>}
              </>
            }
          >
            <Link to={groupPath(group.groupId)} aria-label={`${t('together.open')}: ${group.name}`}>
              {t('together.open')}
            </Link>
          </ListItem>
        ))}
        <Form
          submit={t('together.create')}
          action={async (form) => {
            const { groupId } = await api<{ groupId: string }>('POST', '/api/groups', { name: form.get('name') })
            await navigate(groupPath(groupId))
          }}
        >
          <Field label={t('together.newGroup')} name="name" maxLength={60} autoComplete="off" required />
        </Form>
      </Card>

      <Card>
        <Heading level={3} text={t('together.friends')}>
          {people.friends.length > 0 && <Link to="/together/friends">{t('together.chooseWithFriends')}</Link>}
        </Heading>
        {people.friends.length === 0 && <p>{t('together.noFriends')}</p>}
        {people.friends.map((friend) => (
          <FriendRow key={friend.personId} friend={friend} onDone={reload} />
        ))}
        {people.friends.length > 0 && <small>{t('together.consentMeans')}</small>}
      </Card>

      <Card>
        <Heading level={3} text={t('together.addFriend')} />
        <FindPerson onDone={reload} />
        {people.sent.length > 0 && <h4>{t('together.sent')}</h4>}
        {people.sent.map((person) => (
          <ListItem key={person.personId} person={person.personId} name={nameOf(t, person.name)} state={<Badge>{t('together.waits')}</Badge>}>
            <Actions>
              <PersonButton person={person} text="together.withdraw" action={() => api('POST', '/api/friends/withdraw', { personId: person.personId }).then(reload)} />
            </Actions>
          </ListItem>
        ))}
        <h4>{t('together.haveCode')}</h4>
        <UseCode onJoined={reload} />
        <MyCode waiting={people.codes} onChanged={reload} />
      </Card>

      <Findable name={people.name} findable={people.findable} onSaved={reload} />

      {people.blocked.length > 0 && (
        <Card>
          <Heading level={3} text={t('together.blocked')} />
          {people.blocked.map((person) => (
            <ListItem key={person.personId} person={person.personId} name={nameOf(t, person.name)} state={null}>
              <Actions>
                <PersonButton person={person} text="together.unblock" action={() => api('POST', '/api/friends/unblock', { personId: person.personId }).then(reload)} />
              </Actions>
            </ListItem>
          ))}
        </Card>
      )}
    </>
  )
}

/** Przyjęcie albo odmowa. O odmowie nikt się nie dowie. */
function Answer({ person, path, body, onDone, children }: { person: PersonName; path: string; body: object; onDone: () => Promise<void>; children?: ReactNode }) {
  const answer = (accept: boolean) => async () => {
    await api('POST', path, { ...body, accept })
    await onDone()
  }
  return (
    <Actions>
      <PersonButton person={person} text="together.accept" kind="primary" action={answer(true)} />
      <PersonButton person={person} text="together.refuse" action={answer(false)} />
      {children}
    </Actions>
  )
}

function FriendRow({ friend, onDone }: { friend: Friend; onDone: () => Promise<void> }) {
  const { t } = useTranslation()
  const { busy, run, alert } = useAction()
  const name = nameOf(t, friend.name)
  return (
    <ListItem person={friend.personId} name={name} state={friend.shares && <Badge tone="good">{t('together.sharesWithYou')}</Badge>}>
      <PersonServices person={friend.personId} />
      <Checkbox
        label={t('together.shareWith', { name })}
        checked={friend.iShare}
        aria-disabled={busy}
        onChange={(event) => {
          const { checked } = event.target
          if (busy) return
          void run(async () => {
            await api('PUT', '/api/friends/history', { personId: friend.personId, allowed: checked })
            await onDone()
          })
        }}
      />
      {alert}
      <Actions>
        <PersonButton person={friend} text="together.removeFriend" ask="together.removeFriendConfirm" action={() => api('POST', '/api/friends/remove', { personId: friend.personId }).then(onDone)} />
        <BlockButton person={friend} onDone={onDone} />
      </Actions>
    </ListItem>
  )
}

interface FoundPerson extends PersonName {
  state: 'none' | 'invited' | 'invites' | 'friend'
}

/** Szukanie osób, które zgodziły się, żeby je znaleźć. */
function FindPerson({ onDone }: { onDone: () => Promise<void> }) {
  const { t } = useTranslation()
  const [found, setFound] = useState<{ name: string; people: FoundPerson[] }>()
  const find = async (name: string) => setFound({ name, ...(await api<{ people: FoundPerson[] }>('POST', '/api/friends/search', { name })) })
  const refresh = async () => {
    await Promise.all([find(found!.name), onDone()])
  }
  return (
    <>
      <Form submit={t('together.find')} action={(data) => find(String(data.get('person')))}>
        <Field label={t('together.findPerson')} hint={t('together.findHint')} name="person" minLength={2} maxLength={50} autoComplete="off" required />
      </Form>
      <div role="status">{found && found.people.length === 0 && <p>{t('together.nobody')}</p>}</div>
      {found?.people.map((person) => (
        <ListItem key={person.personId} person={person.personId} name={nameOf(t, person.name)} state={person.state !== 'none' && <Badge>{t(`together.states.${person.state}`)}</Badge>}>
          {person.state !== 'friend' && (
            <Actions>
              {person.state !== 'invited' && <PersonButton person={person} text={person.state === 'invites' ? 'together.accept' : 'together.invite'} kind="primary" action={() => api('POST', '/api/friends/invite', { personId: person.personId }).then(refresh)} />}
              <BlockButton person={person} onDone={refresh} />
            </Actions>
          )}
        </ListItem>
      ))}
    </>
  )
}

/** Link od znajomego: /friend#KOD. Część po # nie trafia na serwer. */
export function FriendLink() {
  const { t } = useTranslation()
  const navigate = useNavigate()
  const code = useToken()
  return (
    <>
      <Heading level={2} text={t('together.addFriend')} />
      <Card>
        <UseCode code={code} onJoined={async () => navigate('/together')} />
      </Card>
    </>
  )
}
