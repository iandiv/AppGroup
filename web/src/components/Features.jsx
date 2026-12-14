import { CARD, SECTION_PADDING, SECTION_SUBTITLE, SECTION_TITLE } from '../constants'
import { useState } from 'react'
import { LayoutGrid, Rocket, Shapes } from 'lucide-react'
import Reveal from './Reveal'
import Screenshots from './Screenshots'
import Tabs from './Tabs'

const GH = 'https://github.com/user-attachments/assets'
const CODE = 'font-mono text-[12px] bg-layer-2 rounded-[8px] px-[5px] py-px text-fg'
const STRONG = 'text-fg'
const DESC = 'text-[14px] text-fg-2 leading-[1.65]'
const MEDIA = 'rounded-[14px] border border-line'

const FEATURES = [
  { title: 'Launch All Toggle', desc: 'Enable "Launch All" from Settings to open every app in a group at once.' },
  { title: 'Alphabetical Sorting', desc: 'Sort groups A–Z automatically. Manual drag reordering is disabled while on.' },
  { title: 'Portable Groups Directory', desc: 'The portable version keeps groups in its own folder instead of AppData.' },
  { title: 'Group Management', desc: 'Create, edit, duplicate, and delete groups. Jumplist actions like "Launch All" and "Edit this Group" built right in.' },
  { title: 'Taskbar Pinning', desc: 'Supports taskbars positioned at the top, bottom, left, or right.' },
  { title: 'UWP, PWA & Steam', desc: 'Works with Win32, UWP, PWA, Steam (.url), and .lnk shortcuts, without the shortcut arrow overlay where supported.' },
  { title: 'Icon cache', desc: 'A hybrid in-memory and persistent icon cache speeds up loading.' },
  { title: 'Jump Lists', desc: 'Right-click a pinned group for "Launch All" and "Edit this Group" directly from the taskbar.' },
  { title: 'AGX Extensions', desc: 'Folder Popup, Nested Groups, Hover to Open, Show on Tray, Taskbar Separator, Running Indicator, and Group Hotkeys. Each updates or uninstalls on its own.' },
  { title: 'Add Items Dialog', desc: 'Search apps, groups, and places (This PC, Network, Recycle Bin), select multiple files or folders, or drag them into the editor.' },
  { title: 'Same App, Different Arguments', desc: 'Add one program more than once, each copy with its own name, arguments, and icon, such as Chrome with --incognito.' },
  { title: 'AGZ Backup', desc: 'Export your groups to a .agz file and import them later with a preview, choosing which groups to bring back.' },
  { title: 'Full Customization', desc: 'Grid icons, accent-colored backgrounds, adjustable columns, and single or grid icon styles.' },
]

const HIGHLIGHTS = [
  { icon: Rocket, title: 'Launch All', desc: 'Open every app in a group at once, from Settings or the taskbar jump list.' },
  { icon: Shapes, title: 'Works with your apps', desc: 'Win32, UWP, PWA, Steam, and .lnk shortcuts, with taskbars on any edge of the screen.' },
  { icon: LayoutGrid, title: 'Looks the way you want', desc: 'Card or default layouts, grid icons, accent colors, and adjustable columns.' },
]
const HIGHLIGHT_TITLES = ['Launch All Toggle', 'UWP, PWA & Steam', 'Full Customization']
const MORE_FEATURES = FEATURES.filter(({ title }) => !HIGHLIGHT_TITLES.includes(title))

const LAYOUT_IMAGES = [
  [`${GH}/4129bc50-9bf6-4e26-9282-bd1d32461632`, 'AppGroup Default layout, header at bottom'],
  [`${GH}/85db9020-94ac-491b-b7e3-d18429db97b1`, 'AppGroup Default layout, header at top'],
  [`${GH}/f9f0cfb8-b5cd-4274-b498-0c61527511da`, 'AppGroup Card layout, header at bottom'],
  [`${GH}/b0afdd7f-4bfe-4c17-a031-f6721f86c020`, 'AppGroup Card layout, header at top'],
]

function SubHeading({ children }) {
  return <h3 className="text-[22px] font-semibold text-fg mb-8">{children}</h3>
}

