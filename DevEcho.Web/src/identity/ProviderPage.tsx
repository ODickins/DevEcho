import { useEffect, useMemo, useState } from 'react'
import { Link, useNavigate } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  AlertDialog, Badge, Box, Button, Callout, Card, Code, DropdownMenu, Flex, Grid, Heading, Select, Switch, Table, Tabs, Text, TextField,
} from '@radix-ui/themes'
import { ChevronDownIcon, DownloadIcon, ExclamationTriangleIcon, IdCardIcon, PlayIcon, TrashIcon } from '@radix-ui/react-icons'
import { basePath } from '../api'
import { EmptyState, ErrorCallout, LoadingState, PageBody, PageHeader } from '../components/Page'
import { identityApi, type IdentityConfig, type MockApp, type Provider } from './identityApi'
import { AppsTab, GroupsTab, UsersTab } from './ProviderTabs'
import { CopyButton } from './parts'

interface Draft {
  name: string
  slug: string
  enabled: boolean
  config: IdentityConfig
}

const toDraft = (p: Provider): Draft => ({ name: p.name, slug: p.slug, enabled: p.enabled, config: structuredClone(p.config) })

export function ProviderPage({ providerId }: { providerId: string }) {
  const provider = useQuery({ queryKey: ['identity-provider', providerId], queryFn: () => identityApi.provider(providerId) })
  if (provider.isPending) return <PageBody><LoadingState label="Loading provider…" /></PageBody>
  if (provider.isError) {
    return (
      <PageBody>
        <PageHeader title="Identity provider" crumbs={[{ label: 'Identity', to: '/identity' }]} />
        {provider.error.message.startsWith('404') || provider.error.message.includes("couldn't find")
          ? (
            <Card size="3">
              <EmptyState icon={<IdCardIcon />} title="We can't find that provider"
                action={<Button asChild variant="soft"><Link to="/identity">Back to Identity</Link></Button>}>
                It may have been deleted.
              </EmptyState>
            </Card>
          )
          : <ErrorCallout>{provider.error.message}</ErrorCallout>}
      </PageBody>
    )
  }
  return <ProviderEditor key={provider.data.updatedAt} provider={provider.data} />
}

