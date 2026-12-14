import { useState } from 'react'
import { Check } from 'lucide-react'
import { AGX_EXTENSIONS, AGX_GUIDE_URL, APPS, GROUPS, ROWS, SMALL_FEATURES } from '../comparisonData'

const WINS = ['Extension platform (AGX)', ...SMALL_FEATURES.filter(({ only }) => only).map(({ title }) => title)]
import { CARD, SECTION_PADDING, SECTION_SUBTITLE, SECTION_TITLE } from '../constants'
import Tabs from './Tabs'
import WhySwitch from './WhySwitch'

const CODE = 'whitespace-nowrap font-mono text-[12px] bg-layer-2 rounded-[8px] px-[5px] py-px text-fg'

// Renders **bold** and `code` spans.
function RichText({ text }) {
  return text.split(/(\*\*[^*]+\*\*|`[^`]+`)/).map((part, i) => {
    if (part.startsWith('**')) return <strong key={i} className="text-fg font-semibold">{part.slice(2, -2)}</strong>
    if (part.startsWith('`')) return <code key={i} className={CODE}>{part.slice(1, -1)}</code>
    return part
  })
}

function AppHeading({ app }) {
  return (
    <>
      <a href={app.href} target="_blank" rel="noopener" className="text-[15px] font-semibold text-fg no-underline hover:underline">
        {app.name}
      </a>
      <div className="text-[12px] text-fg-3">{app.version}</div>
    </>
  )
}

// Phone layout: one card per app per feature area, with the app name inside. AppGroup's card carries an accent bar and tint.
function Cell({ app, text }) {
  return (
    <div className={`${CARD} relative overflow-hidden p-4`}>
      {app.highlight && (
        <>
          <span aria-hidden className="absolute inset-0 bg-accent-soft pointer-events-none" />
          <span aria-hidden className="absolute inset-x-0 top-0 h-[3px] bg-accent" />
        </>
      )}
      <div className="relative">
        <div className="text-[13px] font-semibold text-fg mb-1">
          {app.name} <span className="font-normal text-fg-3">{app.version}</span>
        </div>
        <p className={`text-[13.5px] leading-[1.65] ${app.highlight ? 'text-fg' : 'text-fg-2'}`}>
          <RichText text={text} />
        </p>
      </div>
    </div>
  )
}