function ImportSteps() {
  const steps = [
    <>
      Click ⋮ in the main window → <strong className={STRONG}>Import</strong> → choose{' '}
      <strong className={STRONG}>TaskbarGroups</strong>.
    </>,
    <>
      In the dialog, select the folder that contains <code className={`${CODE} break-all`}>config</code>, then click{' '}
      <strong className={STRONG}>Select Folder</strong>.
      <span className="flex flex-col gap-1 mt-2">
        <span>
          <strong className={STRONG}>TaskbarGroupsFluent:</strong> type{' '}
          <code className={`${CODE} break-all`}>%APPDATA%\Jack Schierbeck</code> into the address bar and press{' '}
          <strong className={STRONG}>Enter</strong>. Then click the <strong className={STRONG}>taskbar-groups</strong> folder.
        </span>
        <span>
          <strong className={STRONG}>TaskbarGroups:</strong> locate your TaskbarGroups folder.
        </span>
      </span>
    </>,
    "A preview shows all groups. Pick the ones you want to include and confirm. They're added to your existing groups.",
  ]

  return (
    <ol className="flex flex-col gap-2 list-none p-0 m-0">
      {steps.map((step, i) => (
        <li key={i} className={`flex gap-2 items-start ${DESC}`}>
          <span className="text-accent tabular-nums text-[13px] font-semibold shrink-0 min-w-[16px]">{i + 1}.</span>
          <span className="flex-1 min-w-0">{step}</span>
        </li>
      ))}
    </ol>
  )
}

const TABS = [
  { id: 'overview', label: 'Overview' },
  { id: 'customize', label: 'Customize' },
  { id: 'import', label: 'Import' },
]

