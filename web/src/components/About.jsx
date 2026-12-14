import { ChevronRight, Mail } from 'lucide-react'
import { BTN_SECONDARY, KOFI_TIP_URL, SECTION_PADDING } from '../constants'
import { FacebookIcon, GitHubIcon } from './icons'

const LINKS = [
  { icon: <Mail size={18} />, label: 'Email', value: 'iandiv29@gmail.com', href: 'mailto:iandiv29@gmail.com' },
  { icon: <GitHubIcon size={18} />, label: 'GitHub', value: 'github.com/iandiv', href: 'https://github.com/iandiv' },
  { icon: <FacebookIcon size={18} />, label: 'Facebook', value: 'Ian Divinagracia', href: 'https://web.facebook.com/ian.divinagracia.56' },
]

export default function About() {
  return (
    <section id="about" className={SECTION_PADDING}>
      <div className="max-w-[1100px] mx-auto grid grid-cols-[1.3fr_1fr] gap-16 items-start max-md:grid-cols-1 max-md:gap-10">
        <div>
          <h2 className="text-[clamp(28px,3.4vw,40px)] font-semibold text-fg leading-[1.1] mb-5">About the developer</h2>
          <p className="text-[16px] text-fg-2 leading-[1.7] max-w-[56ch]">
            I'm IanDiv, a backend web developer. <strong className="text-fg font-semibold">AppGroup</strong> started as my own answer to a crowded taskbar. It's free and open source, so if it helps you, consider supporting development.
          </p>
          <a href={KOFI_TIP_URL} target="_blank" rel="noopener noreferrer" className={`${BTN_SECONDARY} mt-7`}>
            Support on Ko-fi
          </a>
        </div>

        <ul className="list-none flex flex-col gap-1">
          {LINKS.map(({ icon, label, value, href }) => (
            <li key={label} className="acrylic border border-line rounded-[14px] overflow-hidden">
              <a
                href={href}
                target={href.startsWith('mailto') ? undefined : '_blank'}
                rel="noreferrer"
                className="flex items-center gap-4 min-h-[64px] px-4 py-3 no-underline text-fg-2 hover:bg-fg/[0.04] transition-colors"
              >
                <span className="shrink-0">{icon}</span>
                <span>
                  <span className="block text-[13px] text-fg-3">{label}</span>
                  <span className="block text-[15px] text-fg">{value}</span>
                </span>
                <ChevronRight size={16} className="ml-auto shrink-0 text-fg-3" />
              </a>
            </li>
          ))}
        </ul>
      </div>
    </section>
  )
}
