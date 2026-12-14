import { createContext, useContext, useEffect, useRef, useState } from 'react'
import { Check, ChevronLeft, ChevronRight, ChevronUp, Copy, Download, Keyboard, MousePointer2, X } from 'lucide-react'
import { AGX_EXTENSIONS, AGX_GUIDE_URL } from '../comparisonData'
import { BTN_LG, BTN_PRIMARY, BTN_SECONDARY, PILL, PILL_OFF, PILL_ON, RELEASES_LATEST_URL, SECTION_PADDING, SECTION_SUBTITLE, SECTION_TITLE } from '../constants'

// Outline glyphs that echo the Fluent (Segoe Fluent Icons) set the app uses for each extension.
const svg = { viewBox: '0 0 24 24', fill: 'none', stroke: 'currentColor', strokeWidth: 1.6, strokeLinecap: 'round', strokeLinejoin: 'round', 'aria-hidden': true }
function ListBoxIcon({ size = 18, className }) {
  return (
    <svg {...svg} width={size} height={size} className={className}>
      <rect x="3.5" y="3.5" width="17" height="17" rx="4" />
      <path d="M8 9h.01M8 12h.01M8 15h.01M11.5 9H16M11.5 12H16M11.5 15H16" />
    </svg>
  )
}
function BarIcon({ size = 18, className }) {
  return (
    <svg {...svg} width={size} height={size} className={className}>
      <rect x="4" y="10.5" width="16" height="3" rx="1.5" fill="currentColor" />
    </svg>
  )
}
function SeparatorIcon({ size = 18, className }) {
  return (
    <svg {...svg} width={size} height={size} className={className}>
      <rect x="4" y="10" width="5" height="5" rx="1" fill="currentColor" />
      <rect x="15" y="10" width="5" height="5" rx="1" fill="currentColor" />
    </svg>
  )
}

const GH = 'https://github.com/user-attachments/assets'

// img is a real screenshot from the AppGroup README; it is the preview for that extension.
export const EXTENSIONS = [
  { name: 'Folder Popup', icon: ListBoxIcon, short: 'Open folders as a popup', img: `${GH}/d2c878fe-b80d-40f5-a815-37fd9f1640d3`, alt: 'Folder Popup opening from the taskbar' },
  { name: 'Group Hotkeys', icon: Keyboard, short: 'Open a group with a global keyboard shortcut', img: `${GH}/f05a1e8a-e790-480a-96de-559b38c6ed3f`, alt: 'Group hotkey settings' },
  { name: 'Hover to Open', icon: MousePointer2, short: 'Open a group by hovering its taskbar or tray icon', img: `${GH}/60d0530c-80dd-4f15-a8b5-6fed138ba92a`, alt: 'Opening a group by hovering its taskbar icon' },
  { name: 'Nested Groups', icon: Copy, short: 'Open groups inside groups', img: `${GH}/c189b5b4-8b99-40f9-8f43-ca4122a9ef21`, alt: 'Opening nested groups from the taskbar' },
  { name: 'Running Indicator', icon: BarIcon, short: 'Shows a dot on popup items whose app is running', img: `${GH}/83c77b31-957f-4dcf-a4cd-735ee4d1247f`, alt: 'AppGroup popup with running indicator dots' },
  { name: 'Show on Tray', icon: ChevronUp, short: "Open and show a group's icon in the system tray", img: `${GH}/2edc34e3-a053-435a-903a-dd777861a64a`, alt: 'Show on Tray setting' },
  { name: 'Taskbar Separator', icon: SeparatorIcon, short: 'Adds a draggable blank shortcut you can pin as a separator', img: `${GH}/f5dd4eb7-e125-4139-9d15-9990b8f2fffd`, alt: 'Separator pinned on the taskbar' },
]
const LONG = Object.fromEntries(AGX_EXTENSIONS.map(({ name, text }) => [name, text]))

const PROMISES = [
  'Install only the extensions you want',
  'Each one updates on its own',
  'Third-party add-ons are supported',
  'Fault handling and safe mode',
]