function ProviderEditor({ provider }: { provider: Provider }) {
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const [draft, setDraft] = useState<Draft>(() => toDraft(provider))
  const [tab, setTab] = useState('users')
  const dirty = useMemo(() => JSON.stringify(draft) !== JSON.stringify(toDraft(provider)), [draft, provider])
  const isEntra = provider.template === 'entra-id'
  const setConfig = (config: IdentityConfig) => setDraft((d) => ({ ...d, config }))

  const save = useMutation({
    mutationFn: () => identityApi.update(provider.id, draft),
    onSuccess: async (saved) => {
      queryClient.setQueryData(['identity-provider', provider.id], saved)
      await queryClient.invalidateQueries({ queryKey: ['identity-providers'] })
    },
  })
  const remove = useMutation({
    mutationFn: () => identityApi.remove(provider.id),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ['identity-providers'] })
      navigate('/identity')
    },
  })

  // Leaving with unsaved changes asks first, as the browser allows.
  useEffect(() => {
    if (!dirty) return
    const onBeforeUnload = (e: BeforeUnloadEvent) => e.preventDefault()
    window.addEventListener('beforeunload', onBeforeUnload)
    return () => window.removeEventListener('beforeunload', onBeforeUnload)
  }, [dirty])

  const fieldErrors = save.error && 'errors' in save.error ? Object.entries((save.error as { errors: Record<string, string[]> }).errors) : []

  return (
    <PageBody>
      <PageHeader
        crumbs={[{ label: 'Identity', to: '/identity' }, { label: provider.name }]}
        title={provider.name}
        badge={(
          <Flex gap="2">
            <Badge color="indigo" variant="soft" size="2">{provider.templateName}</Badge>
            {!provider.enabled && <Badge color="gray" variant="soft" size="2">Off</Badge>}
          </Flex>
        )}
        description={<>{provider.oidc ? 'Authority' : 'Entity ID'} <Code size="2" variant="ghost" style={{ wordBreak: 'break-all' }}>{provider.authority}</Code></>}
        actions={(
          <>
            <TrySignIn provider={provider} dirty={dirty} />
            <Button size="3" disabled={!dirty || save.isPending} loading={save.isPending} onClick={() => save.mutate()}>Save</Button>
          </>
        )}
      />

      {dirty && (
        <Callout.Root color="amber" mb="4" size="1">
          <Callout.Icon><ExclamationTriangleIcon /></Callout.Icon>
          <Callout.Text>You have unsaved changes. Sign-ins use the saved version until you save.</Callout.Text>
        </Callout.Root>
      )}
      {save.isError && (
        <Box mb="4">
          <ErrorCallout>
            {fieldErrors.length > 0 ? (
              <Flex direction="column" gap="1" asChild>
                <span>{fieldErrors.map(([key, messages]) => <span key={key}><Code size="1" variant="ghost">{key}</Code> {messages.join(' ')}</span>)}</span>
              </Flex>
            ) : save.error.message}
          </ErrorCallout>
        </Box>
      )}

      <Tabs.Root value={tab} onValueChange={setTab}>
        <Tabs.List size="2" className="provider-tabs">
          <Tabs.Trigger value="users">Users <Badge ml="2" variant="soft" color="gray" radius="full">{draft.config.users.length}</Badge></Tabs.Trigger>
          <Tabs.Trigger value="groups">Groups <Badge ml="2" variant="soft" color="gray" radius="full">{draft.config.groups.length}</Badge></Tabs.Trigger>
          <Tabs.Trigger value="apps">Apps <Badge ml="2" variant="soft" color="gray" radius="full">{draft.config.apps.length}</Badge></Tabs.Trigger>
          <Tabs.Trigger value="connect">Connect your app</Tabs.Trigger>
          <Tabs.Trigger value="settings">Settings</Tabs.Trigger>
          <Tabs.Trigger value="activity">Activity</Tabs.Trigger>
        </Tabs.List>
        <Box pt="5">
          <Tabs.Content value="users"><UsersTab config={draft.config} onChange={setConfig} isEntra={isEntra} /></Tabs.Content>
          <Tabs.Content value="groups"><GroupsTab config={draft.config} onChange={setConfig} isEntra={isEntra} /></Tabs.Content>
          <Tabs.Content value="apps"><AppsTab config={draft.config} onChange={setConfig} isEntra={isEntra} oidc={provider.oidc} saml={provider.saml} /></Tabs.Content>
          <Tabs.Content value="connect"><ConnectTab provider={provider} /></Tabs.Content>
          <Tabs.Content value="settings">
            <SettingsTab provider={provider} draft={draft} onChange={setDraft} onDelete={() => remove.mutate()} deleting={remove.isPending} />
          </Tabs.Content>
          <Tabs.Content value="activity">{tab === 'activity' && <ActivityTab providerId={provider.id} />}</Tabs.Content>
        </Box>
      </Tabs.Root>
    </PageBody>
  )
}

// ---------------- Try sign-in ----------------

const TRY_KEY = 'devecho-identity-try'

export interface TryState {
  providerId: string
  clientId: string
  verifier: string
  state: string
  redirectUri: string
}

function base64Url(bytes: Uint8Array): string {
  return btoa(String.fromCharCode(...bytes)).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '')
}

