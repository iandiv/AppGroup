import { Download, Heart, Star } from 'lucide-react'
import { BTN_LG, BTN_PRIMARY, BTN_SECONDARY, KOFI_TIP_URL, RELEASES_LATEST_URL } from '../constants'
import GroupDemo from './GroupDemo'

const HEADLINE = ['A cleaner taskbar.', 'Every app still', 'within reach.']

export default function Hero({ heroVisible, downloadCount, starCount, latestVersion }) {
  return (
    <section className="min-h-[calc(100svh-var(--nav-h)-var(--nav-gap))] flex items-center px-10 py-12 max-sm:px-5 max-sm:py-10">
      <div className="w-full max-w-[1100px] mx-auto grid grid-cols-[1fr_minmax(0,520px)] gap-16 items-center max-lg:grid-cols-1 max-lg:gap-12">
        <div>
          <h1 className="text-[clamp(32px,4vw,50px)] font-semibold text-fg leading-[1.1] mb-5">
            {HEADLINE.map((line, i) => (
              <span key={line} className="block overflow-hidden">
                <span
                  className="block pb-[0.08em] whitespace-nowrap"
                  style={{
                    opacity: heroVisible ? 1 : 0,
                    transform: heroVisible ? 'translateY(0)' : 'translateY(100%)',
                    transition: `opacity 0.5s ease ${i * 90}ms, transform 0.6s cubic-bezier(0.22,1,0.36,1) ${i * 90}ms`,
                  }}
                >
                  {line}
                </span>
              </span>
            ))}
          </h1>

          <p className="text-[17px] text-fg-2 max-w-[52ch] leading-[1.6] mb-7">
            Put your apps into groups, pin each group to the taskbar, and open one to launch what's inside. Free and open source for Windows.
          </p>

          <div className="flex gap-3 flex-wrap mb-5">
            <a href={RELEASES_LATEST_URL} target="_blank" rel="noopener noreferrer" className={`${BTN_PRIMARY} ${BTN_LG} gap-4`}>
              <span className="inline-flex items-center gap-2">
                <Download size={18} /> Download {latestVersion || 'latest'}
              </span>
              <span className="pl-4 border-l border-on-accent/30 text-[13px] font-normal tabular-nums">
                {downloadCount} downloads
              </span>
            </a>
            <a href={KOFI_TIP_URL} target="_blank" rel="noopener noreferrer" className={`${BTN_SECONDARY} ${BTN_LG} font-normal`}>
              <Heart size={16} /> Support on Ko-fi
            </a>
          </div>

          <ul className="flex flex-wrap items-center gap-x-4 gap-y-2 list-none text-[13px] text-fg-2">
            <li className="flex items-center gap-[6px]">
              <Star size={14} /> {starCount} stars on GitHub
            </li>
            <li>Free, MIT license</li>
            <li>
              <a href="#extensions" className="text-accent no-underline hover:underline">
                Extensions (AGX)
              </a>
            </li>
          </ul>
        </div>

        <div style={{ opacity: heroVisible ? 1 : 0, transition: 'opacity 0.6s ease 250ms' }}>
          <GroupDemo />
        </div>
      </div>
    </section>
  )
}