// Pick one: 'masterDetail' | 'split' | 'chipsDetail' | 'grid' | 'carousel' | 'taskbar' | 'rows'
export const LAYOUT = 'chipsDetail'

// The preview page cannot load GitHub images, so it draws placeholders instead.
const PlaceholderCtx = createContext(false)
const HUES = [210, 265, 150, 25, 330, 185, 45]

function Shot({ ext, className = '' }) {
  const placeholder = useContext(PlaceholderCtx)
  const i = EXTENSIONS.indexOf(ext)
  if (placeholder) {
    return (
      <span
        className={`grid place-items-center w-full aspect-[16/10] text-[12px] text-white/80 ${className}`}
        style={{ background: `linear-gradient(135deg, hsl(${HUES[i % HUES.length]} 65% 42%), hsl(${HUES[i % HUES.length] + 40} 65% 28%))` }}
      >
        Preview
      </span>
    )
  }
  return <img src={ext.img} alt={ext.alt} loading="lazy" className={`block w-full h-auto ${className}`} />
}

function Tile({ icon: Icon, active = false, size = 40, iconSize = 20 }) {
  return (
    <span
      className={`grid place-items-center shrink-0 rounded-[10px] ${active ? 'bg-accent text-on-accent' : 'bg-accent-soft text-accent'}`}
      style={{ width: size, height: size }}
    >
      <Icon size={iconSize} aria-hidden />
    </span>
  )
}

function Badge() {
  return <span className="inline-block text-[13px] text-accent border border-accent/40 rounded-full px-3 py-[3px] mb-4">Only AppGroup has this</span>
}
function Intro() {
  return (
    <div>
      <Badge />
      <h2 className={SECTION_TITLE}>Add what your taskbar is missing.</h2>
      <p className={SECTION_SUBTITLE}>
        AGX is AppGroup's extension platform. Hover to open, nested groups, live folders, running indicators and more are one install away, and none of the other apps in the comparison have anything like it.
      </p>
    </div>
  )
}
function Promises() {
  return (
    <ul className="list-none flex flex-col gap-2">
      {PROMISES.map((text) => (
        <li key={text} className="flex items-center gap-3 text-[15px] text-fg">
          <span className="grid place-items-center size-6 rounded-full bg-accent-soft text-accent shrink-0">
            <Check size={14} aria-hidden />
          </span>
          {text}
        </li>
      ))}
    </ul>
  )
}
function Ctas() {
  return (
    <div className="flex flex-wrap gap-3">
      <a href={RELEASES_LATEST_URL} target="_blank" rel="noopener noreferrer" className={`${BTN_PRIMARY} ${BTN_LG}`}>
        <Download size={18} /> Download AppGroup
      </a>
      <a href={AGX_GUIDE_URL} target="_blank" rel="noopener noreferrer" className={`${BTN_SECONDARY} ${BTN_LG} font-normal`}>
        Read the AGX guide
      </a>
    </div>
  )
}

// The preview image with the extension's name and descriptions under it.
function Detail({ ext, wide = false }) {
  return (
    <div className={`acrylic border border-line rounded-[20px] overflow-hidden ${wide ? 'grid grid-cols-[1.2fr_1fr] max-md:grid-cols-1' : ''}`}>
      <div className={`bg-layer-2 ${wide ? '' : 'border-b border-line'}`}>
        <Shot ext={ext} />
      </div>
      <div className="p-6 flex flex-col justify-center">
        <div className="flex items-center gap-3 mb-3">
          <Tile icon={ext.icon} />
          <h3 className="text-[20px] font-semibold text-fg">
            {ext.name} <span className="font-normal text-[12px] text-fg-3">v1.0.0</span>
          </h3>
        </div>
        <p className="text-[15px] text-fg leading-[1.55] mb-2">{ext.short}.</p>
        <p className="text-[14px] text-fg-2 leading-[1.65]">{LONG[ext.name]}</p>
      </div>
    </div>
  )
}

