import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link, useLocation, useNavigate } from 'react-router'
import { api } from '../api'
import { Actions } from '../components/Actions'
import { Badge } from '../components/Badge'
import { Button } from '../components/Button'
import { Card } from '../components/Card'
import { Field } from '../components/Field'
import { Form } from '../components/Form'
import { Heading } from '../components/Heading'
import { PersonServices } from '../components/PersonServices'
import { JointChoice } from '../components/JointChoice'
import { ListItem } from '../components/ListItem'
import { BlockButton, PersonButton } from '../components/PersonBlock'
import { Vote } from '../components/Vote'
import { nameOf, type GroupData, type TogetherData } from '../together'
import { useAction, useAsk, useLoad } from '../useAction'

/** Co tyle sprawdzamy, czy ktoś zaczął głosowanie albo dołączył. */
const every = 15_000

/** Grupa z adresu /together/group#NUMER. Numer po # nie trafia do logów. */
export function Group() {
  const { hash } = useLocation()
  return <OneGroup key={hash} groupId={hash.slice(1)} />
}

function OneGroup({ groupId }: { groupId: string }) {
  const { t } = useTranslation()
  const navigate = useNavigate()
  const { data: group, reload, alert } = useAsk<GroupData>('/api/groups/read', { groupId }, () => every)
  // Dopóki stanu ostatniego głosowania nie znamy, nie proponujemy nowego.
  const [ended, setEnded] = useState<string>()
  const [listOpen, setListOpen] = useState(false)
  const voting = !!group?.voteId && group.voteId !== ended
  const back = <Link to="/together">{t('together.back')}</Link>
  if (!group)
    return (
      <>
        {alert}
        {alert && back}
      </>
    )
  const others = group.members.filter((member) => !member.isMe)
  const act = (path: string, person: string) => async () => {
    await api(path === 'owner' ? 'PUT' : 'POST', `/api/groups/${path}`, { groupId, personId: person })
    await reload()
  }

  return (
    <>
      <Heading level={2} text={group.name}>
        {back}
      </Heading>
      {alert}
      {group.voteId && <Vote key={group.voteId} voteId={group.voteId} onRunning={(running) => setEnded(running ? undefined : group.voteId!)} onEnded={reload} />}
      {others.length === 0 ? (
        <p>{t('together.alone')}</p>
      ) : (
        <>
          {/* W trakcie głosowania ta lista powtarza te same tytuły i spycha resztę ekranu, więc czeka zwinięta. */}
          {voting && (
            <Actions>
              <Button kind="secondary" aria-expanded={listOpen} onClick={() => setListOpen(!listOpen)}>
                {t(listOpen ? 'together.hideChoice' : 'together.showChoice')}
              </Button>
            </Actions>
          )}
          {(!voting || listOpen) && <JointChoice groupId={groupId} groupName={group.name} people={others} voting={voting} onStarted={reload} />}
        </>
      )}

      <Consent group={group} onDone={reload} />

      <Card>
        <Heading level={3} text={t('together.members')} />
        <p>{t('together.membersHint')}</p>
        {group.members.map((member) => (
          <ListItem
            key={member.personId}
            person={member.personId}
            name={nameOf(t, member.name)}
            state={
              <>
                {member.isMe && <Badge tone="accent">{t('together.me')}</Badge>}
                {member.isOwner && <Badge>{t('together.owner')}</Badge>}
                {!member.isMe && member.shares && <Badge tone="good">{t('together.sharesWithYou')}</Badge>}
              </>
            }
          >
            <PersonServices person={member.personId} />
            {!member.isMe && (
              <Actions>
                {group.isOwner && <PersonButton person={member} text="together.handOver" ask="together.handOverConfirm" action={act('owner', member.personId)} />}
                {group.isOwner && <PersonButton person={member} text="together.removeMember" ask="together.removeMemberConfirm" action={act('remove', member.personId)} />}
                <BlockButton person={member} onDone={reload} />
              </Actions>
            )}
          </ListItem>
        ))}
        {group.isOwner && <Invite group={group} act={act} />}
      </Card>

      <Card>
        <Heading level={3} text={t('together.groupSettings')} />
        {group.isOwner && (
          <Form
            submit={t('together.rename')}
            action={async (data) => {
              await api('PUT', '/api/groups/name', { groupId, name: data.get('name') })
              await reload()
            }}
          >
            <Field label={t('together.groupName')} name="name" defaultValue={group.name} maxLength={60} autoComplete="off" required />
          </Form>
        )}
        <p>{t(others.length === 0 ? 'together.leaveLast' : group.isOwner ? 'together.leaveOwner' : 'together.leaveHint')}</p>
        <PersonButton
          person={{ personId: groupId, name: group.name }}
          text="together.leave"
          ask="together.leaveConfirm"
          kind="danger"
          action={async () => {
            await api('POST', '/api/groups/leave', { groupId })
            await navigate('/together')
          }}
        />
      </Card>
    </>
  )
}