// Large screens: a real table. Feature areas are the rows, apps are the columns, and AppGroup's column is tinted.
function ComparisonTable({ sections }) {
  return (
    <div className="max-lg:hidden acrylic border border-line rounded-[14px] overflow-hidden">
      <table className="w-full table-fixed border-collapse text-left">
        <caption className="sr-only">Feature comparison of AppGroup and other taskbar grouping apps</caption>
        <colgroup>
          <col className="w-[15%]" />
          {APPS.map((app) => (
            <col key={app.id} />
          ))}
        </colgroup>
        <thead>
          <tr className="bg-fg/[0.04]">
            <th scope="col" className="p-4">
              <span className="sr-only">Feature area</span>
            </th>
            {APPS.map((app) => (
              <th key={app.id} scope="col" className={`relative p-4 align-top font-normal border-l border-line ${app.highlight ? 'bg-accent-soft' : ''}`}>
                {app.highlight && <span aria-hidden className="absolute inset-x-0 top-0 h-[3px] bg-accent" />}
                <AppHeading app={app} />
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {sections.map((row) => (
            <tr key={row.category} className="border-t border-line hover:bg-fg/[0.03] transition-colors">
              <th scope="row" className="p-4 align-top text-left text-[14px] font-semibold text-fg">
                {row.category}
              </th>
              {APPS.map((app) => (
                <td
                  key={app.id}
                  className={`p-4 align-top border-l border-line text-[13.5px] leading-[1.65] ${app.highlight ? 'bg-accent-soft text-fg' : 'text-fg-2'}`}
                >
                  <RichText text={row[app.id]} />
                </td>
              ))}
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  )
}

// Below the large breakpoint each feature area stacks its cards, with the app name inside each card.
function ComparisonStack({ sections }) {
  return (
    <div className="lg:hidden flex flex-col gap-8">
      {sections.map((row) => (
        <section key={row.category} aria-label={row.category}>
          <h4 className="text-[14px] font-semibold text-fg mb-3">{row.category}</h4>
          <div className="flex flex-col gap-3">
            {APPS.map((app) => (
              <Cell key={app.id} app={app} text={row[app.id]} />
            ))}
          </div>
        </section>
      ))}
    </div>
  )
}

function ItemList({ items }) {
  return (
    <ul className="list-none grid grid-cols-2 gap-3 max-md:grid-cols-1">
      {items.map(({ title, text, only }) => (
        <li key={title} className={`${CARD} p-5`}>
          <div className="flex items-baseline justify-between gap-3 mb-1">
            <h4 className="text-[15px] font-semibold text-fg">{title}</h4>
            {only && (
              <span className="shrink-0 text-[12px] text-accent border border-accent/40 rounded-[8px] px-[6px] py-px">Only AppGroup</span>
            )}
          </div>
          <p className="text-[14px] leading-[1.65] text-fg-2 max-w-[60ch]">
            <RichText text={text} />
          </p>
        </li>
      ))}
    </ul>
  )
}

export default function Comparison() {
  const [active, setActive] = useState(GROUPS[0].tab)
  const group = GROUPS.find(({ tab }) => tab === active)
  const sections = group.rows.map((name) => ROWS.find(({ category }) => category === name))

  return (
    <section id="compare" className={SECTION_PADDING}>
      <div className="max-w-[1100px] mx-auto">
        <h2 className={SECTION_TITLE}>How AppGroup compares</h2>
        <p className={SECTION_SUBTITLE}>
          AppGroup v2.0.0 next to the other taskbar grouping apps, from each project's latest listed release. Features that come from an extension are marked AGX.
        </p>

        <div className="mt-8 acrylic border border-line rounded-[20px] p-5">
          <h3 className="text-[15px] font-semibold text-fg mb-3">Only in AppGroup</h3>
          <ul className="list-none flex flex-wrap gap-2">
            {WINS.map((title) => (
              <li key={title} className="flex items-center gap-2 rounded-full border border-line bg-layer/60 px-3 py-[5px] text-[13px] text-fg">
                <Check size={14} className="text-ok shrink-0" aria-hidden /> {title}
              </li>
            ))}
          </ul>
        </div>

        <div className="mt-10">
          <Tabs
            ariaLabel="Feature area"
            value={active}
            onChange={setActive}
            tabs={GROUPS.map(({ tab, rows }) => ({ id: tab, label: tab, count: rows.length }))}
          />
          <div key={active} role="tabpanel" className="mt-6">
            <p className="flex gap-3 text-[15px] leading-[1.65] text-fg-2 max-w-[70ch] mb-8">
              <Check size={18} className="mt-[3px] shrink-0 text-ok" />
              <span>
                <strong className="text-fg font-semibold">AppGroup leads here.</strong> {group.why}
              </span>
            </p>
            <ComparisonTable sections={sections} />
            <ComparisonStack sections={sections} />
          </div>
        </div>

        <div className="mt-24">
          <h3 className="text-[22px] font-semibold text-fg mb-2">Smaller details</h3>
          <p className="text-[15px] text-fg-2 max-w-[62ch] mb-8">
            "Only AppGroup" marks features the other projects don't list in their README or release notes.
          </p>
          <ItemList items={SMALL_FEATURES} />
        </div>

        <div className="mt-24">
          <h3 className="text-[22px] font-semibold text-fg mb-2">Seven extensions, installed on demand</h3>
          <p className="text-[15px] text-fg-2 max-w-[62ch] mb-8">
            Each extension updates on its own, and the AGX system also supports third-party add-ons.{' '}
            <a href={AGX_GUIDE_URL} target="_blank" rel="noopener" className="text-accent underline underline-offset-2">
              Read the AGX developer guide
            </a>
            .
          </p>
          <ItemList items={AGX_EXTENSIONS.map(({ name, text }) => ({ title: name, text }))} />
        </div>

        <WhySwitch />
      </div>
    </section>
  )
}
