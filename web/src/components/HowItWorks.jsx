import { SECTION_PADDING, SECTION_SUBTITLE, SECTION_TITLE } from '../constants'

const STEPS = [
  { title: 'Create a group', text: 'Add apps from the Start menu, search for them, or drag files in. Name the group and pick an icon.' },
  { title: 'Pin it', text: 'Drag the group icon onto your taskbar. It works with the taskbar on any edge of the screen.' },
  { title: 'Open it', text: 'Click the pinned icon to see your apps, or use Launch All to open everything in the group at once.' },
]

export default function HowItWorks() {
  return (
    <section id="how-it-works" className={SECTION_PADDING}>
      <div className="max-w-[1100px] mx-auto">
        <h2 className={SECTION_TITLE}>Set up in three steps.</h2>
        <p className={`${SECTION_SUBTITLE} mb-10`}>From a crowded taskbar to a pinned group.</p>

        <ol className="list-none grid grid-cols-3 gap-4 max-md:grid-cols-1">
          {STEPS.map(({ title, text }, i) => (
            <li key={title} className="acrylic border border-line rounded-[20px] p-6">
              <span className="grid place-items-center size-9 rounded-full bg-accent text-on-accent text-[15px] font-semibold mb-4">{i + 1}</span>
              <h3 className="text-[17px] font-semibold text-fg mb-2">{title}</h3>
              <p className="text-[14px] text-fg-2 leading-[1.65]">{text}</p>
            </li>
          ))}
        </ol>
      </div>
    </section>
  )
}
