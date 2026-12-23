import { useRef, useState } from 'react'
import { Link, useNavigate, useParams } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Badge, Box, Button, Card, Code, Dialog, Flex, Grid, Heading, Switch, Table, Text, TextField } from '@radix-ui/themes'
import { CopyIcon, DownloadIcon, IdCardIcon, PlusIcon, TrashIcon, UploadIcon } from '@radix-ui/react-icons'
import { basePath } from '../api'
import { copyText, RightClickMenu, type MenuEntry } from '../components/ActionMenu'
import { ConfirmDialog } from '../components/ConfirmDialog'
import { EmptyState, ErrorCallout, LoadingState, PageBody, PageHeader } from '../components/Page'
import { identityApi, type IdentityTemplate, type ProviderSummary } from './identityApi'
import { ProviderPage } from './ProviderPage'
import { TryResultPage } from './TryResultPage'
import './identity.css'

export function IdentityPage() {
  const { providerId, sub } = useParams()
  if (providerId && sub === 'try') return <TryResultPage providerId={providerId} />
  if (providerId) return <ProviderPage key={providerId} providerId={providerId} />
  return <ProviderList />
}

function ProviderList() {
  const navigate = useNavigate()
  const providers = useQuery({ queryKey: ['identity-providers'], queryFn: identityApi.providers })
  const hasAny = (providers.data?.length ?? 0) > 0
  const queryClient = useQueryClient()
  const [deleting, setDeleting] = useState<ProviderSummary | null>(null)
  const remove = useMutation({
    mutationFn: identityApi.remove,
    onSuccess: async () => {
      setDeleting(null)
      await queryClient.invalidateQueries({ queryKey: ['identity-providers'] })
    },
  })
  const rowMenu = (p: ProviderSummary): MenuEntry[] => [
    { label: 'Copy address', icon: <CopyIcon />, onSelect: () => copyText(p.authority) },
    { label: 'Export', icon: <DownloadIcon />, download: identityApi.exportUrl(p.id) },
    'separator',
    { label: 'Delete', icon: <TrashIcon />, color: 'red', onSelect: () => { remove.reset(); setDeleting(p) } },
  ]

  return (
    <PageBody>
      <PageHeader
        title="Identity"
        description="Mock sign-in providers such as Entra ID, Auth0 or Keycloak. Point your app at one, and when it sends you to sign in, you pick a user from a list. No passwords, and you choose their groups, roles and claims."
        actions={(
          <Flex gap="3" wrap="wrap">
            <ImportProvidersDialog />
            <NewProviderDialog />
          </Flex>
        )}
      />
      {providers.isPending ? <LoadingState label="Loading providers…" />
        : providers.isError ? <ErrorCallout>{providers.error.message}</ErrorCallout>
        : !hasAny ? (
          <Card size="3">
            <EmptyState icon={<IdCardIcon />} title="No identity providers yet"
              action={<NewProviderDialog label="Create your first provider" />}>
              Start from a template: Microsoft Entra ID, Auth0, Okta, Keycloak, Google, Amazon Cognito, or plain OpenID Connect or SAML.
              Each comes with sample users, groups and apps you can change.
            </EmptyState>
          </Card>
        ) : (
          <Table.Root variant="surface" size="2">
            <Table.Header>
              <Table.Row>
                <Table.ColumnHeaderCell>Provider</Table.ColumnHeaderCell>
                <Table.ColumnHeaderCell className="hide-md">Address</Table.ColumnHeaderCell>
                <Table.ColumnHeaderCell className="hide-sm" justify="end">Users</Table.ColumnHeaderCell>
                <Table.ColumnHeaderCell className="hide-sm" justify="end">Groups</Table.ColumnHeaderCell>
                <Table.ColumnHeaderCell className="hide-sm" justify="end">Apps</Table.ColumnHeaderCell>
              </Table.Row>
            </Table.Header>
            <Table.Body>
              {providers.data.map((p) => (
                <RightClickMenu key={p.id} to={`/identity/${p.id}`} entries={() => rowMenu(p)}>
                  <Table.Row align="center" className="clickable-row" onClick={() => navigate(`/identity/${p.id}`)}>
                    <Table.Cell>
                      <Flex direction="column" gap="1">
                        <Flex gap="2" align="center" wrap="wrap">
                          <Link to={`/identity/${p.id}`} style={{ textDecoration: 'none', color: 'inherit' }} onClick={(e) => e.stopPropagation()}>
                            <Text weight="medium" color={p.enabled ? undefined : 'gray'} highContrast={p.enabled}>{p.name}</Text>
                          </Link>
                          <Badge variant="soft" color="indigo">{p.templateName}</Badge>
                          {!p.enabled && <Badge variant="soft" color="gray">Off</Badge>}
                        </Flex>
                        <Text size="1" color="gray" className="show-md" style={{ wordBreak: 'break-all' }}>{p.authority}</Text>
                      </Flex>
                    </Table.Cell>
                    <Table.Cell className="hide-md"><Code size="1" variant="ghost" style={{ wordBreak: 'break-all' }}>{p.authority}</Code></Table.Cell>
                    <Table.Cell className="hide-sm" justify="end">{p.users}</Table.Cell>
                    <Table.Cell className="hide-sm" justify="end">{p.groups}</Table.Cell>
                    <Table.Cell className="hide-sm" justify="end">{p.apps}</Table.Cell>
                  </Table.Row>
                </RightClickMenu>
              ))}
            </Table.Body>
          </Table.Root>
        )}
      {deleting && (
        <ConfirmDialog title={`Delete ${deleting.name}?`} action="Delete" error={remove.error} busy={remove.isPending}
          onClose={() => setDeleting(null)} onConfirm={() => remove.mutate(deleting.id)}>
          Apps using it can't sign in any more, and its signing key is gone for good.
        </ConfirmDialog>
      )}
    </PageBody>
  )
}

