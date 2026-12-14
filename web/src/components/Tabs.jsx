import { PILL, PILL_OFF, PILL_ON } from '../constants'

// Pill chips with an optional count. Arrow keys move between them, as people expect from a tab list.
export default function Tabs({ tabs, value, onChange, ariaLabel }) {
  const onKeyDown = (e) => {
    if (e.key !== 'ArrowRight' && e.key !== 'ArrowLeft') return
    const i = tabs.findIndex(({ id }) => id === value)
    const next = tabs[(i + (e.key === 'ArrowRight' ? 1 : tabs.length - 1)) % tabs.length]
    onChange(next.id)
    e.currentTarget.querySelector(`[data-tab="${CSS.escape(String(next.id))}"]`)?.focus()
  }

  return (
    <div role="tablist" aria-label={ariaLabel} onKeyDown={onKeyDown} className="flex flex-wrap gap-2 max-w-full">
      {tabs.map(({ id, label, count }) => {
        const active = id === value
        return (
          <button
            key={id}
            role="tab"
            data-tab={id}
            aria-selected={active}
            tabIndex={active ? 0 : -1}
            onClick={() => onChange(id)}
            className={`${PILL} ${active ? PILL_ON : PILL_OFF}`}
          >
            {label}
            {count != null && <span className={`ml-2 text-[12px] tabular-nums ${active ? 'opacity-80' : 'text-fg-3'}`}>{count}</span>}
          </button>
        )
      })}
    </div>
  )
}