/** Osobna zgoda na użycie historii, tylko w tej grupie. */
function Consent({ group, onDone }: { group: GroupData; onDone: () => Promise<void> }) {
  const { t } = useTranslation()
  const { busy, run, alert } = useAction()
  const save = (allowed: boolean) =>
    void run(async () => {
      await api('PUT', '/api/groups/history', { groupId: group.groupId, allowed })
      await onDone()
    })
  const { sharing } = group
  return (
    <Card>
      <Heading level={3} text={t('together.consentTitle')}>
        <Badge tone={sharing === 'none' ? 'neutral' : 'good'}>{t(sharing === 'none' ? 'together.consentOff' : 'together.consentOn')}</Badge>
      </Heading>
      <p>{t('together.consentText')}</p>
      <p>{t('together.consentMeans')}</p>
      {sharing === 'some' && <p role="status">{t('together.consentSome')}</p>}
      <Actions>
        {sharing === 'some' && (
          <Button disabled={busy} onClick={() => save(true)}>
            {t('together.consentExtend')}
          </Button>
        )}
        <Button kind="secondary" disabled={busy} onClick={() => save(sharing === 'none')}>
          {t(sharing === 'none' ? 'together.consentGive' : 'together.consentWithdraw')}
        </Button>
      </Actions>
      {alert}
    </Card>
  )
}

/** Właściciel zaprasza swoich znajomych. */
function Invite({ group, act }: { group: GroupData; act: (path: string, person: string) => () => Promise<void> }) {
  const { t } = useTranslation()
  const { data, alert } = useLoad<TogetherData>('/api/together')
  const inside = new Set([...group.members, ...group.invited].map(({ personId }) => personId))
  const free = data?.people.friends.filter(({ personId }) => !inside.has(personId)) ?? []
  return (
    <>
      <h4>{t('together.inviteToGroup')}</h4>
      {alert}
      {data && free.length === 0 && (
        <p>
          {t('together.nobodyToInvite')} <Link to="/together">{t('together.addFriend')}</Link>
        </p>
      )}
      {free.map((person) => (
        <ListItem key={person.personId} person={person.personId} name={nameOf(t, person.name)} state={null}>
          <Actions>
            <PersonButton person={person} text="together.invite" action={act('invite', person.personId)} />
          </Actions>
        </ListItem>
      ))}
      {group.invited.map((person) => (
        <ListItem key={person.personId} person={person.personId} name={nameOf(t, person.name)} state={<Badge>{t('together.waits')}</Badge>}>
          <Actions>
            <PersonButton person={person} text="together.withdraw" action={act('withdraw', person.personId)} />
          </Actions>
        </ListItem>
      ))}
    </>
  )
}

/** Wybór ze znajomymi, bez zakładania grupy i bez głosowania. */
export function WithFriends() {
  const { t } = useTranslation()
  const { data, alert } = useLoad<TogetherData>('/api/together')
  if (!data) return alert || null
  return (
    <>
      <Heading level={2} text={t('together.withFriendsTitle')}>
        <Link to="/together">{t('together.back')}</Link>
      </Heading>
      {data.people.friends.length === 0 ? <p>{t('together.noFriends')}</p> : <JointChoice groupId={null} people={data.people.friends} />}
      <p>{t('together.voteNeedsGroup')}</p>
    </>
  )
}
