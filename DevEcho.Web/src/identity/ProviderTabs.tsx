import { useState } from 'react'
import { Badge, Box, Button, Card, Code, Dialog, Flex, Grid, IconButton, Select, Switch, Table, Text, TextField, Tooltip } from '@radix-ui/themes'
import { CopyIcon, Cross2Icon, Pencil1Icon, PlusIcon, ReloadIcon, TrashIcon } from '@radix-ui/react-icons'
import { copyText, RightClickMenu, type MenuEntry } from '../components/ActionMenu'
import { EmptyState } from '../components/Page'
import { emptyApp, emptyUser, newId, type IdentityConfig, type MockApp, type MockGroup, type MockUser } from './identityApi'
import { CopyButton, Initials, TagInput } from './parts'

function Field({ label, children, help, wide }: { label: string; children: React.ReactNode; help?: string; wide?: boolean }) {
  return (
    <Box gridColumn={wide ? '1 / -1' : undefined}>
      <label className="form-label">
        <Text size="2" weight="medium">{label}</Text>
        {children}
        {help && <Text size="1" color="gray">{help}</Text>}
      </label>
    </Box>
  )
}

/** Right-clicking a user, group or app: what its row has buttons for, and its id to copy. */
const rowMenu = ({ onEdit, copyLabel, copy, onRemove }: { onEdit?: () => void; copyLabel: string; copy: string; onRemove: () => void }): MenuEntry[] => [
  onEdit && { label: 'Edit', icon: <Pencil1Icon />, onSelect: onEdit },
  { label: copyLabel, icon: <CopyIcon />, disabled: !copy, onSelect: () => copyText(copy) },
  'separator',
  { label: 'Remove', icon: <TrashIcon />, color: 'red', onSelect: onRemove },
]

const nullIfEmpty = (v: string) => (v.trim() === '' ? null : v)

// ---------------- Users ----------------

export function UsersTab({ config, onChange, isEntra }: { config: IdentityConfig; onChange: (c: IdentityConfig) => void; isEntra: boolean }) {
  const [editing, setEditing] = useState<{ user: MockUser; index: number } | null>(null)
  const edit = (index: number) => setEditing({ user: structuredClone(config.users[index]), index })
  const remove = (index: number) => onChange({ ...config, users: config.users.filter((_, j) => j !== index) })
  const groupName = (id: string) => config.groups.find((g) => g.id === id)?.name ?? id
  const save = (user: MockUser, index: number) => {
    const users = [...config.users]
    if (index < 0) users.push(user)
    else users[index] = user
    onChange({ ...config, users })
    setEditing(null)
  }

  return (
    <Flex direction="column" gap="4">
      <Flex justify="between" align="center" gap="3" wrap="wrap">
        <Text size="2" color="gray">People you can sign in as. Pick one on the sign-in page; nobody has a password.</Text>
        <Button size="2" onClick={() => setEditing({ user: emptyUser(), index: -1 })}><PlusIcon /> Add user</Button>
      </Flex>
      {config.users.length === 0 ? (
        <Card size="2"><EmptyState compact title="No users yet">Add someone to sign in as.</EmptyState></Card>
      ) : (
        <Table.Root variant="surface" size="2">
          <Table.Header>
            <Table.Row>
              <Table.ColumnHeaderCell>User</Table.ColumnHeaderCell>
              <Table.ColumnHeaderCell className="hide-sm">Groups</Table.ColumnHeaderCell>
              <Table.ColumnHeaderCell className="hide-sm">Roles</Table.ColumnHeaderCell>
              <Table.ColumnHeaderCell width="96px" />
            </Table.Row>
          </Table.Header>
          <Table.Body>
            {config.users.map((u, i) => (
              <RightClickMenu key={u.id || i} entries={() => rowMenu({ onEdit: () => edit(i), copyLabel: 'Copy sign-in name', copy: u.username, onRemove: () => remove(i) })}>
                <Table.Row className="clickable-row" onClick={() => edit(i)}>
                  <Table.Cell>
                    <Flex gap="3" align="center">
                      <Initials name={u.displayName} size={32} />
                      <Flex direction="column" style={{ minWidth: 0 }}>
                        <Flex gap="2" align="center" wrap="wrap">
                          <Text weight="medium">{u.displayName || 'Unnamed'}</Text>
                          {u.disabled && <Badge color="red" variant="soft">Disabled</Badge>}
                          {u.claims.length > 0 && <Badge color="gray" variant="outline">+{u.claims.length} claim{u.claims.length === 1 ? '' : 's'}</Badge>}
                        </Flex>
                        <Text size="1" color="gray" truncate>{u.username}</Text>
                      </Flex>
                    </Flex>
                  </Table.Cell>
                  <Table.Cell className="hide-sm">
                    <Flex gap="1" wrap="wrap">{u.groups.map((g) => <Badge key={g} variant="soft" color="gray">{groupName(g)}</Badge>)}</Flex>
                  </Table.Cell>
                  <Table.Cell className="hide-sm">
                    <Flex gap="1" wrap="wrap">{u.roles.map((r) => <Badge key={r} variant="soft" color="indigo">{r}</Badge>)}</Flex>
                  </Table.Cell>
                  <Table.Cell justify="end" onClick={(e) => e.stopPropagation()}>
                    <Flex gap="3" justify="end">
                      <Tooltip content="Edit"><IconButton variant="ghost" color="gray" aria-label="Edit user" onClick={() => edit(i)}><Pencil1Icon /></IconButton></Tooltip>
                      <Tooltip content="Remove"><IconButton variant="ghost" color="red" aria-label="Remove user" onClick={() => remove(i)}><TrashIcon /></IconButton></Tooltip>
                    </Flex>
                  </Table.Cell>
                </Table.Row>
              </RightClickMenu>
            ))}
          </Table.Body>
        </Table.Root>
      )}
      {editing && (
        <UserDialog user={editing.user} isNew={editing.index < 0} groups={config.groups} isEntra={isEntra}
          domain={config.settings.domain} onCancel={() => setEditing(null)} onSave={(u) => save(u, editing.index)} />
      )}
    </Flex>
  )
}

