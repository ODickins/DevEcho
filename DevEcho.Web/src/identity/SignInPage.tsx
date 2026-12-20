import { useEffect, useState } from 'react'
import { useParams } from 'react-router'
import { useMutation, useQuery } from '@tanstack/react-query'
import { Badge, Box, Button, Callout, Card, Code, Flex, Heading, Select, Spinner, Switch, Tabs, Text } from '@radix-ui/themes'
import { ExclamationTriangleIcon, InfoCircledIcon, LockOpen1Icon } from '@radix-ui/react-icons'
import { Logo } from '../components/Page'
import { identityApi, type SignInRequest, type SignInUser } from './identityApi'
import { ClaimsView, Initials, SamlAttributesView } from './parts'
import './identity.css'

/**
 * The page an app's sign-in lands on: pick who to be, see what the app will get back, and sign in. No passwords.
 * Shown on its own, without the admin top bar, because it stands in for the provider's own sign-in page.
 */
export function SignInPage() {
  const { requestId = '' } = useParams()
  const request = useQuery({ queryKey: ['sign-in', requestId], queryFn: () => identityApi.signIn(requestId), retry: false })

  return (
    <Flex className="signin-shell" direction="column" align="center">
      <Flex className="signin-brand" align="center" gap="2">
        <Logo size={24} />
        <Text size="2" weight="medium">DevEcho</Text>
        <Text size="2" color="gray">· mock sign-in, no passwords</Text>
      </Flex>
      {request.isPending ? (
        <Flex align="center" gap="3" py="9"><Spinner size="3" /><Text color="gray">Loading the sign-in…</Text></Flex>
      ) : request.isError ? (
        <Card size="4" className="signin-card signin-narrow">
          <Flex direction="column" gap="3">
            <Heading size="5">We can't continue this sign-in</Heading>
            <Text color="gray">{request.error.message}</Text>
            <Text size="2" color="gray">Sign-ins wait for 30 minutes and work once. Start again from your app.</Text>
          </Flex>
        </Card>
      ) : (
        <Picker request={request.data} />
      )}
    </Flex>
  )
}