function Row({ ext, active, onPick, children }) {
  return (
    <button
      type="button"
      aria-pressed={active}
      onClick={() => onPick(ext.name)}
      className={`w-full flex items-start gap-3 px-3 py-3 rounded-[14px] border text-left cursor-pointer transition-colors ${active ? 'bg-accent-soft border-accent/40' : 'bg-transparent border-transparent hover:bg-fg/[0.06]'
        }`}
    >
      <Tile icon={ext.icon} size={36} iconSize={18} active={active} />
      <span className="min-w-0">
        <span className="block text-[15px] font-semibold text-fg">
          {ext.name} <span className="font-normal text-[12px] text-fg-3">v1.0.0</span>
        </span>
        <span className="block text-[13px] text-fg-2">{ext.short}</span>
        {children}
      </span>
    </button>
  )
}

function useSelected() {
  const [name, setName] = useState(EXTENSIONS[0].name)
  return [EXTENSIONS.find((e) => e.name === name), setName]
}

/* 1. Master-detail: the list on the left, a big preview of the chosen extension on the right. */
function MasterDetail() {
  const [ext, pick] = useSelected()
  return (
    <>
      <div className="grid grid-cols-[1fr_auto] gap-x-16 gap-y-8 items-end mb-10 max-lg:grid-cols-1">
        <Intro />
        <div className="flex flex-col gap-6">
          <Promises />
          <Ctas />
        </div>
      </div>
      <div className="grid grid-cols-[700px_1fr] gap-6 items-start max-lg:grid-cols-1">
        <ul className="list-none flex flex-col gap-1 acrylic border border-line rounded-[20px] p-2">
          {EXTENSIONS.map((e) => (
            <li key={e.name}>
              <Row ext={e} active={e.name === ext.name} onPick={pick} />
            </li>
          ))}
        </ul>
        <div aria-live="polite">
          <Detail ext={ext} />
        </div>
      </div>
    </>
  )
}

/* 2. Split: the pitch stays on the left while the list, with a preview inside the open row, scrolls on the right. */
function Split() {
  const [ext, pick] = useSelected()
  return (
    <div className="grid grid-cols-[minmax(0,520px)_1fr] gap-16 items-start max-lg:grid-cols-1 max-lg:gap-10">
      <div className="flex flex-col gap-8 lg:sticky lg:top-[calc(var(--nav-h)+var(--nav-gap)+24px)]">
        <Intro />
        <Promises />
        <Ctas />
      </div>
      <ul className="list-none flex flex-col gap-1 acrylic border border-line rounded-[20px] p-2">
        {EXTENSIONS.map((e) => (
          <li key={e.name}>
            <Row ext={e} active={e.name === ext.name} onPick={pick}>
              {e.name === ext.name && (
                <span className="block mt-3">
                  <span className="block rounded-[10px] overflow-hidden border border-line mb-3">
                    <Shot ext={e} />
                  </span>
                  <span className="block text-[13.5px] text-fg-2 leading-[1.65]">{LONG[e.name]}</span>
                </span>
              )}
            </Row>
          </li>
        ))}
      </ul>
    </div>
  )
}

/* 3. Chips + detail: pill tabs across the top, one wide preview card under them. */
function ChipsDetail() {
  const [ext, pick] = useSelected()
  return (
    <>
      <div className="max-w-[720px] mb-8">
        <Intro />
      </div>
      <div role="group" aria-label="Choose an extension" className="flex flex-wrap gap-2 mb-5">
        {EXTENSIONS.map((e) => {
          const Icon = e.icon
          const active = e.name === ext.name
          return (
            <button key={e.name} type="button" aria-pressed={active} onClick={() => pick(e.name)} className={`${PILL} ${active ? PILL_ON : PILL_OFF} inline-flex items-center gap-2`}>
              <Icon size={16} aria-hidden /> {e.name}
            </button>
          )
        })}
      </div>
      <div aria-live="polite">
        <Detail ext={ext} wide />
      </div>
      <div className="grid grid-cols-[1fr_auto] gap-8 items-center mt-8 max-md:grid-cols-1">
        <Promises />
        <Ctas />
      </div>
    </>
  )
}