function UserDialog({ user, isNew, groups, isEntra, domain, onCancel, onSave }: {
  user: MockUser
  isNew: boolean
  groups: MockGroup[]
  isEntra: boolean
  domain: string | null
  onCancel: () => void
  onSave: (user: MockUser) => void
}) {
  const [draft, setDraft] = useState(user)
  const set = (patch: Partial<MockUser>) => setDraft((d) => ({ ...d, ...patch }))
  const toggleGroup = (id: string) => set({ groups: draft.groups.includes(id) ? draft.groups.filter((g) => g !== id) : [...draft.groups, id] })
  const valid = draft.displayName.trim() !== '' && draft.username.trim() !== ''

  return (
    <Dialog.Root open onOpenChange={(o) => { if (!o) onCancel() }}>
      <Dialog.Content maxWidth="720px">
        <Dialog.Title>{isNew ? 'Add user' : `Edit ${user.displayName || 'user'}`}</Dialog.Title>
        <Flex direction="column" gap="5" className="dialog-scroll">
          <Grid columns={{ initial: '1', sm: '2' }} gap="4">
            <Field label="Display name *">
              <TextField.Root size="2" value={draft.displayName} placeholder="Name" onChange={(e) => {
                const displayName = e.target.value
                const [given, ...rest] = displayName.trim().split(/\s+/)
                // Fill the sign-in name and parts of the name while they're still empty, to save typing.
                set({
                  displayName,
                  givenName: isNew && !user.givenName ? given || null : draft.givenName,
                  familyName: isNew && !user.familyName ? rest.join(' ') || null : draft.familyName,
                  username: isNew && domain && (draft.username === '' || draft.username.endsWith(`@${domain}`))
                    ? `${displayName.trim().toLowerCase().replace(/\s+/g, '.').replace(/[^a-z0-9.\-_]/g, '')}@${domain}` : draft.username,
                })
              }} />
            </Field>
            <Field label="Sign-in name *" help={isEntra ? 'The UPN: preferred_username and upn.' : 'preferred_username, and what login_hint matches.'}>
              <TextField.Root size="2" value={draft.username} placeholder="name@example.com" onChange={(e) => set({ username: e.target.value })} />
            </Field>
            <Field label="Given name"><TextField.Root size="2" value={draft.givenName ?? ''} onChange={(e) => set({ givenName: nullIfEmpty(e.target.value) })} /></Field>
            <Field label="Family name"><TextField.Root size="2" value={draft.familyName ?? ''} onChange={(e) => set({ familyName: nullIfEmpty(e.target.value) })} /></Field>
            <Field label="Email"><TextField.Root size="2" value={draft.email ?? ''} placeholder="name@example.com" onChange={(e) => set({ email: nullIfEmpty(e.target.value) })} /></Field>
            <Field label="Job title"><TextField.Root size="2" value={draft.jobTitle ?? ''} onChange={(e) => set({ jobTitle: nullIfEmpty(e.target.value) })} /></Field>
            <Field label={isEntra ? 'Object ID (oid)' : 'User ID'} wide help={isEntra ? 'Match this to the id your app stores for the person, if it keeps one.' : 'The subject (sub) most templates send.'}>
              <Flex gap="2">
                <Box flexGrow="1"><TextField.Root size="2" value={draft.id} className="mono" onChange={(e) => set({ id: e.target.value.trim() })} /></Box>
                <Tooltip content="New random id"><IconButton size="2" variant="soft" color="gray" aria-label="New random id" onClick={() => set({ id: newId() })}><ReloadIcon /></IconButton></Tooltip>
              </Flex>
            </Field>
          </Grid>

          <Field label="Groups" help={groups.length === 0 ? 'Add groups on the Groups tab first.' : 'Click to add or remove.'}>
            <Flex gap="2" wrap="wrap">
              {groups.map((g) => {
                const on = draft.groups.includes(g.id)
                return (
                  <Button key={g.id} type="button" size="1" variant={on ? 'solid' : 'outline'} color={on ? undefined : 'gray'} radius="full"
                    aria-pressed={on} onClick={() => toggleGroup(g.id)}>{g.name}</Button>
                )
              })}
            </Flex>
          </Field>

          <Field label="Roles" help="App roles, sent in the roles claim. Press Enter after each.">
            <TagInput values={draft.roles} onChange={(roles) => set({ roles })} placeholder="Role name" />
          </Field>

          <Field label="Extra claims" help='Added to every token. Values that read as JSON (42, true, ["a","b"]) are sent as JSON.'>
            <Flex direction="column" gap="2">
              {draft.claims.map((c, i) => (
                <Flex key={i} gap="2" align="center">
                  <Box width="40%"><TextField.Root size="2" className="mono" value={c.name} placeholder="claim"
                    onChange={(e) => set({ claims: draft.claims.map((x, j) => (j === i ? { ...x, name: e.target.value } : x)) })} /></Box>
                  <Box flexGrow="1"><TextField.Root size="2" className="mono" value={c.value} placeholder="value"
                    onChange={(e) => set({ claims: draft.claims.map((x, j) => (j === i ? { ...x, value: e.target.value } : x)) })} /></Box>
                  <IconButton size="2" variant="ghost" color="gray" aria-label="Remove claim" onClick={() => set({ claims: draft.claims.filter((_, j) => j !== i) })}><Cross2Icon /></IconButton>
                </Flex>
              ))}
              <Box><Button size="2" variant="soft" color="gray" onClick={() => set({ claims: [...draft.claims, { name: '', value: '' }] })}><PlusIcon /> Add claim</Button></Box>
            </Flex>
          </Field>

          <Text as="label" size="2">
            <Flex gap="2" align="center">
              <Switch checked={draft.disabled} onCheckedChange={(disabled) => set({ disabled })} />
              Disabled: shown on the sign-in page, but signing in sends your app an error
            </Flex>
          </Text>
        </Flex>
        <Flex gap="3" justify="end" mt="5">
          <Button size="3" variant="soft" color="gray" onClick={onCancel}>Cancel</Button>
          <Button size="3" disabled={!valid} onClick={() => onSave({ ...draft, claims: draft.claims.filter((c) => c.name.trim() !== '') })}>
            {isNew ? 'Add user' : 'Done'}
          </Button>
        </Flex>
      </Dialog.Content>
    </Dialog.Root>
  )
}

