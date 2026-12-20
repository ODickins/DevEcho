import { DropdownMenu, SegmentedControl, Tooltip } from '@radix-ui/themes'
import { DesktopIcon, MoonIcon, SunIcon } from '@radix-ui/react-icons'
import { useThemePreference, type ThemePreference } from '../theme'

const OPTIONS: { value: ThemePreference; label: string; icon: React.ReactNode }[] = [
  { value: 'light', label: 'Light', icon: <SunIcon /> },
  { value: 'dark', label: 'Dark', icon: <MoonIcon /> },
  { value: 'system', label: 'System', icon: <DesktopIcon /> },
]

/** Light / Dark / System, for the top bar. We remember the choice in this browser. */
export function ThemeSwitch() {
  const { preference, setPreference } = useThemePreference()
  return (
    <SegmentedControl.Root size="1" value={preference} onValueChange={(v) => setPreference(v as ThemePreference)}
      aria-label="Colour theme" className="theme-switch">
      {OPTIONS.map((o) => (
        <SegmentedControl.Item key={o.value} value={o.value} aria-label={`${o.label} theme`}>
          <Tooltip content={o.value === 'system' ? 'Match my system' : `${o.label} theme`}>
            <span className="theme-switch-icon">{o.icon}</span>
          </Tooltip>
        </SegmentedControl.Item>
      ))}
    </SegmentedControl.Root>
  )
}

/** The same choice inside the phone menu. */
export function ThemeMenuItems() {
  const { preference, setPreference } = useThemePreference()
  return (
    <>
      <DropdownMenu.Label>Theme</DropdownMenu.Label>
      <DropdownMenu.RadioGroup value={preference} onValueChange={(v) => setPreference(v as ThemePreference)}>
        {OPTIONS.map((o) => (
          <DropdownMenu.RadioItem key={o.value} value={o.value}>
            {o.icon} {o.value === 'system' ? 'Match my system' : o.label}
          </DropdownMenu.RadioItem>
        ))}
      </DropdownMenu.RadioGroup>
    </>
  )
}
