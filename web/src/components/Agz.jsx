import { useState } from 'react'
import { Check, FileArchive } from 'lucide-react'
import { BTN_LG, BTN_PRIMARY, SECTION_PADDING, SECTION_SUBTITLE, SECTION_TITLE } from '../constants'

const SAMPLE = [
  { name: 'Dev Tools', apps: 5, color: '#4f8ef7' },
  { name: 'Design', apps: 4, color: '#7c4fff' },
  { name: 'Office', apps: 4, color: '#34d97b' },
  { name: 'Media', apps: 3, color: '#f7914f' },
]

const POINTS = [
  'Export your groups to a single .agz file',
  'See a preview and choose which groups to import',
  'Imported groups are added to the ones you already have',
  'Coming from TaskbarGroups? Import those groups too',
]

export default function Agz() {
  const [picked, setPicked] = useState(['Dev Tools', 'Design', 'Office'])
  const toggle = (name) => setPicked((cur) => (cur.includes(name) ? cur.filter((n) => n !== name) : [...cur, name]))

  return (
    <section id="agz" className={SECTION_PADDING}>
      <div className="max-w-[1100px] mx-auto grid grid-cols-[minmax(0,480px)_1fr] gap-16 items-center max-lg:grid-cols-1 max-lg:gap-10">
        <div className="acrylic border border-line rounded-[20px] p-5 order-2 max-lg:order-none lg:order-1">
          <div className="flex items-center gap-3 mb-4">
            <span className="grid place-items-center size-10 rounded-[10px] bg-accent-soft text-accent">
              <FileArchive size={20} aria-hidden />
            </span>
            <div>
              <div className="text-[15px] font-semibold text-fg">my-groups.agz</div>
              <div className="text-[12px] text-fg-3">Sample preview, pick what to import</div>
            </div>
          </div>

          <ul className="list-none flex flex-col gap-1 mb-4">
            {SAMPLE.map(({ name, apps, color }) => {
              const on = picked.includes(name)
              return (
                <li key={name}>
                  <button
                    type="button"
                    role="checkbox"
                    aria-checked={on}
                    onClick={() => toggle(name)}
                    className="w-full flex items-center gap-3 h-12 px-3 rounded-[14px] border-0 bg-transparent hover:bg-fg/[0.06] text-left cursor-pointer transition-colors"
                  >
                    <span
                      className={`grid place-items-center size-5 rounded-[6px] border shrink-0 ${on ? 'bg-accent border-accent text-on-accent' : 'border-line-strong'}`}
                    >
                      {on && <Check size={14} aria-hidden />}
                    </span>
                    <span className="size-3 rounded-[4px] shrink-0" style={{ background: color }} aria-hidden />
                    <span className="text-[14px] text-fg">{name}</span>
                    <span className="ml-auto text-[12px] text-fg-3">{apps} apps</span>
                  </button>
                </li>
              )
            })}
          </ul>

          <div aria-live="polite" className="text-[13px] text-fg-2 rounded-[10px] bg-layer-2 px-4 py-3">
            {picked.length === 0 ? 'Select at least one group to import.' : `Import ${picked.length} of ${SAMPLE.length} groups into your existing groups.`}
          </div>
        </div>

        <div className="order-1 lg:order-2">
          <span className="inline-block text-[13px] text-accent border border-accent/40 rounded-full px-3 py-[3px] mb-4">
            AGZ backup
          </span>
          <h2 className={SECTION_TITLE}>Back up your groups. Restore only what you need.</h2>
          <p className={`${SECTION_SUBTITLE} mb-6`}>
            Your setup is worth keeping. AGZ files hold your groups, and the import preview lets you pick exactly which ones come back.
          </p>
          <ul className="list-none flex flex-col gap-2 mb-8">
            {POINTS.map((text) => (
              <li key={text} className="flex items-center gap-3 text-[15px] text-fg">
                <span className="grid place-items-center size-6 rounded-full bg-accent-soft text-accent shrink-0">
                  <Check size={14} aria-hidden />
                </span>
                {text}
              </li>
            ))}
          </ul>
          <a href="#features" className={`${BTN_PRIMARY} ${BTN_LG}`}>
            See how import works
          </a>
        </div>
      </div>
    </section>
  )
}