// ---------------- Groups ----------------

export function GroupsTab({ config, onChange, isEntra }: { config: IdentityConfig; onChange: (c: IdentityConfig) => void; isEntra: boolean }) {
  const setGroup = (i: number, patch: Partial<MockGroup>) =>
    onChange({ ...config, groups: config.groups.map((g, j) => (j === i ? { ...g, ...patch } : g)) })
  const remove = (i: number) => {
    const id = config.groups[i].id
    onChange({
      ...config,
      groups: config.groups.filter((_, j) => j !== i),
      users: config.users.map((u) => ({ ...u, groups: u.groups.filter((g) => g !== id) })),
    })
  }
  const members = (id: string) => config.users.filter((u) => u.groups.includes(id)).length

  return (
    <Flex direction="column" gap="4">
      <Flex justify="between" align="center" gap="3" wrap="wrap">
        <Text size="2" color="gray">
          {isEntra
            ? 'Security groups. Tokens carry their object IDs (or names, in Settings), as Entra does.'
            : 'Groups, sent in the groups claim by name (change it in Settings).'}
        </Text>
        <Button size="2" onClick={() => onChange({ ...config, groups: [...config.groups, { id: newId(), name: '' }] })}><PlusIcon /> Add group</Button>
      </Flex>
      {config.groups.length === 0 ? (
        <Card size="2"><EmptyState compact title="No groups yet">Add a group, then put users in it.</EmptyState></Card>
      ) : (
        <Table.Root variant="surface" size="2">
          <Table.Header>
            <Table.Row>
              <Table.ColumnHeaderCell>Name</Table.ColumnHeaderCell>
              <Table.ColumnHeaderCell className="hide-sm">{isEntra ? 'Object ID' : 'ID'}</Table.ColumnHeaderCell>
              <Table.ColumnHeaderCell justify="end">Members</Table.ColumnHeaderCell>
              <Table.ColumnHeaderCell width="56px" />
            </Table.Row>
          </Table.Header>
          <Table.Body>
            {config.groups.map((g, i) => (
              <RightClickMenu key={i} entries={() => rowMenu({ copyLabel: 'Copy group id', copy: g.id, onRemove: () => remove(i) })}>
                <Table.Row align="center">
                  <Table.Cell><TextField.Root size="2" value={g.name} placeholder="Name" onChange={(e) => setGroup(i, { name: e.target.value })} /></Table.Cell>
                  <Table.Cell className="hide-sm">
                    <Flex gap="1" align="center">
                      <Box flexGrow="1"><TextField.Root size="2" className="mono" value={g.id} onChange={(e) => setGroup(i, { id: e.target.value.trim() })} /></Box>
                      <CopyButton value={g.id} />
                    </Flex>
                  </Table.Cell>
                  <Table.Cell justify="end">{members(g.id)}</Table.Cell>
                  <Table.Cell justify="end">
                    <Tooltip content="Remove"><IconButton variant="ghost" color="red" aria-label="Remove group" onClick={() => remove(i)}><TrashIcon /></IconButton></Tooltip>
                  </Table.Cell>
                </Table.Row>
              </RightClickMenu>
            ))}
          </Table.Body>
        </Table.Root>
      )}
    </Flex>
  )
}