async function startOidcTry(provider: Provider, app: MockApp | null) {
  const verifier = base64Url(crypto.getRandomValues(new Uint8Array(32)))
  // crypto.subtle only exists on secure origins (localhost counts); elsewhere fall back to the plain PKCE method.
  const challenge = crypto.subtle
    ? base64Url(new Uint8Array(await crypto.subtle.digest('SHA-256', new TextEncoder().encode(verifier))))
    : verifier
  const state = base64Url(crypto.getRandomValues(new Uint8Array(12)))
  const redirectUri = `${window.location.origin}${basePath}/identity/${provider.id}/try`
  const clientId = app?.clientId ?? 'devecho-try'
  const saved: TryState = { providerId: provider.id, clientId, verifier, state, redirectUri }
  sessionStorage.setItem(TRY_KEY, JSON.stringify(saved))
  const url = new URL(provider.endpoints.authorize!)
  url.searchParams.set('client_id', clientId)
  url.searchParams.set('response_type', 'code')
  url.searchParams.set('redirect_uri', redirectUri)
  url.searchParams.set('scope', 'openid profile email offline_access')
  url.searchParams.set('state', state)
  url.searchParams.set('nonce', base64Url(crypto.getRandomValues(new Uint8Array(12))))
  url.searchParams.set('code_challenge', challenge)
  url.searchParams.set('code_challenge_method', crypto.subtle ? 'S256' : 'plain')
  url.searchParams.set('prompt', 'login')
  window.location.assign(url.toString())
}

export function readTryState(): TryState | null {
  try {
    return JSON.parse(sessionStorage.getItem(TRY_KEY) ?? 'null') as TryState | null
  } catch {
    return null
  }
}

function TrySignIn({ provider, dirty }: { provider: Provider; dirty: boolean }) {
  const oidcApps = provider.config.apps.filter((a) => !a.samlEntityId)
  const samlApps = provider.config.apps.filter((a) => a.samlEntityId)
  const trySaml = useMutation({
    mutationFn: (app: MockApp | null) => identityApi.trySaml(provider.id, app?.clientId ?? null),
    onSuccess: (r) => window.location.assign(r.url),
  })
  return (
    <DropdownMenu.Root>
      <DropdownMenu.Trigger>
        <Button size="3" variant="soft" disabled={!provider.enabled} title={provider.enabled ? undefined : 'Switch the provider on to try it'}>
          <PlayIcon /> Try sign-in <ChevronDownIcon />
        </Button>
      </DropdownMenu.Trigger>
      <DropdownMenu.Content align="end" size="2" style={{ minWidth: 260 }}>
        {dirty && <DropdownMenu.Label>Uses the saved version</DropdownMenu.Label>}
        {provider.oidc && (
          <>
            <DropdownMenu.Label>OpenID Connect, as</DropdownMenu.Label>
            {oidcApps.map((a) => <DropdownMenu.Item key={a.clientId} onSelect={() => void startOidcTry(provider, a)}>{a.name}</DropdownMenu.Item>)}
            {oidcApps.length === 0 && <DropdownMenu.Item onSelect={() => void startOidcTry(provider, null)}>A test app</DropdownMenu.Item>}
          </>
        )}
        {provider.saml && (
          <>
            {provider.oidc && <DropdownMenu.Separator />}
            <DropdownMenu.Label>SAML, as</DropdownMenu.Label>
            {samlApps.map((a) => <DropdownMenu.Item key={a.clientId} onSelect={() => trySaml.mutate(a)}>{a.name}</DropdownMenu.Item>)}
            {samlApps.length === 0 && <DropdownMenu.Item onSelect={() => trySaml.mutate(null)}>A test app</DropdownMenu.Item>}
          </>
        )}
      </DropdownMenu.Content>
    </DropdownMenu.Root>
  )
}

// ---------------- Connect your app ----------------

