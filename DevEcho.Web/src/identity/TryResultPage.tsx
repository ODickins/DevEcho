import { useEffect, useState } from 'react'
import { Link, useSearchParams } from 'react-router'
import { useQuery } from '@tanstack/react-query'
import { Badge, Box, Button, Callout, Card, Code, Flex, Heading, Tabs, Text } from '@radix-ui/themes'
import { CheckCircledIcon, CrossCircledIcon, ReloadIcon } from '@radix-ui/react-icons'
import { ErrorCallout, LoadingState, PageBody, PageHeader } from '../components/Page'
import { decodeJwt, identityApi, type Claims, type Provider } from './identityApi'
import { readTryState } from './ProviderPage'
import { ClaimsView, CopyButton, SamlAttributesView } from './parts'

// A code works once; React's development double-render must not redeem it twice.
const inflight = new Map<string, Promise<TokenResult>>()

interface TokenResult {
  raw: Record<string, unknown>
  idToken: Claims | null
  accessToken: Claims | null
  userInfo: Claims | null
}

/** Where "Try sign-in" lands: we swap the code for tokens (or read the SAML response) and show what an app would get. */
export function TryResultPage({ providerId }: { providerId: string }) {
  const [params] = useSearchParams()
  const provider = useQuery({ queryKey: ['identity-provider', providerId], queryFn: () => identityApi.provider(providerId) })
  const samlId = params.get('saml')

  return (
    <PageBody>
      <PageHeader
        crumbs={[{ label: 'Identity', to: '/identity' }, { label: provider.data?.name ?? 'Provider', to: `/identity/${providerId}` }, { label: 'Try sign-in' }]}
        title="Sign-in result"
        description="This is what your app receives after the sign-in page. Tokens are decoded here for reading; your app should check their signatures."
      />
      {provider.isPending ? <LoadingState />
        : provider.isError ? <ErrorCallout>{provider.error.message}</ErrorCallout>
        : samlId ? <SamlResult resultId={samlId} />
        : <OidcResult provider={provider.data} params={params} />}
    </PageBody>
  )
}

function OidcResult({ provider, params }: { provider: Provider; params: URLSearchParams }) {
  const error = params.get('error')
  const code = params.get('code')
  const [result, setResult] = useState<TokenResult | null>(null)
  const [problem, setProblem] = useState<string | null>(null)

  useEffect(() => {
    if (!code) return
    const saved = readTryState()
    if (!saved || saved.providerId !== provider.id) {
      setProblem('We lost track of this test sign-in (it was started in another tab, or the page was reloaded). Start it again.')
      return
    }
    if (saved.state !== params.get('state')) {
      setProblem('The state that came back is not the one we sent.')
      return
    }

    let cancelled = false
    const app = provider.config.apps.find((a) => a.clientId === saved.clientId)
    const form = new URLSearchParams({
      grant_type: 'authorization_code', code, redirect_uri: saved.redirectUri, client_id: saved.clientId, code_verifier: saved.verifier,
    })
    if (app?.clientSecret) form.set('client_secret', app.clientSecret)
    const run = inflight.get(code) ?? (async () => {
      const response = await fetch(provider.endpoints.token!, { method: 'POST', body: form })
      const body = await response.json() as Record<string, unknown>
      if (!response.ok) throw new Error(String(body.error_description ?? body.error ?? response.statusText))
      let userInfo: Claims | null = null
      if (provider.endpoints.userInfo && typeof body.access_token === 'string') {
        const info = await fetch(provider.endpoints.userInfo, { headers: { Authorization: `Bearer ${body.access_token}` } })
        userInfo = info.ok ? await info.json() as Claims : { error: `${info.status} ${info.statusText}` }
      }
      return {
        raw: body,
        idToken: typeof body.id_token === 'string' ? decodeJwt(body.id_token)?.payload ?? null : null,
        accessToken: typeof body.access_token === 'string' ? decodeJwt(body.access_token)?.payload ?? null : null,
        userInfo,
      }
    })()
    inflight.set(code, run)
    run.then((r) => { if (!cancelled) { sessionStorage.removeItem('devecho-identity-try'); setResult(r) } },
      (e: Error) => { if (!cancelled) setProblem(e.message) })
    return () => { cancelled = true }
  }, [code, params, provider])

  if (error) {
    return (
      <Card size="3">
        <Flex direction="column" gap="3">
          <Flex gap="2" align="center"><CrossCircledIcon color="var(--red-10)" /><Heading size="4">The app got an error</Heading></Flex>
          <Code size="2">{error}</Code>
          <Text size="2" color="gray">{params.get('error_description')}</Text>
          <TryAgain providerId={provider.id} />
        </Flex>
      </Card>
    )
  }

  if (!code) return <ErrorCallout>There's no code in this address. Start a sign-in with Try sign-in.</ErrorCallout>
  if (problem) return <Flex direction="column" gap="4"><ErrorCallout>{problem}</ErrorCallout><TryAgain providerId={provider.id} /></Flex>
  if (!result) return <LoadingState label="Swapping the code for tokens…" />

  return (
    <Flex direction="column" gap="4">
      <Callout.Root color="green">
        <Callout.Icon><CheckCircledIcon /></Callout.Icon>
        <Callout.Text>
          Signed in. The code was exchanged at the token endpoint with PKCE, as an app would.
          {result.idToken?.name ? <> Hello, <strong>{String(result.idToken.name)}</strong>.</> : null}
        </Callout.Text>
      </Callout.Root>
      <Card size="3">
        <Tabs.Root defaultValue={result.idToken ? 'id' : 'access'}>
          <Tabs.List>
            {result.idToken && <Tabs.Trigger value="id">ID token</Tabs.Trigger>}
            {result.accessToken && <Tabs.Trigger value="access">Access token</Tabs.Trigger>}
            {result.userInfo && <Tabs.Trigger value="userinfo">UserInfo</Tabs.Trigger>}
            <Tabs.Trigger value="raw">Token response</Tabs.Trigger>
          </Tabs.List>
          <Box pt="4">
            <Tabs.Content value="id">
              <ClaimsView claims={result.idToken} />
              {typeof result.raw.id_token === 'string' && <RawToken token={result.raw.id_token} />}
            </Tabs.Content>
            <Tabs.Content value="access">
              <ClaimsView claims={result.accessToken} />
              {typeof result.raw.access_token === 'string' && <RawToken token={result.raw.access_token} />}
            </Tabs.Content>
            <Tabs.Content value="userinfo"><ClaimsView claims={result.userInfo} /></Tabs.Content>
            <Tabs.Content value="raw"><pre className="code-block">{JSON.stringify(result.raw, null, 2)}</pre></Tabs.Content>
          </Box>
        </Tabs.Root>
      </Card>
      <TryAgain providerId={provider.id} />
    </Flex>
  )
}

