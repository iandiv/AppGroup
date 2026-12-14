import { useState } from 'react'
import { SECTION_PADDING, SECTION_SUBTITLE, SECTION_TITLE } from '../constants'
import Reveal from './Reveal'

// 16 loose app icons collapse into 4 groups. Colors match the hero demo's groups.
const GROUPS = [
  { name: 'Dev Tools', color: '#4f8ef7', count: 5 },
  { name: 'Design', color: '#7c4fff', count: 4 },
  { name: 'Office', color: '#34d97b', count: 4 },
  { name: 'Media', color: '#f7914f', count: 3 },
]
const LOOSE = GROUPS.flatMap(({ color, count, name }) => Array.from({ length: count }, (_, i) => ({ color, key: `${name}-${i}` })))

const OPTIONS = [
  { id: 'without', label: 'Without AppGroup' },
  { id: 'with', label: 'With AppGroup' },
]

function Taskbar({ grouped }) {
  return (
    <div className="acrylic border-t border-line px-4 py-2 flex items-center justify-center gap-1 min-h-[60px] overflow-hidden">
      {grouped
        ? GROUPS.map(({ name, color }) => (
            <div key={name} title={name} className="size-11 grid place-items-center rounded-[10px] bg-fg/[0.06]">
              <div className="grid grid-cols-2 gap-[2px]">
                {[0, 1, 2, 3].map((i) => (
                  <span key={i} className="size-2 rounded-[3px] opacity-80" style={{ background: color }} />
                ))}
              </div>
            </div>
          ))
        : LOOSE.map(({ key, color }) => (
            <span key={key} className="size-7 max-sm:size-4 rounded-[8px] opacity-85 shrink-0" style={{ background: color }} />
          ))}
    </div>
  )
}

export default function Declutter() {
  const [mode, setMode] = useState('without')
  const grouped = mode === 'with'

  return (
    <section className={SECTION_PADDING}>
      <div className="max-w-[1100px] mx-auto">
        <Reveal>
          <div className="mb-10">
            <h2 className={SECTION_TITLE}>
              Sixteen icons become four.
            </h2>
            <p className={SECTION_SUBTITLE}>
              Each group holds the apps you use together. Switch the view to see the same apps with and without groups.
            </p>
          </div>
        </Reveal>

        <div className="rounded-[20px] border border-line-strong overflow-hidden">
          <div
            className="relative h-[220px] max-sm:h-[160px] grid place-items-center text-center px-6"
            style={{ background: 'linear-gradient(135deg, color-mix(in srgb, var(--accent) 65%, #14245c), color-mix(in srgb, #8b5cf6 60%, var(--bg)))' }}
          >
            <p aria-live="polite" className="text-white text-[clamp(22px,3vw,34px)] font-semibold leading-tight">
              {grouped ? '4 icons. Everything is one click from the group.' : '16 icons. Which one was it again?'}
            </p>
          </div>
          <Taskbar grouped={grouped} />
        </div>

        <div role="group" aria-label="Taskbar view" className="mt-6 inline-flex gap-1 p-1 rounded-full border border-line bg-layer/60">
          {OPTIONS.map(({ id, label }) => (
            <button
              key={id}
              type="button"
              aria-pressed={mode === id}
              onClick={() => setMode(id)}
              className={`h-9 px-4 rounded-full border-0 text-[14px] cursor-pointer transition-colors ${
                mode === id ? 'bg-accent text-on-accent font-semibold' : 'bg-transparent text-fg-2 hover:bg-fg/[0.06] hover:text-fg'
              }`}
            >
              {label}
            </button>
          ))}
        </div>
      </div>
    </section>
  )
}
