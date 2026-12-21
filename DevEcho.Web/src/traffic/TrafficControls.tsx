import { useEffect, useState } from 'react'
import { Link } from 'react-router'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import {
  Badge, Box, Button, Callout, Code, DataList, Dialog, Flex, IconButton, Popover, SegmentedControl, Text, TextArea, TextField, Tooltip,
} from '@radix-ui/themes'
import {
  CopyIcon, DownloadIcon, ExclamationTriangleIcon, GlobeIcon, LockClosedIcon, LockOpen1Icon, MixerHorizontalIcon, StopIcon,
} from '@radix-ui/react-icons'
import { ErrorCallout } from '../components/Page'
import { proxyAddress, trafficApi, trafficUrls, type TrafficInfo } from './trafficApi'

function useSetInfo() {
  const queryClient = useQueryClient()
  return (info: TrafficInfo) => queryClient.setQueryData(['traffic-info'], info)
}

/** Seconds left until decryption turns itself off, ticking every second, on the server's clock. */
export function useRemaining(info: TrafficInfo | undefined): number {
  const [now, setNow] = useState(() => Date.now())
  useEffect(() => {
    if (!info?.decrypting) return
    const timer = window.setInterval(() => setNow(Date.now()), 1000)
    return () => window.clearInterval(timer)
  }, [info?.decrypting])
  const [offset, setOffset] = useState(0)
  useEffect(() => {
    if (info) setOffset(new Date(info.serverTime).getTime() - Date.now())
  }, [info])
  if (!info?.decrypting || !info.decryptUntil) return 0
  return Math.max(0, Math.round((new Date(info.decryptUntil).getTime() - (now + offset)) / 1000))
}

export function formatCountdown(seconds: number): string {
  const h = Math.floor(seconds / 3600)
  const m = Math.floor((seconds % 3600) / 60)
  const s = seconds % 60
  const mm = String(m).padStart(h ? 2 : 1, '0')
  return `${h ? `${h}:` : ''}${mm}:${String(s).padStart(2, '0')}`
}

export function ListenerBadge({ info }: { info: TrafficInfo | undefined }) {
  if (!info) return null
  if (!info.enabled) return <Badge color="gray" variant="soft" radius="full">Proxy off</Badge>
  if (info.error) return <Badge color="red" variant="soft" radius="full">Not listening</Badge>
  return info.listening
    ? <Badge color="green" variant="soft" radius="full">Listening on {info.port}</Badge>
    : <Badge color="amber" variant="soft" radius="full">Starting</Badge>
}

const PRESETS = ['5', '15', '30', '60']

/**
 * Decryption is off unless someone turns it on here, for a set number of minutes. While on, a countdown and a Stop
 * button stay in view.
 */
export function DecryptControl({ info }: { info: TrafficInfo | undefined }) {
  const setInfo = useSetInfo()
  const remaining = useRemaining(info)
  const [open, setOpen] = useState(false)
  const [minutes, setMinutes] = useState<string>('')
  const start = useMutation({
    mutationFn: (m: number) => trafficApi.decrypt(m),
    onSuccess: (next) => {
      setInfo(next)
      setOpen(false)
    },
  })
  const stop = useMutation({ mutationFn: trafficApi.stopDecrypting, onSuccess: setInfo })

  // When the countdown reaches zero, ask the server so the page shows pass-through again.
  const queryClient = useQueryClient()
  useEffect(() => {
    if (info?.decrypting && remaining === 0) queryClient.invalidateQueries({ queryKey: ['traffic-info'] })
  }, [info?.decrypting, remaining, queryClient])

  if (!info) return null
  const value = minutes || String(info.defaultDecryptMinutes)
  const chosen = Number(value)
  const valid = Number.isInteger(chosen) && chosen >= 1 && chosen <= info.maxDecryptMinutes

  if (info.decrypting) {
    return (
      <Flex align="center" gap="2" className="decrypt-on">
        <LockOpen1Icon />
        <Text size="2" weight="medium">Decrypting</Text>
        <Text size="2" className="decrypt-countdown" aria-live="polite">{formatCountdown(remaining)}</Text>
        <Button size="1" color="amber" variant="solid" onClick={() => stop.mutate()} loading={stop.isPending}>
          <StopIcon /> Stop
        </Button>
      </Flex>
    )
  }

  return (
    <Popover.Root open={open} onOpenChange={setOpen}>
      <Popover.Trigger>
        <Button variant="soft" color="amber" disabled={!info.ca}>
          <LockClosedIcon /> Decrypt HTTPS
        </Button>
      </Popover.Trigger>
      <Popover.Content width="380px" maxWidth="calc(100vw - 32px)">
        <Flex direction="column" gap="3">
          <Text size="2" weight="medium">Decrypt HTTPS for a while</Text>
          <Text size="2" color="gray">
            Until then we pass HTTPS through untouched. While this is on, we read every request and response on new
            connections, using certificates from our CA. It turns itself off when the time is up.
          </Text>
          <SegmentedControl.Root value={PRESETS.includes(value) ? value : ''} onValueChange={setMinutes}>
            {PRESETS.map((p) => <SegmentedControl.Item key={p} value={p}>{p} min</SegmentedControl.Item>)}
          </SegmentedControl.Root>
          <Flex align="center" gap="2">
            <Text as="label" size="2" htmlFor="decrypt-minutes">Or minutes</Text>
            <TextField.Root id="decrypt-minutes" type="number" min={1} max={info.maxDecryptMinutes} value={value}
              onChange={(e) => setMinutes(e.target.value)} style={{ width: 96 }} />
            <Text size="1" color="gray">1 to {info.maxDecryptMinutes}</Text>
          </Flex>
          {start.error && <ErrorCallout>{start.error.message}</ErrorCallout>}
          <Flex justify="end" gap="3">
            <Popover.Close><Button variant="soft" color="gray">Cancel</Button></Popover.Close>
            <Button color="amber" disabled={!valid} loading={start.isPending} onClick={() => start.mutate(chosen)}>
              <LockOpen1Icon /> Start decrypting
            </Button>
          </Flex>
        </Flex>
      </Popover.Content>
    </Popover.Root>
  )
}