function ConnectTab({ provider }: { provider: Provider }) {
  return (
    <Flex direction="column" gap="5">
      <Grid columns={{ initial: '1', md: provider.guides.length > 1 ? '2' : '1' }} gap="4">
        {provider.guides.map((g) => (
          <Card key={g.title} size="2">
            <Flex direction="column" gap="3">
              <Heading as="h3" size="3">{g.title}: step by step</Heading>
              <ol className="connect-steps">
                {g.steps.map((step, i) => <li key={i}><Text size="2">{step}</Text></li>)}
              </ol>
            </Flex>
          </Card>
        ))}
      </Grid>

      <Card size="2">
        <Flex direction="column" gap="1">
          {provider.connection.filter((c) => c.value).map((c) => (
            <Flex key={c.label} className="connect-row" gap="3" align="start">
              <Box className="connect-label"><Text size="2" color="gray">{c.label}</Text></Box>
              <Flex direction="column" gap="1" style={{ minWidth: 0, flex: 1 }}>
                <Flex gap="2" align="center">
                  <Code size="2" variant="ghost" style={{ wordBreak: 'break-all' }}>{c.value}</Code>
                  <CopyButton value={c.value} />
                </Flex>
                {c.help && <Text size="1" color="gray">{c.help}</Text>}
              </Flex>
            </Flex>
          ))}
        </Flex>
      </Card>

      {provider.snippets.map((s) => (
        <Flex key={s.title} direction="column" gap="2">
          <Flex justify="between" align="center">
            <Heading as="h3" size="3">{s.title}</Heading>
            <CopyButton value={s.code} label="Copy code" />
          </Flex>
          <pre className="code-block">{s.code}</pre>
        </Flex>
      ))}

      <Card size="2">
        <Flex justify="between" align="center" gap="4" wrap="wrap">
          <Flex direction="column" gap="1">
            <Text weight="medium">Signing certificate</Text>
            <Text size="2" color="gray">
              Tokens and SAML assertions are signed with it. Apps usually fetch it from the keys or metadata address; some SAML apps want the file.
            </Text>
            <Text size="1" color="gray">Thumbprint <Code size="1" variant="ghost">{provider.certificate.thumbprint}</Code> · valid until {new Date(provider.certificate.notAfter).toLocaleDateString()}</Text>
          </Flex>
          <Button size="2" variant="soft" color="gray" asChild>
            <a href={identityApi.certificateUrl(provider.id)} download><DownloadIcon /> Download (.pem)</a>
          </Button>
        </Flex>
      </Card>

      {provider.oidc && <Callout.Root color="gray" size="1">
        <Callout.Text>
          We answer over plain http, so switch off your library's HTTPS check for this authority in development
          (RequireHttpsMetadata = false in ASP.NET Core). The Identity guide has examples for other stacks.
        </Callout.Text>
      </Callout.Root>}
    </Flex>
  )
}

// ---------------- Settings ----------------

