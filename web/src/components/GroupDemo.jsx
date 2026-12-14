import { useEffect, useState } from 'react'
import { Pencil } from 'lucide-react'

const PANEL_BG = 'transparent' // the flyout itself is acrylic
const GROUPS = [
  { name: 'Dev Tools', apps: ['VS Code', 'Terminal', 'Postman', 'Docker'], color: '#4f8ef7', layout: 'default-header-top', delay: 300 },
  { name: 'Design', apps: ['Figma', 'Photoshop', 'Illustrator', 'XD'], color: '#7c4fff', layout: 'default-header-bottom', delay: 450 },
  { name: 'MS Office', apps: ['Word', 'Excel', 'PowerPoint', 'Outlook'], color: '#34d97b', layout: 'card', delay: 600 },
  { name: 'Media', apps: ['Spotify', 'VLC', 'OBS', 'Plex', 'foobar', 'Audacity', 'MPC', 'Kodi'], color: '#f7914f', layout: 'grid', delay: 750 },
]

// Stand-in desktop wallpaper so the acrylic taskbar and flyout have something to blur.
const DESKTOP = 'linear-gradient(135deg, color-mix(in srgb, var(--accent) 65%, #14245c), color-mix(in srgb, #8b5cf6 60%, var(--bg)))'

function AppIcon({ color, size }) {
  return (
    <div style={{ width: size, height: size, borderRadius: Math.round(size * 0.22), background: color, flexShrink: 0, opacity: 0.85 }} />
  )
}

function GroupHeader({ name, position }) {
  const line = '1px solid var(--line)'
  return (
    <div
      style={{
        display: 'flex',
        alignItems: 'center',
        justifyContent: 'space-between',
        padding: '9px 12px 8px',
        borderTop: position === 'bottom' ? line : 'none',
        borderBottom: position === 'top' ? line : 'none',
      }}
    >
      <span style={{ fontSize: 12, fontWeight: 500, color: 'var(--fg)' }}>{name}</span>
      <Pencil size={13} className="text-fg-3" />
    </div>
  )
}

// "Default" layout body: apps in rows of two.
function AppRows({ apps, color }) {
  const rows = []
  for (let i = 0; i < apps.length; i += 2) rows.push(apps.slice(i, i + 2))

  return (
    <div style={{ padding: '6px 8px 8px' }}>
      {rows.map((row, i) => (
        <div key={i} style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: 2 }}>
          {row.map((app) => (
            <div
              key={app}
              className="hover:bg-fg/[0.07]"
              style={{ display: 'flex', alignItems: 'center', gap: 8, padding: '6px 8px', borderRadius: 6, cursor: 'default', transition: 'background 0.15s' }}
            >
              <AppIcon color={color} size={28} />
              <span style={{ fontSize: 12, color: 'var(--fg)', whiteSpace: 'nowrap' }}>{app}</span>
            </div>
          ))}
        </div>
      ))}
    </div>
  )
}

function GroupPanel({ name, apps, color, layout }) {
  if (layout === 'default-header-top') {
    return (
      <div style={{ minWidth: 260, background: PANEL_BG }}>
        <GroupHeader name={name} position="top" />
        <AppRows apps={apps} color={color} />
      </div>
    )
  }

  if (layout === 'default-header-bottom') {
    return (
      <div style={{ minWidth: 260, background: PANEL_BG }}>
        <AppRows apps={apps} color={color} />
        <GroupHeader name={name} position="bottom" />
      </div>
    )
  }

  if (layout === 'card') {
    return (
      <div style={{ minWidth: 260, background: PANEL_BG }}>
        <GroupHeader name={name} position="top" />
        <div style={{ background: 'var(--layer-2)', padding: '8px 10px 10px', display: 'grid', gridTemplateColumns: '1fr 1fr', gap: 6 }}>
          {apps.map((app) => (
            <div
              key={app}
              className="hover:bg-fg/[0.06]"
              style={{ display: 'flex', alignItems: 'center', gap: 9, borderRadius: 6, padding: '7px 10px', cursor: 'default', transition: 'background 0.15s' }}
            >
              <AppIcon color={color} size={28} />
              <span style={{ fontSize: 12, color: 'var(--fg)', whiteSpace: 'nowrap' }}>{app}</span>
            </div>
          ))}
        </div>
      </div>
    )
  }

  // grid
  return (
    <div style={{ minWidth: 230, background: PANEL_BG }}>
      <GroupHeader name={name} position="top" />
      <div style={{ padding: '6px 8px 10px', display: 'grid', gridTemplateColumns: 'repeat(4, 1fr)', gap: 2 }}>
        {apps.map((app) => (
          <div
            key={app}
            className="hover:bg-fg/[0.07]"
            style={{ display: 'flex', flexDirection: 'column', alignItems: 'center', gap: 5, padding: '8px 4px', borderRadius: 6, cursor: 'default', transition: 'background 0.15s' }}
          >
            <AppIcon color={color} size={32} />
            <span style={{ fontSize: 10, color: 'var(--fg-2)', whiteSpace: 'nowrap', maxWidth: 48, overflow: 'hidden', textOverflow: 'ellipsis' }}>
              {app}
            </span>
          </div>
        ))}
      </div>
    </div>
  )
}