function CopyButton({ text, label }: { text: string; label: string }) {
  return (
    <Tooltip content="Copy">
      <IconButton size="1" variant="ghost" color="gray" aria-label={label} onClick={() => navigator.clipboard.writeText(text)}>
        <CopyIcon />
      </IconButton>
    </Tooltip>
  )
}

/** The settings an app needs: where the proxy is, how to set it, and the CA to trust for decryption. */
export function ConnectionSettings({ info }: { info: TrafficInfo }) {
  const address = proxyAddress(info)
  const env = `$env:HTTP_PROXY = '${address}'\n$env:HTTPS_PROXY = '${address}'`
  return (
    <DataList.Root size="2">
      <DataList.Item>
        <DataList.Label minWidth="96px">Proxy</DataList.Label>
        <DataList.Value>
          <Flex align="center" gap="2" wrap="wrap">
            <Code size="3" variant="ghost" weight="bold">{address}</Code>
            <CopyButton text={address} label="Copy the proxy address" />
          </Flex>
        </DataList.Value>
      </DataList.Item>
      <DataList.Item>
        <DataList.Label minWidth="96px">Host</DataList.Label>
        <DataList.Value>
          {info.publicHost
            ? <Code variant="ghost">{info.publicHost}</Code>
            : <Text size="2"><Code variant="ghost">localhost</Code>, or <Code variant="ghost">devecho</Code> from another container in the same Compose project</Text>}
        </DataList.Value>
      </DataList.Item>
      <DataList.Item>
        <DataList.Label minWidth="96px">Port</DataList.Label>
        <DataList.Value>
          <Text size="2">
            <Code variant="ghost">{info.publicPort}</Code>
            {info.publicPort !== info.port && <Text color="gray"> (we listen on {info.port} inside the container)</Text>}
          </Text>
        </DataList.Value>
      </DataList.Item>
      <DataList.Item>
        <DataList.Label minWidth="96px">PowerShell</DataList.Label>
        <DataList.Value>
          <Flex gap="2" align="start" style={{ minWidth: 0 }}>
            <pre className="traffic-snippet">{env}</pre>
            <CopyButton text={env} label="Copy the PowerShell lines" />
          </Flex>
        </DataList.Value>
      </DataList.Item>
      <DataList.Item>
        <DataList.Label minWidth="96px">HTTPS</DataList.Label>
        <DataList.Value>
          <Flex direction="column" gap="2" align="start">
            <Text size="2">
              Passed through untouched unless decryption is on. To decrypt, your app must trust our development CA
              {info.ca ? <> (expires {new Date(info.ca.notAfter).toLocaleDateString()})</> : null}.
            </Text>
            {info.ca && (
              <Flex gap="2" wrap="wrap">
                <Button size="1" variant="soft" asChild>
                  <a href={trafficUrls.ca()} download="devecho-ca.crt"><DownloadIcon /> Download CA certificate</a>
                </Button>
                <Button size="1" variant="ghost" color="gray" asChild>
                  <Link to="/guides/http-proxy">Code examples and how to trust it</Link>
                </Button>
                <RegenerateCaButton />
              </Flex>
            )}
          </Flex>
        </DataList.Value>
      </DataList.Item>
    </DataList.Root>
  )
}

