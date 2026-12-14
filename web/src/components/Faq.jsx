import { useState } from 'react'
import { FAQ } from '../faqData.jsx'
import { SECTION_PADDING, SECTION_SUBTITLE, SECTION_TITLE } from '../constants'
import { Chevron } from './icons'
import Tabs from './Tabs'

function FaqItem({ q, a }) {
  const [open, setOpen] = useState(false)

  return (
    <div className="acrylic border border-line rounded-[14px] overflow-hidden">
      <button
        onClick={() => setOpen((o) => !o)}
        aria-expanded={open}
        className="w-full flex items-center justify-between min-h-[48px] px-4 py-3 bg-transparent border-none cursor-pointer text-left gap-6 hover:bg-fg/[0.04] transition-colors"
      >
        <span className="text-[14px] text-fg">{q}</span>
        <Chevron size={14} color="var(--fg-2)" open={open} />
      </button>
      <div style={{ display: 'grid', gridTemplateRows: open ? '1fr' : '0fr', transition: 'grid-template-rows 0.25s ease' }}>
        <div style={{ overflow: 'hidden' }}>
          <div className="px-4 py-4 border-t border-line">
            <div className="faq-body">{a}</div>
          </div>
        </div>
      </div>
    </div>
  )
}

export default function Faq() {
  const [active, setActive] = useState(FAQ[0].category)
  const { items } = FAQ.find((c) => c.category === active)

  return (
    <section id="faq" className={SECTION_PADDING}>
      <div className="max-w-[1100px] mx-auto">
        <h2 className={SECTION_TITLE}>Common questions</h2>
        <p className={SECTION_SUBTITLE}>Setup, compatibility, and troubleshooting.</p>

        <div className="mt-10 mb-4">
          <Tabs ariaLabel="FAQ category" value={active} onChange={setActive} tabs={FAQ.map(({ category, items }) => ({ id: category, label: category, count: items.length }))} />
        </div>
        <div key={active} className="max-w-[820px] flex flex-col gap-1">
          {items.map((item) => (
            <FaqItem key={item.q} {...item} />
          ))}
        </div>
      </div>
    </section>
  )
}