// ---------------- Apps ----------------

export function AppsTab({ config, onChange, isEntra, oidc, saml }: {
  config: IdentityConfig
  onChange: (c: IdentityConfig) => void
  isEntra: boolean
  oidc: boolean
  saml: boolean
}) {
  const [editing, setEditing] = useState<{ app: MockApp; index: number } | null>(null)
  const edit = (index: number) => setEditing({ app: structuredClone(config.apps[index]), index })
  const remove = (index: number) => onChange({ ...config, apps: config.apps.filter((_, j) => j !== index) })
  const save = (app: MockApp, index: number) => {
    const apps = [...config.apps]
    if (index < 0) apps.push(app)
    else apps[index] = app
    onChange({ ...config, apps })
    setEditing(null)
  }

  return (
    <Flex direction="column" gap="4">
      <Flex justify="between" align="center" gap="3" wrap="wrap">
        <Text size="2" color="gray">
          {isEntra ? 'App registrations: web apps, APIs (with scopes) and services (with application permissions).' : 'Apps (clients) that sign in here.'}
          {config.settings.acceptUnknownApps ? ' Unknown apps are allowed too, so this list is optional.' : ''}
        </Text>
        <Button size="2" onClick={() => setEditing({ app: emptyApp(isEntra), index: -1 })}><PlusIcon /> Add app</Button>
      </Flex>
      {config.apps.length === 0 ? (
        <Card size="2"><EmptyState compact title="No apps yet">Add the apps that sign in here, or leave unknown apps allowed in Settings.</EmptyState></Card>
      ) : (
        <Grid columns={{ initial: '1', md: '2' }} gap="3">
          {config.apps.map((a, i) => (
            <RightClickMenu key={i} entries={() => rowMenu({ onEdit: () => edit(i), copyLabel: 'Copy client ID', copy: a.clientId, onRemove: () => remove(i) })}>
              <Card size="2" className="clickable-card" onClick={() => edit(i)}>
                <Flex direction="column" gap="2">
                  <Flex justify="between" align="start" gap="2">
                    <Flex direction="column" style={{ minWidth: 0 }}>
                      <Text weight="medium">{a.name || 'Unnamed app'}</Text>
                      <Flex gap="1" align="center" onClick={(e) => e.stopPropagation()}>
                        <Code size="1" variant="ghost" color="gray" style={{ wordBreak: 'break-all' }}>{a.clientId || 'no client ID'}</Code>
                        {a.clientId && <CopyButton value={a.clientId} label="Copy client ID" />}
                      </Flex>
                    </Flex>
                    <Tooltip content="Remove">
                      <IconButton variant="ghost" color="red" aria-label="Remove app"
                        onClick={(e) => { e.stopPropagation(); remove(i) }}><TrashIcon /></IconButton>
                    </Tooltip>
                  </Flex>
                  <Flex gap="1" wrap="wrap">
                    {a.samlEntityId && <Badge variant="soft" color="gray">SAML</Badge>}
                    {a.identifierUri && <Badge variant="soft" color="indigo">API · {a.scopes.length} scope{a.scopes.length === 1 ? '' : 's'}</Badge>}
                    {a.appRoles.length > 0 && <Badge variant="soft" color="amber">App permissions: {a.appRoles.join(', ')}</Badge>}
                    {a.clientSecret && <Badge variant="soft" color="gray">Secret set</Badge>}
                    {a.redirectUris.length > 0 && <Badge variant="soft" color="gray">{a.redirectUris.length} redirect URI{a.redirectUris.length === 1 ? '' : 's'}</Badge>}
                  </Flex>
                </Flex>
              </Card>
            </RightClickMenu>
          ))}
        </Grid>
      )}
      {editing && (
        <AppDialog app={editing.app} isNew={editing.index < 0} isEntra={isEntra} oidc={oidc} saml={saml}
          onCancel={() => setEditing(null)} onSave={(a) => save(a, editing.index)} />
      )}
    </Flex>
  )
}

