import { Check, Download, Heart } from 'lucide-react'
import { BTN_LG, BTN_PRIMARY, BTN_SECONDARY, KOFI_TIP_URL, RELEASES_LATEST_URL } from '../constants'

const TRUST = ['Open source on GitHub', 'MIT license', 'Portable version available', 'SHA-256 update checks']

export default function GetStarted({ downloadCount }) {
  return (
    <section className="px-10 py-24 max-sm:px-5 max-sm:py-16">
      <div className="max-w-[1100px] mx-auto acrylic border border-line rounded-[20px] p-10 max-sm:p-6 flex flex-wrap items-end justify-between gap-x-16 gap-y-8">
        <div>
          <h2 className="text-[clamp(30px,4vw,48px)] font-semibold text-fg leading-[1.05] mb-4">
            Your taskbar,
            <br />
            finally organized.
          </h2>
          <p className="inline-flex items-center gap-2 rounded-full border border-line bg-layer/60 px-3 py-[5px] text-[13px] text-fg-2 mb-4">
            <Download size={14} aria-hidden /> Downloaded {downloadCount} times
          </p>
          <p className="text-[16px] text-fg-2 max-w-[48ch] leading-[1.65]">
            Set up your first group in a minute: add a few apps, pin it to the taskbar, and open it whenever you need them. Free and open source, with Windows 10 (1809+) and 11 support.
          </p>
        </div>
        <div className="flex gap-3 flex-wrap">
          <a href={RELEASES_LATEST_URL} target="_blank" rel="noopener noreferrer" className={`${BTN_PRIMARY} ${BTN_LG}`}>
            <Download size={18} /> Download free
          </a>
          <a href={KOFI_TIP_URL} target="_blank" rel="noopener noreferrer" className={`${BTN_SECONDARY} ${BTN_LG} font-normal`}>
            <Heart size={16} /> Support on Ko-fi
          </a>
        </div>
        <ul className="basis-full list-none flex flex-wrap gap-x-6 gap-y-2 pt-6 border-t border-line text-[13px] text-fg-2">
          {TRUST.map((text) => (
            <li key={text} className="flex items-center gap-2">
              <Check size={14} className="text-ok shrink-0" aria-hidden /> {text}
            </li>
          ))}
        </ul>
      </div>
    </section>
  )
}