/** Makes a new CA after asking, for when the old key may have been copied. */
function RegenerateCaButton() {
  const queryClient = useQueryClient()
  const [open, setOpen] = useState(false)
  const regenerate = useMutation({
    mutationFn: trafficApi.regenerateCa,
    onSuccess: () => queryClient.invalidateQueries({ queryKey: ['traffic-info'] }),
  })
  return (
    <Dialog.Root open={open} onOpenChange={(next) => { setOpen(next); if (!next) regenerate.reset() }}>
      <Dialog.Trigger>
        <Button size="1" variant="ghost" color="red">Make a new CA</Button>
      </Dialog.Trigger>
      <Dialog.Content maxWidth="460px">
        <Dialog.Title>Make a new development CA?</Dialog.Title>
        <Dialog.Description size="2" mb="3">
          Do this if the old CA's key may have been copied. Every machine that trusts the old CA must download and
          trust the new one, and DevEcho needs a restart before SMTP STARTTLS uses it.
        </Dialog.Description>
        {regenerate.error && <ErrorCallout mb="3">{regenerate.error.message}</ErrorCallout>}
        {regenerate.data && (
          <Callout.Root color="green" size="1" mb="3"><Callout.Text>{regenerate.data.message}</Callout.Text></Callout.Root>
        )}
        <Flex gap="3" justify="end" mt="3">
          <Dialog.Close><Button variant="soft" color="gray">{regenerate.data ? 'Close' : 'Cancel'}</Button></Dialog.Close>
          {!regenerate.data && (
            <Button color="red" loading={regenerate.isPending} onClick={() => regenerate.mutate()}>Make a new CA</Button>
          )}
        </Flex>
      </Dialog.Content>
    </Dialog.Root>
  )
}

export function ConnectionPopover({ info }: { info: TrafficInfo | undefined }) {
  if (!info) return null
  return (
    <Popover.Root>
      <Popover.Trigger>
        <Button variant="soft" color="gray"><GlobeIcon /> Connection settings</Button>
      </Popover.Trigger>
      <Popover.Content width="520px" maxWidth="calc(100vw - 32px)">
        <Text as="p" size="2" weight="medium" mb="3">Send your app's outgoing calls through us</Text>
        <ConnectionSettings info={info} />
        {info.caError && (
          <Callout.Root color="amber" size="1" mt="3">
            <Callout.Icon><ExclamationTriangleIcon /></Callout.Icon>
            <Callout.Text>{info.caError}</Callout.Text>
          </Callout.Root>
        )}
      </Popover.Content>
    </Popover.Root>
  )
}

const toLines = (hosts: string[]) => hosts.join('\n')
const fromLines = (text: string) => text.split(/[\n,]/).map((h) => h.trim()).filter(Boolean)

/** Which hosts we record. Everything else is passed through untouched. */
export function HostsDialog({ info }: { info: TrafficInfo | undefined }) {
  const setInfo = useSetInfo()
  const [open, setOpen] = useState(false)
  const [include, setInclude] = useState('')
  const [exclude, setExclude] = useState('')
  const save = useMutation({
    mutationFn: () => trafficApi.saveHosts(fromLines(include), fromLines(exclude)),
    onSuccess: (next) => {
      setInfo(next)
      setOpen(false)
    },
  })

  if (!info) return null
  const count = info.includeHosts.length + info.excludeHosts.length
  return (
    <Dialog.Root open={open} onOpenChange={(next) => {
      setOpen(next)
      if (next) {
        setInclude(toLines(info.includeHosts))
        setExclude(toLines(info.excludeHosts))
        save.reset()
      }
    }}>
      <Dialog.Trigger>
        <Button variant="soft" color="gray">
          <MixerHorizontalIcon /> Hosts{count > 0 && <Badge size="1" variant="solid" radius="full">{count}</Badge>}
        </Button>
      </Dialog.Trigger>
      <Dialog.Content maxWidth="560px">
        <Dialog.Title>Which hosts we record</Dialog.Title>
        <Dialog.Description size="2" color="gray" mb="4">
          One host per line. Use <Code>*.example.com</Code> for a domain and all its subdomains. Hosts we don't record are
          passed through untouched and never decrypted.
        </Dialog.Description>
        <Flex direction="column" gap="4">
          <Box>
            <Text as="label" size="2" weight="medium" htmlFor="hosts-include">Only record these</Text>
            <Text as="p" size="1" color="gray" mb="2">Leave empty to record every host.</Text>
            <TextArea id="hosts-include" rows={4} value={include} placeholder="api.example.com" onChange={(e) => setInclude(e.target.value)} />
          </Box>
          <Box>
            <Text as="label" size="2" weight="medium" htmlFor="hosts-exclude">Never record these</Text>
            <Text as="p" size="1" color="gray" mb="2">Wins over the list above. Good for noisy telemetry or pinned services.</Text>
            <TextArea id="hosts-exclude" rows={4} value={exclude} placeholder="*.example.com" onChange={(e) => setExclude(e.target.value)} />
          </Box>
          {save.error && <ErrorCallout>{save.error.message}</ErrorCallout>}
        </Flex>
        <Flex gap="3" mt="5" justify="end">
          <Dialog.Close><Button variant="soft" color="gray">Cancel</Button></Dialog.Close>
          <Button onClick={() => save.mutate()} loading={save.isPending}>Save hosts</Button>
        </Flex>
      </Dialog.Content>
    </Dialog.Root>
  )
}