function SettingsTab({ provider, draft, onChange, onDelete, deleting }: {
  provider: Provider
  draft: Draft
  onChange: (d: Draft) => void
  onDelete: () => void
  deleting: boolean
}) {
  const s = draft.config.settings
  const set = (patch: Partial<typeof s>) => onChange({ ...draft, config: { ...draft.config, settings: { ...s, ...patch } } })
  const isEntra = provider.template === 'entra-id'

  const toggle = (label: string, help: string, checked: boolean, onCheckedChange: (v: boolean) => void) => (
    <Text as="label" size="2">
      <Flex gap="3" align="start">
        <Switch mt="1" checked={checked} onCheckedChange={onCheckedChange} />
        <Flex direction="column" gap="1">
          <Text weight="medium">{label}</Text>
          <Text color="gray" size="1">{help}</Text>
        </Flex>
      </Flex>
    </Text>
  )

  return (
    <Flex direction="column" gap="5">
      <Card size="3">
        <Grid columns={{ initial: '1', sm: '2' }} gap="5">
          <label className="form-label">
            <Text size="2" weight="medium">Name</Text>
            <TextField.Root size="2" value={draft.name} onChange={(e) => onChange({ ...draft, name: e.target.value })} />
          </label>
          <label className="form-label">
            <Text size="2" weight="medium">Address name</Text>
            <TextField.Root size="2" className="mono" value={draft.slug} onChange={(e) => onChange({ ...draft, slug: e.target.value.toLowerCase() })}>
              <TextField.Slot><Text size="1" color="gray">{basePath}/idp/</Text></TextField.Slot>
            </TextField.Root>
            <Text size="1" color="gray">Changing it changes every address apps use.</Text>
          </label>
          {provider.tenantLabel && (
            <label className="form-label">
              <Text size="2" weight="medium">{provider.tenantLabel}</Text>
              <TextField.Root size="2" className="mono" value={s.tenant ?? ''} onChange={(e) => set({ tenant: e.target.value || null })} />
            </label>
          )}
          <label className="form-label">
            <Text size="2" weight="medium">{isEntra ? 'Primary domain' : provider.template === 'google' ? 'Workspace domain (hd)' : 'Domain'}</Text>
            <TextField.Root size="2" value={s.domain ?? ''} placeholder="example.com" onChange={(e) => set({ domain: e.target.value || null })} />
            <Text size="1" color="gray">Used for new users' sign-in names{isEntra ? ', and accepted in place of the tenant ID' : ''}.</Text>
          </label>
          <label className="form-label">
            <Text size="2" weight="medium">Token lifetime (minutes)</Text>
            <TextField.Root size="2" type="number" min={1} max={1440} value={s.tokenLifetimeMinutes}
              onChange={(e) => set({ tokenLifetimeMinutes: Number(e.target.value) })} />
          </label>
          <label className="form-label">
            <Text size="2" weight="medium">Groups claim</Text>
            <Select.Root size="2" value={s.groupClaim} onValueChange={(v) => set({ groupClaim: v as typeof s.groupClaim })}>
              <Select.Trigger />
              <Select.Content>
                <Select.Item value="ids">Group IDs{isEntra ? ' (Entra default)' : ''}</Select.Item>
                <Select.Item value="names">Group names</Select.Item>
                <Select.Item value="none">Don't send groups</Select.Item>
              </Select.Content>
            </Select.Root>
          </label>
          <Box gridColumn="1 / -1">
            <label className="form-label">
              <Text size="2" weight="medium">Public address</Text>
              <TextField.Root size="2" className="mono" value={s.publicBaseUrl ?? ''} placeholder="http://localhost:5080"
                onChange={(e) => set({ publicBaseUrl: e.target.value || null })} />
              <Text size="1" color="gray">
                Leave empty unless apps call us by another name than your browser does (say, a Docker service name). Then put the address
                your browser uses here: the issuer and sign-in pages use it, while tokens and keys stay on the name the app called.
              </Text>
            </label>
          </Box>
        </Grid>
      </Card>

      <Card size="3">
        <Flex direction="column" gap="4">
          {toggle('Provider on', 'Off: every address answers 404, as if the provider were down.', draft.enabled, (enabled) => onChange({ ...draft, enabled }))}
          {toggle('Accept unknown apps', 'Apps not listed under Apps can sign in, with any redirect address.', s.acceptUnknownApps, (v) => set({ acceptUnknownApps: v }))}
          {toggle('Remember the last user', 'Pre-selects them on the sign-in page and lets silent sign-in (prompt=none) work.', s.rememberLastUser, (v) => set({ rememberLastUser: v }))}
          {isEntra && toggle('Use the real Entra issuer',
            'Tokens say https://login.microsoftonline.com/{tenant}/v2.0 (and sts.windows.net for v1), for apps that check a fixed issuer.',
            s.realIssuer, (v) => set({ realIssuer: v }))}
          {provider.saml && toggle('Sign the whole SAML response', 'The assertion is always signed; this signs the outer Response too.', s.signSamlResponse, (v) => set({ signSamlResponse: v }))}
        </Flex>
      </Card>

      {provider.saml && (
        <Card size="3">
          <label className="form-label" style={{ maxWidth: 360 }}>
            <Text size="2" weight="medium">SAML NameID format</Text>
            <Select.Root size="2" value={s.samlNameIdFormat} onValueChange={(v) => set({ samlNameIdFormat: v as typeof s.samlNameIdFormat })}>
              <Select.Trigger />
              <Select.Content>
                <Select.Item value="email">Email address{isEntra ? ' (the UPN)' : ''}</Select.Item>
                <Select.Item value="persistent">Persistent</Select.Item>
                <Select.Item value="transient">Transient</Select.Item>
                <Select.Item value="unspecified">Unspecified</Select.Item>
              </Select.Content>
            </Select.Root>
          </label>
        </Card>
      )}

      <Card size="3">
        <Flex justify="between" align="center" gap="4" wrap="wrap">
          <Flex direction="column" gap="1">
            <Text weight="medium">Export or delete</Text>
            <Text size="2" color="gray">
              Export saves this provider as JSON, which Import and DevEcho__IdentitySeedFile read.
              {provider.config.apps.some((a) => a.clientSecret) && ' Client secrets are in the file as plain text.'}
            </Text>
          </Flex>
          <Flex gap="3">
            <Button size="2" variant="soft" color="gray" asChild>
              <a href={identityApi.exportUrl(provider.id)} download><DownloadIcon /> Export</a>
            </Button>
            <AlertDialog.Root>
              <AlertDialog.Trigger><Button size="2" variant="soft" color="red" loading={deleting}><TrashIcon /> Delete</Button></AlertDialog.Trigger>
              <AlertDialog.Content maxWidth="440px">
                <AlertDialog.Title>Delete {provider.name}?</AlertDialog.Title>
                <AlertDialog.Description size="2">Apps using it can't sign in any more, and its signing key is gone for good.</AlertDialog.Description>
                <Flex gap="3" justify="end" mt="4">
                  <AlertDialog.Cancel><Button size="3" variant="soft" color="gray">Cancel</Button></AlertDialog.Cancel>
                  <AlertDialog.Action><Button size="3" color="red" onClick={onDelete}>Delete</Button></AlertDialog.Action>
                </Flex>
              </AlertDialog.Content>
            </AlertDialog.Root>
          </Flex>
        </Flex>
      </Card>
    </Flex>
  )
}

