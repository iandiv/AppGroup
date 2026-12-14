import { useEffect, useRef, useState } from 'react'
import { Rocket } from 'lucide-react'
import { SECTION_PADDING, SECTION_SUBTITLE, SECTION_TITLE } from '../constants'
import { CheckList, Pill } from './Showcase'

const APPS = [
  { name: 'Outlook', color: '#4f8ef7' },
  { name: 'Slack', color: '#7c4fff' },
  { name: 'Notion', color: '#34d97b' },
  { name: 'VS Code', color: '#f7914f' },
]
const POINTS = [
  'Turn on Launch All in a group’s settings',
  'Or right-click the pinned group and choose Launch All',
  'Start your whole workday from one icon',
]

export default function LaunchAll() {
  const [opened, setOpened] = useState(0)
  const timers = useRef([])
  useEffect(() => () => timers.current.forEach(clearTimeout), [])

  const launch = () => {
    timers.current.forEach(clearTimeout)
    setOpened(0)
    timers.current = APPS.map((_, i) => setTimeout(() => setOpened(i + 1), 350 * (i + 1)))
  }

  return (
    <section id="launch-all" className={SECTION_PADDING}>
      <div className="max-w-[1100px] mx-auto grid grid-cols-[1fr_minmax(0,460px)] gap-16 items-center max-lg:grid-cols-1 max-lg:gap-10">
        <div>
          <Pill>Launch All</Pill>
          <h2 className={SECTION_TITLE}>One click opens your whole workspace.</h2>
          <p className={`${SECTION_SUBTITLE} mb-6`}>
            Put the apps you start the day with into one group, then open every one of them at once instead of clicking through them one by one.
          </p>
          <CheckList items={POINTS} />
        </div>

        <div className="acrylic border border-line rounded-[20px] overflow-hidden">
          <div className="flex items-center justify-between gap-3 px-4 py-3 border-b border-line">
            <span className="text-[14px] font-semibold text-fg">Work (sample group)</span>
            <button
              type="button"
              onClick={launch}
              className="inline-flex items-center gap-2 h-9 px-4 rounded-[10px] border-0 btn-accent text-[14px] cursor-pointer"
            >
              <Rocket size={16} aria-hidden /> Launch All
            </button>
          </div>
          <ul className="list-none p-2 flex flex-col gap-1" aria-live="polite">
            {APPS.map(({ name, color }, i) => {
              const done = i < opened
              return (
                <li key={name} className="flex items-center gap-3 h-12 px-3 rounded-[14px] bg-fg/[0.04]">
                  <span className="size-7 rounded-[8px] shrink-0 opacity-85" style={{ background: color }} aria-hidden />
                  <span className="text-[14px] text-fg">{name}</span>
                  <span className={`ml-auto text-[12px] transition-colors ${done ? 'text-ok' : 'text-fg-3'}`}>{done ? 'Opened' : 'Ready'}</span>
                </li>
              )
            })}
          </ul>
        </div>
      </div>
    </section>
  )
}