function NewProviderDialog({ label = 'New provider' }: { label?: string }) {
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const [open, setOpen] = useState(false)
  const [chosen, setChosen] = useState<IdentityTemplate | null>(null)
  const [name, setName] = useState('')
  const [empty, setEmpty] = useState(false)
  const templates = useQuery({ queryKey: ['identity-templates'], queryFn: identityApi.templates, enabled: open })
  const create = useMutation({
    mutationFn: () => identityApi.create(chosen!.id, name.trim() || undefined, undefined, empty),
    onSuccess: async (provider) => {
      await queryClient.invalidateQueries({ queryKey: ['identity-providers'] })
      setOpen(false)
      navigate(`/identity/${provider.id}`)
    },
  })

  return (
    <Dialog.Root open={open} onOpenChange={(o) => { setOpen(o); if (!o) { setChosen(null); setName(''); setEmpty(false); create.reset() } }}>
      <Dialog.Trigger>
        <Button size="3"><PlusIcon /> {label}</Button>
      </Dialog.Trigger>
      <Dialog.Content maxWidth="760px">
        <Dialog.Title>New identity provider</Dialog.Title>
        <Dialog.Description size="2" color="gray" mb="4">
          Pick what to copy. The template decides the addresses, the issuer and how tokens look, so your app's own library works unchanged.
        </Dialog.Description>
        {templates.isPending ? <LoadingState /> : templates.isError ? <ErrorCallout>{templates.error.message}</ErrorCallout> : (
          <Grid columns={{ initial: '1', sm: '2' }} gap="3">
            {templates.data.map((t) => (
              <button key={t.id} type="button" className="template-tile" data-selected={chosen?.id === t.id || undefined}
                onClick={() => { setChosen(t); setName('') }}>
                <Flex direction="column" gap="2">
                  <Flex gap="2" align="center" wrap="wrap">
                    <Text weight="bold">{t.name}</Text>
                  </Flex>
                  <Text size="2" color="gray">{t.description}</Text>
                  <Flex gap="1">
                    {t.oidc && <Badge variant="soft" color="gray">OpenID Connect</Badge>}
                    {t.saml && <Badge variant="soft" color="gray">SAML</Badge>}
                  </Flex>
                </Flex>
              </button>
            ))}
          </Grid>
        )}
        {chosen && (
          <Flex direction="column" gap="4" mt="5">
            <label className="form-label">
              <Text size="2" weight="medium">Name</Text>
              <TextField.Root size="3" value={name} placeholder={chosen.name} onChange={(e) => setName(e.target.value)} />
            </label>
            <Text as="label" size="2">
              <Flex gap="2" align="center">
                <Switch checked={!empty} onCheckedChange={(on) => setEmpty(!on)} />
                Start with sample users, groups and apps
              </Flex>
            </Text>
          </Flex>
        )}
        {create.isError && <Box mt="4"><ErrorCallout>{create.error.message}</ErrorCallout></Box>}
        <Flex gap="3" justify="end" mt="5">
          <Dialog.Close><Button size="3" variant="soft" color="gray">Cancel</Button></Dialog.Close>
          <Button size="3" disabled={!chosen || create.isPending} loading={create.isPending} onClick={() => create.mutate()}>Create</Button>
        </Flex>
      </Dialog.Content>
    </Dialog.Root>
  )
}

function ImportProvidersDialog() {
  const queryClient = useQueryClient()
  const input = useRef<HTMLInputElement>(null)
  const [message, setMessage] = useState<string | null>(null)
  const importFile = useMutation({
    mutationFn: async (file: File) => identityApi.importProviders(await file.text()),
    onSuccess: async (created) => {
      setMessage(`Imported ${created.length} provider${created.length === 1 ? '' : 's'}.`)
      await queryClient.invalidateQueries({ queryKey: ['identity-providers'] })
    },
    onError: (e) => setMessage(e.message),
  })
  return (
    <>
      <input ref={input} type="file" accept=".json,application/json" hidden
        onChange={(e) => { const f = e.target.files?.[0]; if (f) importFile.mutate(f); e.target.value = '' }} />
      <Button size="3" variant="soft" color="gray" loading={importFile.isPending} onClick={() => input.current?.click()}>
        <UploadIcon /> Import
      </Button>
      <Dialog.Root open={message !== null} onOpenChange={(o) => { if (!o) setMessage(null) }}>
        <Dialog.Content maxWidth="420px">
          <Dialog.Title>Import</Dialog.Title>
          <Text size="2">{message}</Text>
          <Flex justify="end" mt="4"><Dialog.Close><Button size="3" variant="soft">OK</Button></Dialog.Close></Flex>
        </Dialog.Content>
      </Dialog.Root>
    </>
  )
}

/** Shown on an empty Identity page heading; also used to build links. */
export const identityBase = `${basePath}/identity`

export function SectionHeading({ children }: { children: string }) {
  return <Heading as="h2" size="4" mb="3">{children}</Heading>
}