export default function Features() {
  const [tab, setTab] = useState('overview')
  return (
    <section id="features" className={SECTION_PADDING}>
      <div className="max-w-[1100px] mx-auto">
        <Reveal>
          <div className="mb-10">
            <h2 className={SECTION_TITLE}>
              Group your apps.
              <br />
              Pin the group.
            </h2>
            <p className={SECTION_SUBTITLE}>
              AppGroup lets you organize, customize, and launch your Windows apps from taskbar-pinnable group shortcuts.
            </p>
          </div>
        </Reveal>

        <div className="mb-10">
          <Tabs ariaLabel="Feature categories" tabs={TABS} value={tab} onChange={setTab} />
        </div>

        <div key={tab}>
          {tab === 'overview' && (
            <>
              <Reveal>
                <div className="mb-12 max-w-[64ch]">
                  <h3 className="text-[22px] font-semibold text-fg mb-3">Why AppGroup?</h3>
                  <p className="text-[15px] text-fg-2 leading-[1.7]">
                    A crowded taskbar slows you down. Pin one group for work, one for games, and one for creative apps, then open the one you need from a single icon instead of hunting through a long row of icons. A group can also open all of its apps at once with Launch All.
                  </p>
                </div>
              </Reveal>
              <ul className="list-none grid grid-cols-3 gap-4 max-md:grid-cols-1 mb-10">
                {HIGHLIGHTS.map(({ icon: Icon, title, desc }) => (
                  <li key={title} className={`${CARD} p-6`}>
                    <span className="grid place-items-center size-11 rounded-[14px] bg-accent-soft text-accent mb-4">
                      <Icon size={22} aria-hidden />
                    </span>
                    <h4 className="text-[17px] font-semibold text-fg mb-2">{title}</h4>
                    <p className={DESC}>{desc}</p>
                  </li>
                ))}
              </ul>
              <Screenshots />
              <h4 className="text-[15px] font-semibold text-fg mb-2">And more</h4>
              <ul className="list-none grid grid-cols-2 gap-x-10 max-md:grid-cols-1">
                {MORE_FEATURES.map(({ title, desc }) => (
                  <li key={title} className="py-4 border-t border-line">
                    <h5 className="text-[15px] font-semibold text-fg mb-1">{title}</h5>
                    <p className={`${DESC} max-w-[56ch]`}>{desc}</p>
                  </li>
                ))}
              </ul>
            </>
          )}
          {tab === 'customize' && (
            <>
              <Reveal>
                <div className="mb-6">
                  <SubHeading>Group Customization</SubHeading>
                  <div className={`${CARD} overflow-hidden mb-6`}>
                    <div className="grid grid-cols-[1fr_auto] gap-6 items-center p-6 max-sm:grid-cols-1">
                      <div className="ps-0 md:ps-10">
                        <div className="flex items-center gap-2 mb-2">
                          <div className="text-[22px] font-semibold text-fg">Subgroups</div>
                        </div>
                        <p className={`${DESC} max-w-[420px]`}>
                          Add a group as an item inside another group. The nested group opens as its own popup, so you can organize apps in levels.
                        </p>
                      </div>
                      <img
                        src={`${GH}/90d80744-6a6e-4a99-8fe8-a5469e401f39`}
                        alt="An AppGroup popup with a subgroup opened inside a group"
                        className={`${MEDIA} max-sm:w-full`}
                        style={{ width: 500, maxWidth: '100%' }}
                      />
                    </div>
                  </div>

                  <div className="grid grid-cols-[0.9fr_1.1fr] gap-6 max-sm:grid-cols-1">
                    <div className={`${CARD} overflow-hidden`}>
                      <div className="p-6 pb-4">
                        <div className="flex items-center gap-2 mb-2">
                          <div className="text-[15px] font-semibold text-fg">System Tray</div>
                        </div>
                        <p className={DESC}>AppGroup can show groups in the system tray, not just as pinned icons on the taskbar.</p>
                      </div>
                      <div className="px-6 pb-6">
                        <img
                          src={`${GH}/8319d486-e1c5-470d-8b8e-1c49f4fb2f92`}
                          alt="AppGroup groups shown in the Windows system tray"
                          className={MEDIA}
                        />
                      </div>
                    </div>

                    <div className={`${CARD} overflow-hidden`}>
                      <div className="p-6 pb-4">
                        <div className="text-[15px] font-semibold text-fg mb-2">Card & Header Layouts</div>
                        <p className={DESC}>Choose the Card or Default layout, and place the group name header at the top or bottom.</p>
                      </div>
                      <div className="px-6 pb-6 grid grid-cols-2 gap-2">
                        {LAYOUT_IMAGES.map(([src, alt]) => (
                          <img key={alt} src={src} alt={alt} className="rounded-[14px] border border-line w-full" />
                        ))}
                      </div>
                    </div>
                  </div>
                </div>
              </Reveal>
            </>
          )}
          {tab === 'import' && (
            <>
              <Reveal>
                <div className="mb-8">
                  <SubHeading>Switching from TaskbarGroups?</SubHeading>
                  <div className={`${CARD} overflow-hidden mb-6`}>
                    <div className="grid grid-cols-[1fr_auto] gap-6 items-center p-6 max-sm:grid-cols-1">
                      <div className="px-0 md:px-10">
                        <div className="flex items-center gap-2 mb-2">
                          <div className="text-[22px] font-semibold text-fg">Import from TaskbarGroups</div>
                        </div>
                        <div className="p-0 md:p-0 flex flex-col justify-center">
                          <div className="mt-2">
                            <ImportSteps />
                            <p className="mt-4 text-[12px] text-fg-2 leading-[1.6] border-l-2 border-accent/50 pl-3">
                              <strong className={STRONG}>Note:</strong> The import automatically finds the{' '}
                              <code className={CODE}>config</code> folder. Don't select the <code className={CODE}>config</code> folder itself, since that isn't supported yet. Select its parent folder.
                            </p>
                          </div>
                        </div>
                      </div>
                      <video
                        src={`${GH}/ed518124-53a7-40c4-97cb-42d7ac331d63`}
                        autoPlay
                        loop
                        muted
                        playsInline
                        aria-label="Demo of importing groups from TaskbarGroups with a preview"
                        className={`${MEDIA} max-sm:w-full`}
                        style={{ width: 500, maxWidth: '100%' }}
                      />
                    </div>
                  </div>
                </div>
              </Reveal>
            </>
          )}
        </div>
      </div>
    </section>
  )
}