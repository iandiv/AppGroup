import { Download, FileDown, Puzzle, ShieldCheck } from 'lucide-react'
import { AGX_EXTENSIONS, SMALL_FEATURES } from '../comparisonData'
import { BTN_LG, BTN_PRIMARY, BTN_SECONDARY, CARD, RELEASES_LATEST_URL, REPO_URL } from '../constants'

const ONLY_COUNT = SMALL_FEATURES.filter(({ only }) => only).length

const REASONS = [
  {
    icon: FileDown,
    title: 'Bring your groups with you',
    text: 'Already use Taskbar Groups? Import your existing groups, check them in a preview, and pick which ones to keep.',
  },
  {
    icon: Puzzle,
    title: 'Add only what you need',
    text: `${AGX_EXTENSIONS.length} extensions, from hover-to-open to group hotkeys, install on demand and update on their own. ${ONLY_COUNT} smaller features are listed by no other app here.`,
  },
  {
    icon: ShieldCheck,
    title: 'Free and open to inspect',
    text: 'MIT licensed, with the full source on GitHub. App updates respect the portable version and verify SHA-256 when GitHub supplies one.',
  },
]

export default function WhySwitch() {
  return (
    <div className="mt-24">
      <h3 className="text-[22px] font-semibold text-fg mb-2">Ready to try it?</h3>
      <p className="text-[15px] text-fg-2 max-w-[62ch] mb-8">
        Installing takes a minute, and you can keep your current setup while you try it out.
      </p>

      <ul className="list-none grid grid-cols-3 gap-4 max-md:grid-cols-1 mb-8">
        {REASONS.map(({ icon: Icon, title, text }) => (
          <li key={title} className={`${CARD} p-6`}>
            <span className="grid place-items-center size-11 rounded-[14px] bg-accent-soft text-accent mb-4">
              <Icon size={22} aria-hidden />
            </span>
            <h4 className="text-[17px] font-semibold text-fg mb-2">{title}</h4>
            <p className="text-[14px] text-fg-2 leading-[1.65]">{text}</p>
          </li>
        ))}
      </ul>

      <div className="flex flex-wrap gap-3">
        <a href={RELEASES_LATEST_URL} target="_blank" rel="noopener noreferrer" className={`${BTN_PRIMARY} ${BTN_LG}`}>
          <Download size={18} /> Download AppGroup
        </a>
        <a href={REPO_URL} target="_blank" rel="noopener noreferrer" className={`${BTN_SECONDARY} ${BTN_LG} font-normal`}>
          View source on GitHub
        </a>
      </div>
    </div>
  )
}
