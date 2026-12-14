import { useState } from 'react'
import { Download } from 'lucide-react'
import { BTN_PRIMARY, BTN_SECONDARY, SECTION_PADDING, SECTION_SUBTITLE, SECTION_TITLE } from '../constants'
import Reveal from './Reveal'
import { Chevron } from './icons'
import Tabs from './Tabs'

function ReleaseList({ releases, openRelease, onToggle, downloadName }) {
  return (
    <div className="flex flex-col gap-1">
      {releases.map(({ key, version, date, isLatest, body, downloadUrl, downloadCount }, i) => {
        const open = openRelease === key
        return (
          <Reveal key={key} delay={i * 40}>
                <div className="acrylic border border-line rounded-[14px] overflow-hidden">
                  <button
                    onClick={() => onToggle(key)}
                    aria-expanded={open}
                    className="w-full flex items-center justify-between gap-4 min-h-[56px] px-4 py-2 bg-transparent border-none cursor-pointer text-left hover:bg-fg/[0.04] transition-colors"
                  >
                    <div className="flex items-center gap-3 flex-wrap">
                      <span className="text-[16px] font-semibold text-fg">{version}</span>
                      {isLatest && (
                        <span className="text-[12px] font-medium text-ok border border-ok/40 px-[6px] py-px rounded-[8px]">
                          Latest
                        </span>
                      )}
                      <span className="text-[13px] text-fg-3">{date}</span>
                      <span className="text-[13px] text-fg-3 max-sm:hidden">{downloadCount.toLocaleString()} downloads</span>
                    </div>
                    <div className="flex items-center gap-3">
                      <a
                        href={downloadUrl}
                        aria-label={`Download ${downloadName} ${version}`}
                        onClick={(e) => e.stopPropagation()}
                        className={`${isLatest ? BTN_PRIMARY : BTN_SECONDARY} `}
                      >
                        <Download size={12} /> Download
                      </a>
                      <Chevron size={14} color="var(--fg-3)" open={open} />
                    </div>
                  </button>
                  <div style={{ display: 'grid', gridTemplateRows: open ? '1fr' : '0fr', transition: 'grid-template-rows 0.3s ease' }}>
                    <div style={{ overflow: 'hidden' }}>
                      <div className="prose-changelog px-4 py-4 border-t border-line" dangerouslySetInnerHTML={{ __html: body }} />
                    </div>
                  </div>
                </div>
              </Reveal>
        )
      })}
    </div>
  )
}

export default function Changelog({ releases, openRelease, onToggle, agxReleases, openAgx, onToggleAgx }) {
  const [tab, setTab] = useState('appgroup')
  const hasAgx = agxReleases.length > 0
  const showAgx = hasAgx && tab === 'extensions'

  return (
    <section id="changelog" className={SECTION_PADDING}>
      <div className="max-w-[1100px] mx-auto">
        <Reveal>
          <h2 className={SECTION_TITLE}>Release notes</h2>
          <p className={SECTION_SUBTITLE}>
            See what changed in each version, and download any release. Extensions update separately from AppGroup.
          </p>
        </Reveal>

        <div className="mt-10">
          {hasAgx && (
            <div className="mb-4">
              <Tabs
                ariaLabel="Release type"
                value={tab}
                onChange={setTab}
                tabs={[
                  { id: 'appgroup', label: 'AppGroup', count: releases.length },
                  { id: 'extensions', label: 'Extensions', count: agxReleases.length },
                ]}
              />
            </div>
          )}
          {showAgx ? (
            <ReleaseList key="agx" releases={agxReleases} openRelease={openAgx} onToggle={onToggleAgx} downloadName="extension" />
          ) : (
            <ReleaseList key="app" releases={releases} openRelease={openRelease} onToggle={onToggle} downloadName="AppGroup" />
          )}
        </div>
      </div>
    </section>
  )
}