function randomSecret(): string {
  const bytes = crypto.getRandomValues(new Uint8Array(30))
  return btoa(String.fromCharCode(...bytes)).replace(/[+/=]/g, '').slice(0, 40)
}

function AppDialog({ app, isNew, isEntra, oidc, saml, onCancel, onSave }: {
  app: MockApp
  isNew: boolean
  isEntra: boolean
  oidc: boolean
  saml: boolean
  onCancel: () => void
  onSave: (app: MockApp) => void
}) {
  const [draft, setDraft] = useState(app)
  const set = (patch: Partial<MockApp>) => setDraft((d) => ({ ...d, ...patch }))
  const valid = draft.name.trim() !== '' && draft.clientId.trim() !== ''

  return (
    <Dialog.Root open onOpenChange={(o) => { if (!o) onCancel() }}>
      <Dialog.Content maxWidth="720px">
        <Dialog.Title>{isNew ? 'Add app' : `Edit ${app.name || 'app'}`}</Dialog.Title>
        <Flex direction="column" gap="5" className="dialog-scroll">
          <Grid columns={{ initial: '1', sm: '2' }} gap="4">
            <Field label="Name *"><TextField.Root size="2" value={draft.name} placeholder="Name" onChange={(e) => set({ name: e.target.value })} /></Field>
            <Field label={isEntra ? 'Application (client) ID *' : 'Client ID *'}>
              <Flex gap="2">
                <Box flexGrow="1"><TextField.Root size="2" className="mono" value={draft.clientId} onChange={(e) => set({ clientId: e.target.value })} /></Box>
                <Tooltip content="New random id"><IconButton size="2" variant="soft" color="gray" aria-label="New random id" onClick={() => set({ clientId: newId() })}><ReloadIcon /></IconButton></Tooltip>
              </Flex>
            </Field>
          </Grid>

          {oidc && (
            <>
              <Field label="Client secret" help="Leave empty to accept any secret, or none. Set it to make the token endpoint check it.">
                <Flex gap="2" align="center">
                  <Box flexGrow="1"><TextField.Root size="2" className="mono" value={draft.clientSecret ?? ''} onChange={(e) => set({ clientSecret: nullIfEmpty(e.target.value) })} /></Box>
                  <Button size="2" variant="soft" color="gray" onClick={() => set({ clientSecret: randomSecret() })}>Generate</Button>
                  {draft.clientSecret && <CopyButton value={draft.clientSecret} label="Copy secret" look="field" />}
                </Flex>
              </Field>
              <Field label="Redirect URIs" help="Empty: any address is allowed. Press Enter after each.">
                <TagInput mono values={draft.redirectUris} onChange={(redirectUris) => set({ redirectUris })} placeholder="https://localhost:5001/signin-oidc" />
              </Field>
              <Card variant="surface" size="2">
                <Flex direction="column" gap="4">
                  <Text size="2" weight="medium">As an API</Text>
                  <Grid columns={{ initial: '1', sm: '2' }} gap="4">
                    <Field label={isEntra ? 'Application ID URI' : 'Audience'} help={isEntra ? 'Scopes like api://…/access_as_user ask for a token for this app.' : 'The aud other apps ask for.'}>
                      <Flex gap="2">
                        <Box flexGrow="1"><TextField.Root size="2" className="mono" value={draft.identifierUri ?? ''} onChange={(e) => set({ identifierUri: nullIfEmpty(e.target.value) })} /></Box>
                        {isEntra && !draft.identifierUri && draft.clientId && (
                          <Button size="2" variant="soft" color="gray" onClick={() => set({ identifierUri: `api://${draft.clientId}` })}>Use api://</Button>
                        )}
                      </Flex>
                    </Field>
                    {isEntra && (
                      <Field label="Access token version" help="v2 tokens have the client ID as aud; v1 tokens the URI.">
                        <Select.Root size="2" value={String(draft.accessTokenVersion)} onValueChange={(v) => set({ accessTokenVersion: Number(v) })}>
                          <Select.Trigger />
                          <Select.Content><Select.Item value="2">v2.0</Select.Item><Select.Item value="1">v1.0</Select.Item></Select.Content>
                        </Select.Root>
                      </Field>
                    )}
                  </Grid>
                  <Field label="Scopes it exposes" help={isEntra ? 'Delegated permissions, e.g. access_as_user. Empty: any scope is accepted.' : 'Scopes apps may ask for.'}>
                    <TagInput mono values={draft.scopes} onChange={(scopes) => set({ scopes })} placeholder="scope" />
                  </Field>
                </Flex>
              </Card>
              <Field label={isEntra ? 'Application permissions it has' : 'Roles for client credentials'}
                help="Sent in the roles claim when this app signs in as itself (client credentials).">
                <TagInput mono values={draft.appRoles} onChange={(appRoles) => set({ appRoles })} placeholder="Permission name" />
              </Field>
            </>
          )}

          {saml && (
            <Card variant="surface" size="2">
              <Flex direction="column" gap="4">
                <Text size="2" weight="medium">SAML</Text>
                <Grid columns={{ initial: '1', sm: '2' }} gap="4">
                  <Field label="Entity ID (identifier)" help="The Issuer in the app's AuthnRequest.">
                    <TextField.Root size="2" className="mono" value={draft.samlEntityId ?? ''} placeholder="urn:example:app" onChange={(e) => set({ samlEntityId: nullIfEmpty(e.target.value) })} />
                  </Field>
                  <Field label="Reply URL (ACS)" help="Used when the request doesn't name one.">
                    <TextField.Root size="2" className="mono" value={draft.samlAcsUrl ?? ''} placeholder="https://localhost:5001/Saml2/Acs" onChange={(e) => set({ samlAcsUrl: nullIfEmpty(e.target.value) })} />
                  </Field>
                </Grid>
              </Flex>
            </Card>
          )}
        </Flex>
        <Flex gap="3" justify="end" mt="5">
          <Button size="3" variant="soft" color="gray" onClick={onCancel}>Cancel</Button>
          <Button size="3" disabled={!valid} onClick={() => onSave({ ...draft, clientId: draft.clientId.trim() })}>{isNew ? 'Add app' : 'Done'}</Button>
        </Flex>
      </Dialog.Content>
    </Dialog.Root>
  )
}