/* 4. Grid: a card per extension with its preview. Click one for the full description. */
function Grid() {
  const [open, setOpen] = useState(null)
  const dialog = useRef(null)
  const ext = EXTENSIONS.find((e) => e.name === open)
  useEffect(() => {
    const d = dialog.current
    if (open && d && !d.open) d.showModal()
  }, [open])
  return (
    <>
      <div className="grid grid-cols-[1fr_auto] gap-x-16 gap-y-8 items-end mb-10 max-lg:grid-cols-1">
        <Intro />
        <Ctas />
      </div>
      <ul className="list-none grid grid-cols-4 gap-4 max-lg:grid-cols-2 max-sm:grid-cols-1 mb-10">
        {EXTENSIONS.map((e) => (
          <li key={e.name}>
            <button
              type="button"
              onClick={() => setOpen(e.name)}
              aria-label={`${e.name}, read more`}
              className="group w-full h-full text-left p-0 rounded-[20px] border border-line overflow-hidden cursor-pointer bg-layer/60 hover:border-line-strong transition-colors flex flex-col"
            >
              <span className="block aspect-[16/10] overflow-hidden bg-layer-2">
                <Shot ext={e} className="h-full object-cover" />
              </span>
              <span className="flex items-start gap-3 p-4">
                <Tile icon={e.icon} size={32} iconSize={16} />
                <span>
                  <span className="block text-[14px] font-semibold text-fg">{e.name}</span>
                  <span className="block text-[13px] text-fg-2">{e.short}</span>
                </span>
              </span>
            </button>
          </li>
        ))}
      </ul>
      <Promises />
      <dialog
        ref={dialog}
        onClose={() => setOpen(null)}
        onClick={(x) => x.target === dialog.current && dialog.current.close()}
        aria-label={ext?.name ?? 'Extension'}
        className="m-auto p-0 bg-transparent border-0 overflow-visible w-[min(94vw,560px)] backdrop:bg-black/70"
      >
        {ext && (
          <div className="relative">
            <Detail ext={ext} />
            <button type="button" onClick={() => dialog.current?.close()} aria-label="Close" className="absolute -top-3 -right-3 grid place-items-center size-9 rounded-full border border-line bg-layer text-fg cursor-pointer">
              <X size={16} aria-hidden />
            </button>
          </div>
        )}
      </dialog>
    </>
  )
}

/* 5. Carousel: preview cards in one swipeable row. */
function Carousel() {
  const rail = useRef(null)
  const scroll = (dir) => rail.current?.scrollBy({ left: dir * 360, behavior: 'smooth' })
  const arrow = 'grid place-items-center size-10 rounded-full border border-line bg-layer/60 text-fg cursor-pointer hover:bg-fg/[0.06]'
  return (
    <>
      <div className="grid grid-cols-[1fr_auto] gap-x-16 gap-y-8 items-end mb-10 max-lg:grid-cols-1">
        <Intro />
        <Promises />
      </div>
      <ul ref={rail} tabIndex={0} aria-label="Extensions, scroll sideways" className="list-none flex gap-4 overflow-x-auto snap-x snap-mandatory pb-4 -mx-1 px-1">
        {EXTENSIONS.map((e) => (
          <li key={e.name} className="snap-start shrink-0 w-[340px] max-sm:w-[82%] acrylic border border-line rounded-[20px] overflow-hidden">
            <div className="bg-layer-2 border-b border-line">
              <Shot ext={e} />
            </div>
            <div className="p-5">
              <div className="flex items-center gap-3 mb-2">
                <Tile icon={e.icon} size={32} iconSize={16} />
                <span className="text-[15px] font-semibold text-fg">{e.name}</span>
              </div>
              <p className="text-[13.5px] text-fg-2 leading-[1.6]">{LONG[e.name]}</p>
            </div>
          </li>
        ))}
      </ul>
      <div className="flex flex-wrap items-center justify-between gap-4 mt-2">
        <div className="flex gap-2">
          <button type="button" aria-label="Previous extensions" onClick={() => scroll(-1)} className={arrow}>
            <ChevronLeft size={18} aria-hidden />
          </button>
          <button type="button" aria-label="Next extensions" onClick={() => scroll(1)} className={arrow}>
            <ChevronRight size={18} aria-hidden />
          </button>
        </div>
        <Ctas />
      </div>
    </>
  )
}

