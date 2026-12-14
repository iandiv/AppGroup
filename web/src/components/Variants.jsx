import { useState } from 'react'
import { SECTION_PADDING, SECTION_SUBTITLE, SECTION_TITLE } from '../constants'
import { CheckList, Pill } from './Showcase'

const COPIES = [
  { name: 'Chrome', args: '', color: '#4f8ef7' },
  { name: 'Chrome Incognito', args: '--incognito', color: '#7c4fff' },
  { name: 'Chrome Work', args: '--profile-directory="Profile 1"', color: '#34d97b' },
]
const POINTS = [
  'Add one program as many times as you need',
  'Give each copy its own name, icon and arguments',
  'Run as administrator and open file location per item',
]

export default function Variants() {
  const [selected, setSelected] = useState(COPIES[1].name)
  const current = COPIES.find(({ name }) => name === selected)

  return (
    <section id="variants" className={SECTION_PADDING}>
      <div className="max-w-[1100px] mx-auto grid grid-cols-[1fr_minmax(0,460px)] gap-16 items-center max-lg:grid-cols-1 max-lg:gap-10">
        <div>
          <Pill>Same app, different setups</Pill>
          <h2 className={SECTION_TITLE}>One program. As many ways to open it as you need.</h2>
          <p className={`${SECTION_SUBTITLE} mb-6`}>
            Keep Chrome, Chrome in incognito, and a work profile side by side in the same group, each one a single click.
          </p>
          <CheckList items={POINTS} />
        </div>

        <div className="acrylic border border-line rounded-[20px] p-2">
          <ul className="list-none flex flex-col gap-1">
            {COPIES.map(({ name, color }) => {
              const active = name === selected
              return (
                <li key={name}>
                  <button
                    type="button"
                    aria-pressed={active}
                    onClick={() => setSelected(name)}
                    className={`w-full flex items-center gap-3 h-12 px-3 rounded-[14px] border text-left cursor-pointer transition-colors ${
                      active ? 'bg-accent-soft border-accent/40' : 'bg-transparent border-transparent hover:bg-fg/[0.06]'
                    }`}
                  >
                    <span className="size-7 rounded-[8px] shrink-0 opacity-85" style={{ background: color }} aria-hidden />
                    <span className="text-[14px] text-fg">{name}</span>
                  </button>
                </li>
              )
            })}
          </ul>
          <div aria-live="polite" className="mt-2 rounded-[14px] bg-layer-2 px-4 py-3">
            <div className="text-[12px] text-fg-3 mb-1">Arguments (sample)</div>
            <code className="font-mono text-[13px] text-fg break-all">{current.args || '(none)'}</code>
          </div>
        </div>
      </div>
    </section>
  )
}
