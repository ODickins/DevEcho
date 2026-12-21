import { Link as RouterLink } from 'react-router'
import { useQuery } from '@tanstack/react-query'
import { Badge, Box, Callout, Code, Flex, Link, Text } from '@radix-ui/themes'
import { identityApi } from '../identity/identityApi'

/** Under an Identity check step: pick the provider, then click its groups, roles, apps and scopes to require them. */
export function IdentityCheckHelper({ settings, onSetting }: {
  settings: Record<string, unknown>
  onSetting?: (key: string, value: unknown) => void
}) {
  const providers = useQuery({ queryKey: ['identity-providers'], queryFn: identityApi.providers })
  const slug = String(settings.provider ?? '').trim().toLowerCase()
  const chosen = providers.data?.find((p) => p.slug === slug)
  const detail = useQuery({ queryKey: ['identity-provider', chosen?.id], queryFn: () => identityApi.provider(chosen!.id), enabled: !!chosen })

  if (providers.data?.length === 0) {
    return (
      <Callout.Root color="gray" size="1">
        <Callout.Text>
          No identity providers yet. Add one on the <Link asChild><RouterLink to="/identity">Identity</RouterLink></Link> page first.
        </Callout.Text>
      </Callout.Root>
    )
  }

  const add = (key: string, value: string) => {
    const current = String(settings[key] ?? '').split(',').map((v) => v.trim()).filter(Boolean)
    if (!current.includes(value)) onSetting?.(key, [...current, value].join(', '))
  }

  const config = detail.data?.config
  const roles = [...new Set(config?.users.flatMap((u) => u.roles) ?? [])]
  const scopes = [...new Set(config?.apps.flatMap((a) => a.scopes) ?? [])]
  // An API's audience is its identifier URI (v1 tokens) or client ID (v2); offer the one its tokens carry.
  const audiences = config?.apps.filter((a) => !a.samlEntityId).map((a) => ({ label: a.name, value: a.identifierUri && a.accessTokenVersion === 1 ? a.identifierUri : a.clientId })) ?? []

  const chips = (label: string, values: (string | { label: string; value: string })[], onPick: (v: string) => void, selected: (v: string) => boolean) =>
    values.length > 0 && (
      <Flex gap="2" align="center" wrap="wrap">
        <Text size="1" color="gray" style={{ minWidth: 72 }}>{label}</Text>
        {values.map((item) => {
          const { label: text, value } = typeof item === 'string' ? { label: item, value: item } : item
          return (
            <Badge key={value} asChild size="2" variant={selected(value) ? 'solid' : 'soft'} color={selected(value) ? 'indigo' : 'gray'}>
              <button type="button" className="chip-button" title={value} onClick={() => onPick(value)}>{text}</button>
            </Badge>
          )
        })}
      </Flex>
    )

  const inList = (key: string) => (v: string) => String(settings[key] ?? '').split(',').map((x) => x.trim()).includes(v)

  return (
    <Box>
      <Flex direction="column" gap="2">
        {chips('Provider', providers.data?.map((p) => ({ label: `${p.name} (${p.slug})`, value: p.slug })) ?? [], (v) => onSetting?.('provider', v), (v) => v === slug)}
        {chosen && (
          <>
            {chips('Groups', config?.groups.map((g) => g.name) ?? [], (v) => add('groups', v), inList('groups'))}
            {chips('Roles', roles, (v) => add('roles', v), inList('roles'))}
            {chips('Scopes', scopes, (v) => add('scopes', v), inList('scopes'))}
            {chips('Audience', audiences, (v) => onSetting?.('audience', v), (v) => String(settings.audience ?? '') === v)}
            <Text size="1" color="gray">
              Click to require. Get a token to test with from <Link asChild><RouterLink to={`/identity/${chosen.id}`}>{chosen.name}</RouterLink></Link> (Try sign-in),
              then send it as <Code size="1" variant="ghost">Authorization: Bearer …</Code>. Later steps can read <Code size="1" variant="ghost">vars.identity</Code>.
            </Text>
          </>
        )}
        {slug && providers.data && !chosen && (
          <Text size="1" color="red">There's no provider called {slug} yet. Requests will get 401 until it exists.</Text>
        )}
      </Flex>
    </Box>
  )
}