/* 6. Taskbar: a mock taskbar of extension icons. Pick one and its popup opens above it, like the app. */
function Taskbar() {
  const [ext, pick] = useSelected()
  return (
    <>
      <div className="grid grid-cols-[1fr_auto] gap-x-16 gap-y-8 items-end mb-10 max-lg:grid-cols-1">
        <Intro />
        <div className="flex flex-col gap-6">
          <Promises />
          <Ctas />
        </div>
      </div>
      <div
        className="rounded-[20px] border border-line-strong overflow-hidden flex flex-col"
        style={{ background: 'linear-gradient(135deg, color-mix(in srgb, var(--accent) 65%, #14245c), color-mix(in srgb, #8b5cf6 60%, var(--bg)))' }}
      >
        <div className="grid place-items-center p-6 max-sm:p-4 min-h-[380px]" aria-live="polite">
          <div className="acrylic border border-line rounded-[20px] overflow-hidden w-[min(100%,460px)]">
            <Shot ext={ext} />
            <div className="p-4">
              <div className="flex items-center gap-3 mb-1">
                <Tile icon={ext.icon} size={32} iconSize={16} />
                <span className="text-[15px] font-semibold text-fg">{ext.name}</span>
              </div>
              <p className="text-[13px] text-fg-2 leading-[1.6]">{ext.short}.</p>
            </div>
          </div>
        </div>
        <div className="acrylic border-t border-line px-4 py-2 flex items-center justify-center gap-1 flex-wrap">
          {EXTENSIONS.map((e) => {
            const Icon = e.icon
            const active = e.name === ext.name
            return (
              <button
                key={e.name}
                type="button"
                aria-pressed={active}
                aria-label={e.name}
                title={e.name}
                onClick={() => pick(e.name)}
                className={`relative grid place-items-center size-11 rounded-[10px] border-0 cursor-pointer transition-colors ${active ? 'bg-fg/[0.12] text-fg' : 'bg-transparent text-fg-2 hover:bg-fg/[0.08]'}`}
              >
                <Icon size={20} aria-hidden />
                {active && <span className="absolute bottom-[3px] h-[3px] w-4 rounded-full bg-accent" aria-hidden />}
              </button>
            )
          })}
        </div>
      </div>
    </>
  )
}

/* 7. Rows: one extension per row, preview and text side by side, switching sides. */
function Rows() {
  return (
    <>
      <div className="grid grid-cols-[1fr_auto] gap-x-16 gap-y-8 items-end mb-12 max-lg:grid-cols-1">
        <Intro />
        <Ctas />
      </div>
      <ul className="list-none flex flex-col gap-12 mb-12">
        {EXTENSIONS.map((e, i) => (
          <li key={e.name} className={`grid grid-cols-[1.2fr_1fr] gap-10 items-center max-md:grid-cols-1 max-md:gap-4 ${i % 2 ? 'md:[&>*:first-child]:order-2' : ''}`}>
            <div className="rounded-[20px] border border-line overflow-hidden bg-layer-2">
              <Shot ext={e} />
            </div>
            <div>
              <Tile icon={e.icon} size={44} iconSize={22} />
              <h3 className="text-[22px] font-semibold text-fg mt-4 mb-2">
                {e.name} <span className="font-normal text-[12px] text-fg-3">v1.0.0</span>
              </h3>
              <p className="text-[15px] text-fg-2 leading-[1.65]">{LONG[e.name]}</p>
            </div>
          </li>
        ))}
      </ul>
      <Promises />
    </>
  )
}

export const LAYOUTS = { masterDetail: MasterDetail, split: Split, chipsDetail: ChipsDetail, grid: Grid, carousel: Carousel, taskbar: Taskbar, rows: Rows }

export default function Agx({ layout = LAYOUT, placeholderImages = false }) {
  const View = LAYOUTS[layout] ?? MasterDetail
  return (
    <PlaceholderCtx.Provider value={placeholderImages}>
      <section id="extensions" className={SECTION_PADDING}>
        <div className="max-w-[1100px] mx-auto">
          <View />
        </div>
      </section>
    </PlaceholderCtx.Provider>
  )
}