// ---------------- Activity ----------------

function ActivityTab({ providerId }: { providerId: string }) {
  const activity = useQuery({ queryKey: ['identity-activity', providerId], queryFn: () => identityApi.activity(providerId), refetchInterval: 3000 })
  if (activity.isPending) return <LoadingState />
  if (activity.isError) return <ErrorCallout>{activity.error.message}</ErrorCallout>
  if (activity.data.length === 0) {
    return <Card size="2"><EmptyState compact title="Nothing yet">Sign-ins and token requests show up here as they happen (kept in memory until a restart).</EmptyState></Card>
  }
  return (
    <Table.Root variant="surface" size="2">
      <Table.Header>
        <Table.Row>
          <Table.ColumnHeaderCell>When</Table.ColumnHeaderCell>
          <Table.ColumnHeaderCell>What</Table.ColumnHeaderCell>
          <Table.ColumnHeaderCell className="hide-sm">User</Table.ColumnHeaderCell>
          <Table.ColumnHeaderCell className="hide-sm">App</Table.ColumnHeaderCell>
          <Table.ColumnHeaderCell className="hide-md">Detail</Table.ColumnHeaderCell>
        </Table.Row>
      </Table.Header>
      <Table.Body>
        {activity.data.map((a, i) => (
          <Table.Row key={i}>
            <Table.Cell><Text size="2" color="gray" style={{ whiteSpace: 'nowrap' }}>{new Date(a.at).toLocaleTimeString()}</Text></Table.Cell>
            <Table.Cell><Badge color={a.failed ? 'red' : 'green'} variant="soft">{a.kind}</Badge></Table.Cell>
            <Table.Cell className="hide-sm">{a.user ?? '–'}</Table.Cell>
            <Table.Cell className="hide-sm">{a.app ?? '–'}</Table.Cell>
            <Table.Cell className="hide-md"><Text size="1" color="gray" style={{ wordBreak: 'break-word' }}>{a.detail}</Text></Table.Cell>
          </Table.Row>
        ))}
      </Table.Body>
    </Table.Root>
  )
}