function RawToken({ token }: { token: string }) {
  return (
    <Flex direction="column" gap="2" mt="4">
      <Flex justify="between" align="center">
        <Text size="2" weight="medium" color="gray">Encoded</Text>
        <CopyButton value={token} label="Copy token" />
      </Flex>
      <Code size="1" variant="soft" style={{ wordBreak: 'break-all', padding: 12 }}>{token}</Code>
    </Flex>
  )
}

function SamlResult({ resultId }: { resultId: string }) {
  const result = useQuery({ queryKey: ['saml-try', resultId], queryFn: () => identityApi.samlResult(resultId) })
  if (result.isPending) return <LoadingState />
  if (result.isError) return <ErrorCallout>{result.error.message}</ErrorCallout>
  const r = result.data
  const success = r.status?.endsWith(':Success')
  return (
    <Flex direction="column" gap="4">
      <Callout.Root color={success ? 'green' : 'red'}>
        <Callout.Icon>{success ? <CheckCircledIcon /> : <CrossCircledIcon />}</Callout.Icon>
        <Callout.Text>
          {success ? 'Signed in with SAML.' : `The SAML response says ${r.status}.`}{' '}
          {r.signatures > 0 && (
            <Badge color={r.signaturesValid ? 'green' : 'red'} variant="soft">
              {r.signatures} signature{r.signatures === 1 ? '' : 's'} {r.signaturesValid ? 'check out' : 'do not check out'}
            </Badge>
          )}
        </Callout.Text>
      </Callout.Root>
      <Card size="3">
        <Tabs.Root defaultValue="attributes">
          <Tabs.List>
            <Tabs.Trigger value="attributes">Assertion</Tabs.Trigger>
            <Tabs.Trigger value="xml">XML</Tabs.Trigger>
          </Tabs.List>
          <Box pt="4">
            <Tabs.Content value="attributes"><SamlAttributesView nameId={r.nameId} attributes={r.attributes} /></Tabs.Content>
            <Tabs.Content value="xml"><pre className="code-block">{r.xml}</pre></Tabs.Content>
          </Box>
        </Tabs.Root>
      </Card>
    </Flex>
  )
}

function TryAgain({ providerId }: { providerId: string }) {
  return (
    <Box>
      <Button size="3" variant="soft" asChild>
        <Link to={`/identity/${providerId}`}><ReloadIcon /> Back to the provider</Link>
      </Button>
    </Box>
  )
}