// One taskbar button plus its popup.
function GroupButton({ group, isOpen, onToggle, pulse }) {
  const { name, color, delay } = group
  const [shown, setShown] = useState(false)

  useEffect(() => {
    const id = setTimeout(() => setShown(true), delay)
    return () => clearTimeout(id)
  }, [delay])

  return (
    <div
      style={{
        opacity: shown ? 1 : 0,
        transform: shown ? 'translateY(0) scale(1)' : 'translateY(16px) scale(0.95)',
        transition: 'opacity 0.5s ease, transform 0.5s cubic-bezier(0.34,1.56,0.64,1)',
      }}
    >
      <div
        style={{
          position: 'absolute',
          bottom: 'calc(100% + 20px)',
          left: '50%',
          transform: `translateX(-50%) translateY(${isOpen ? 0 : 16}px)`,
          transformOrigin: 'bottom center',
          opacity: isOpen ? 1 : 0,
          pointerEvents: isOpen ? 'auto' : 'none',
          transition: 'opacity 0.3s ease, transform 0.35s cubic-bezier(0.34,1.56,0.64,1)',
          background: 'var(--acrylic)',
          WebkitBackdropFilter: 'blur(30px) saturate(160%)',
          backdropFilter: 'blur(30px) saturate(160%)',
          border: '1px solid var(--line-strong)',
          borderRadius: 12,
          boxShadow: '0 8px 16px rgba(0,0,0,0.26), 0 0 2px rgba(0,0,0,0.2)',
          zIndex: 10,
          overflow: 'hidden',
        }}
      >
        <GroupPanel {...group} />
      </div>

      <button
        onClick={onToggle}
        title={name}
        aria-expanded={isOpen}
        aria-label={`${name} group`}
        className={`${isOpen ? '' : 'hover:bg-fg/[0.06]'} ${pulse && !isOpen ? 'hint-pulse' : ''}`}
        style={{
          width: 44,
          height: 44,
          borderRadius: 6,
          border: 'none',
          background: isOpen ? 'color-mix(in srgb, var(--fg) 8%, transparent)' : 'transparent',
          cursor: 'pointer',
          display: 'flex',
          alignItems: 'center',
          justifyContent: 'center',
          transition: 'background 0.2s, border-color 0.2s, transform 0.15s',
          transform: isOpen ? 'scale(0.95)' : 'scale(1)',
          position: 'relative',
        }}
      >
        <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: 2 }}>
          {[0, 1, 2, 3].map((i) => (
            <div key={i} style={{ width: 8, height: 8, borderRadius: 2, background: color, opacity: 0.75 }} />
          ))}
        </div>
        <span
          aria-hidden
          style={{
            position: 'absolute',
            bottom: 2,
            left: '50%',
            transform: 'translateX(-50%)',
            height: 3,
            width: isOpen ? 16 : 0,
            borderRadius: 3,
            background: 'var(--accent)',
            transition: 'width 0.2s ease',
          }}
        />
      </button>
    </div>
  )
}

export default function GroupDemo() {
  const [openGroup, setOpenGroup] = useState(null)
  const [touched, setTouched] = useState(false)

  // Auto-open the second group shortly after load.
  useEffect(() => {
    const id = setTimeout(() => setOpenGroup(GROUPS[1].name), 1200)
    return () => clearTimeout(id)
  }, [])

  const toggle = (name) => {
    setTouched(true)
    setOpenGroup((current) => (current === name ? null : name))
  }

  return (
    <div style={{ background: DESKTOP, border: '1px solid var(--line-strong)', borderRadius: 12, overflow: 'hidden' }}>
      <div style={{ height: 300, position: 'relative', display: 'flex', alignItems: 'flex-start', justifyContent: 'center' }}>
        <p className="text-[13px] select-none" style={{ position: 'absolute', top: 20, color: 'rgba(255,255,255,0.85)' }}>
          Try it: select a group below.
        </p>
      </div>

      <div
        className="acrylic"
        style={{
          borderTop: '1px solid var(--line)',
          padding: '6px 20px',
          display: 'flex',
          alignItems: 'center',
          gap: 8,
          justifyContent: 'center',
        }}
      >
        {GROUPS.map((group) => (
          <div key={group.name} style={{ position: 'relative' }}>
            <GroupButton group={group} isOpen={openGroup === group.name} onToggle={() => toggle(group.name)} pulse={!touched && group.name === GROUPS[0].name} />
          </div>
        ))}
      </div>
    </div>
  )
}