function Picker({ request }: { request: SignInRequest }) {
  const [userId, setUserId] = useState(request.selectedUserId ?? request.users[0]?.id ?? '')
  const [remember, setRemember] = useState(true)
  const user = request.users.find((u) => u.id === userId)
  const preview = useQuery({
    queryKey: ['sign-in-preview', request.id, userId],
    queryFn: () => identityApi.preview(request.id, userId),
    enabled: !!userId,
  })

  const go = (url: string) => window.location.assign(url)
  const signIn = useMutation({ mutationFn: () => identityApi.choose(request.id, userId, remember), onSuccess: (r) => go(r.url) })
  const cancel = useMutation({ mutationFn: () => identityApi.cancel(request.id), onSuccess: (r) => go(r.url) })
  const busy = signIn.isPending || cancel.isPending || signIn.isSuccess || cancel.isSuccess

  // Enter signs in, as on a real sign-in page.
  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Enter' && !busy && userId && (e.target as HTMLElement | null)?.tagName !== 'BUTTON') signIn.mutate()
    }
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [busy, userId, signIn])

  const appLabel = request.appName ?? request.clientId
  const saml = request.protocol === 'saml'

  return (
    <Box className="signin-grid">
      <Card size="4" className="signin-card">
        <Flex direction="column" gap="5">
          <Flex direction="column" gap="2">
            <Flex gap="2" align="center" wrap="wrap">
              <Badge color="indigo" variant="soft">{request.templateName}</Badge>
              <Badge color="gray" variant="soft">{saml ? 'SAML 2.0' : 'OpenID Connect'}</Badge>
              {request.isTest && <Badge color="amber" variant="soft">Test sign-in</Badge>}
            </Flex>
            <Heading as="h1" size="6">Sign in to {appLabel}</Heading>
            <Text size="2" color="gray">
              {request.providerName} · pick who you want to be. Nobody needs a password here.
            </Text>
          </Flex>

          {request.users.length === 0 ? (
            <Callout.Root color="amber">
              <Callout.Icon><ExclamationTriangleIcon /></Callout.Icon>
              <Callout.Text>This provider has no users yet. Add some on the Identity page, then reload.</Callout.Text>
            </Callout.Root>
          ) : (
            <label className="form-label">
              <Text size="2" weight="medium">Sign in as</Text>
              <Select.Root size="3" value={userId} onValueChange={setUserId}>
                <Select.Trigger className="signin-user-trigger" />
                <Select.Content position="popper">
                  {request.users.map((u) => (
                    <Select.Item key={u.id} value={u.id}>
                      {u.displayName} <Text color="gray">· {u.username}</Text>{u.disabled ? ' (disabled)' : ''}
                    </Select.Item>
                  ))}
                </Select.Content>
              </Select.Root>
            </label>
          )}

          {user && <UserSummary user={user} />}

          {!request.knownApp && (
            <Callout.Root color="gray" size="1">
              <Callout.Icon><InfoCircledIcon /></Callout.Icon>
              <Callout.Text>
                We don't know the app <Code size="1">{request.clientId}</Code>, but unknown apps are allowed. Add it under Apps to give it a name and settings.
              </Callout.Text>
            </Callout.Root>
          )}

          <Flex direction="column" gap="1">
            <Text size="1" color="gray">We'll send you back to</Text>
            <Code size="1" variant="ghost" style={{ wordBreak: 'break-all' }}>{request.returnTo}</Code>
          </Flex>

          {request.rememberLastUser && (
            <Text as="label" size="2">
              <Flex gap="2" align="center">
                <Switch checked={remember} onCheckedChange={setRemember} />
                Remember who I picked (pre-selects them, and lets silent sign-in work)
              </Flex>
            </Text>
          )}

          {(signIn.isError || cancel.isError) && (
            <Callout.Root color="red"><Callout.Text>{(signIn.error ?? cancel.error)?.message}</Callout.Text></Callout.Root>
          )}

          <Flex gap="3" justify="end" wrap="wrap">
            <Button size="3" variant="soft" color="gray" disabled={busy} onClick={() => cancel.mutate()}>Cancel</Button>
            <Button size="3" disabled={busy || !userId} onClick={() => signIn.mutate()}>
              {signIn.isPending || signIn.isSuccess ? <Spinner /> : <LockOpen1Icon />} Sign in
            </Button>
          </Flex>
        </Flex>
      </Card>

      <Card size="3" className="signin-card signin-preview">
        <Flex direction="column" gap="3">
          <Heading as="h2" size="4">What {appLabel} gets back</Heading>
          {preview.data?.problem && (
            <Callout.Root color="amber" size="1">
              <Callout.Icon><ExclamationTriangleIcon /></Callout.Icon>
              <Callout.Text>{preview.data.problem}</Callout.Text>
            </Callout.Root>
          )}
          {preview.isPending ? <Flex py="6" justify="center"><Spinner /></Flex>
            : preview.isError ? <Text color="red" size="2">{preview.error.message}</Text>
            : saml ? (
              preview.data.saml && (
                <Flex direction="column" gap="3">
                  <Text size="2" color="gray">A signed SAML assertion for <Code size="1">{preview.data.saml.audience}</Code>.</Text>
                  <SamlAttributesView nameId={preview.data.saml.nameId} nameIdFormat={preview.data.saml.nameIdFormat} attributes={preview.data.saml.attributes} />
                </Flex>
              )
            ) : (
              <Tabs.Root defaultValue={preview.data.idToken ? 'id' : 'access'}>
                <Tabs.List size="2">
                  {preview.data.idToken && <Tabs.Trigger value="id">ID token</Tabs.Trigger>}
                  {preview.data.accessToken && <Tabs.Trigger value="access">Access token</Tabs.Trigger>}
                  {preview.data.userInfo && <Tabs.Trigger value="userinfo">UserInfo</Tabs.Trigger>}
                </Tabs.List>
                <Box pt="3">
                  <Tabs.Content value="id"><ClaimsView claims={preview.data.idToken} /></Tabs.Content>
                  <Tabs.Content value="access"><ClaimsView claims={preview.data.accessToken} /></Tabs.Content>
                  <Tabs.Content value="userinfo"><ClaimsView claims={preview.data.userInfo} /></Tabs.Content>
                </Box>
              </Tabs.Root>
            )}
          {!saml && request.scopes.length > 0 && (
            <Flex gap="2" wrap="wrap" align="center">
              <Text size="1" color="gray">Scopes asked for</Text>
              {request.scopes.map((s) => <Badge key={s} variant="outline" color="gray">{s}</Badge>)}
            </Flex>
          )}
          <Text size="1" color="gray">Ids such as aio, uti and sid change on every sign-in.</Text>
        </Flex>
      </Card>
    </Box>
  )
}

function UserSummary({ user }: { user: SignInUser }) {
  return (
    <Card variant="surface" size="2">
      <Flex gap="3" align="start">
        <Initials name={user.displayName} />
        <Flex direction="column" gap="2" style={{ minWidth: 0, flex: 1 }}>
          <Flex direction="column">
            <Flex gap="2" align="center" wrap="wrap">
              <Text weight="medium">{user.displayName}</Text>
              {user.disabled && <Badge color="red" variant="soft">Disabled</Badge>}
            </Flex>
            <Text size="2" color="gray" truncate>{user.username}</Text>
            {user.jobTitle && <Text size="1" color="gray">{user.jobTitle}</Text>}
          </Flex>
          <MembershipRow label="Groups" values={user.groups} color="gray" />
          <MembershipRow label="Roles" values={user.roles} color="indigo" />
        </Flex>
      </Flex>
    </Card>
  )
}

function MembershipRow({ label, values, color }: { label: string; values: string[]; color: 'gray' | 'indigo' }) {
  return (
    <Flex gap="2" align="center" wrap="wrap">
      <Text size="1" color="gray" style={{ width: 52 }}>{label}</Text>
      {values.length === 0 ? <Text size="1" color="gray">None</Text> : values.map((v) => <Badge key={v} color={color} variant="soft">{v}</Badge>)}
    </Flex>
  )
}
