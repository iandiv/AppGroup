import { Check } from 'lucide-react'

export function Pill({ children }) {
  return <span className="inline-block text-[13px] text-accent border border-accent/40 rounded-full px-3 py-[3px] mb-4">{children}</span>
}

export function CheckList({ items }) {
  return (
    <ul className="list-none flex flex-col gap-2 mb-8">
      {items.map((text) => (
        <li key={text} className="flex items-center gap-3 text-[15px] text-fg">
          <span className="grid place-items-center size-6 rounded-full bg-accent-soft text-accent shrink-0">
            <Check size={14} aria-hidden />
          </span>
          {text}
        </li>
      ))}
    </ul>
  )
}

// Segmented pill control used by the interactive showcases.
export function Segmented({ label, options, value, onChange }) {
  return (
    <div role="group" aria-label={label} className="inline-flex gap-1 p-1 rounded-full border border-line bg-layer/60">
      {options.map(({ id, text }) => (
        <button
          key={id}
          type="button"
          aria-pressed={value === id}
          onClick={() => onChange(id)}
          className={`h-9 px-4 rounded-full border-0 text-[14px] cursor-pointer transition-colors ${
            value === id ? 'bg-accent text-on-accent font-semibold' : 'bg-transparent text-fg-2 hover:bg-fg/[0.06] hover:text-fg'
          }`}
        >
          {text}
        </button>
      ))}
    </div>
  )
}
