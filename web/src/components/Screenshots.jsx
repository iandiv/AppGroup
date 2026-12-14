import { createContext, useContext, useEffect, useRef, useState } from 'react'
import { ChevronLeft, ChevronRight, Minus, Square, X } from 'lucide-react'
import { PILL, PILL_OFF, PILL_ON } from '../constants'

const GH = 'https://github.com/user-attachments/assets'

// Real screenshots from the app. Add more here and they join every layout.
// pos is where cropped layouts keep the focus.
export const SHOTS = [
  { group: 'Drag & drop', title: 'Drag from the Start menu', desc: 'Drop programs straight into a group.', src: `${GH}/8621e83d-c947-40e6-9de5-dbba9329dcec`, alt: 'Dragging a program from the Windows Start Menu into an AppGroup group', pos: 'top' },
  { group: 'Groups', title: 'Subgroups', desc: 'Open groups inside groups.', src: `${GH}/90d80744-6a6e-4a99-8fe8-a5469e401f39`, alt: 'An AppGroup popup with a subgroup opened inside a group', pos: 'center' },
  { group: 'Drag & drop', title: 'Drag to the taskbar', desc: 'Pin a group by dragging its icon onto the taskbar.', src: `${GH}/b54ac465-929d-46d1-98c4-2681aaed5995`, alt: 'Dragging an AppGroup group icon onto the Windows taskbar to pin it', pos: 'bottom' },
  { group: 'Layouts', title: 'Card layout', desc: 'Header at the top.', src: `${GH}/b0afdd7f-4bfe-4c17-a031-f6721f86c020`, alt: 'AppGroup Card layout, header at top', pos: 'center' },
  { group: 'Groups', title: 'System tray', desc: 'Show groups in the tray, not only on the taskbar.', src: `${GH}/8319d486-e1c5-470d-8b8e-1c49f4fb2f92`, alt: 'AppGroup groups shown in the Windows system tray', pos: 'center' },
  { group: 'Drag & drop', title: 'Drag to the desktop', desc: 'Make a desktop shortcut for any group.', src: `${GH}/a8994310-76e4-44fd-ad1e-d8ff3e9f2521`, alt: 'Dragging an AppGroup group icon onto the Windows desktop to create a shortcut', pos: 'top' },
  { group: 'Layouts', title: 'Default layout', desc: 'Header at the top.', src: `${GH}/85db9020-94ac-491b-b7e3-d18429db97b1`, alt: 'AppGroup Default layout, header at top', pos: 'center' },
]
const GROUPS = [...new Set(SHOTS.map(({ group }) => group))]

// Pick one: 'wall' | 'grid' | 'carousel' | 'viewer' | 'bento' | 'story' | 'frames'
// or a combo: 'featuredWall' | 'filterWall' | 'filterGrid' | 'filterCarousel' | 'filterViewer'
export const LAYOUT = 'bento' // what the page used before

// The preview page cannot load GitHub images, so it draws placeholders instead.
const PlaceholderCtx = createContext(false)
const RATIOS = ['16 / 10', '4 / 3', '16 / 9', '3 / 2', '16 / 10', '16 / 9', '4 / 3']
const HUES = [210, 265, 150, 25, 330, 185, 45]

// natural: the image keeps its own shape. Otherwise it is cropped to fill its box.
function Img({ shot, natural = false, className = '' }) {
  const placeholder = useContext(PlaceholderCtx)
  const i = SHOTS.indexOf(shot)
  if (placeholder) {
    return (
      <span
        className={`grid place-items-center w-full text-[12px] text-white/80 ${natural ? '' : 'h-full'} ${className}`}
        style={{ aspectRatio: natural ? RATIOS[i % RATIOS.length] : undefined, background: `linear-gradient(135deg, hsl(${HUES[i % HUES.length]} 65% 42%), hsl(${HUES[i % HUES.length] + 40} 65% 28%))` }}
      >
        Screenshot
      </span>
    )
  }
  return natural ? (
    <img src={shot.src} alt={shot.alt} loading="lazy" className={`block w-full h-auto ${className}`} />
  ) : (
    <img src={shot.src} alt={shot.alt} loading="lazy" className={`block size-full object-cover ${className}`} style={{ objectPosition: shot.pos }} />
  )
}

const TILE = 'group block w-full text-left p-0 rounded-[20px] border border-line overflow-hidden cursor-pointer bg-layer/60 transition-colors hover:border-line-strong'

function Caption({ shot }) {
  return (
    <span className="block px-4 py-3 border-t border-line">
      <span className="block text-[14px] font-semibold text-fg">{shot.title}</span>
      <span className="block text-[13px] text-fg-2">{shot.desc}</span>
    </span>
  )
}

/* 1. Wall: staggered columns, every image keeps its own shape. */
function Wall({ items, onOpen }) {
  return (
    <ul className="list-none columns-3 gap-4 max-lg:columns-2 max-sm:columns-1">
      {items.map((s) => (
        <li key={s.src} className="mb-4 break-inside-avoid">
          <button type="button" onClick={() => onOpen(s.src)} aria-label={`${s.title}, open larger`} className={TILE}>
            <Img shot={s} natural />
            <Caption shot={s} />
          </button>
        </li>
      ))}
    </ul>
  )
}

/* 2. Grid: equal tiles, cropped to the same shape so the rows line up. */
function Grid({ items, onOpen }) {
  return (
    <ul className="list-none grid grid-cols-3 gap-4 max-lg:grid-cols-2 max-sm:grid-cols-1">
      {items.map((s) => (
        <li key={s.src}>
          <button type="button" onClick={() => onOpen(s.src)} aria-label={`${s.title}, open larger`} className={`${TILE} h-full`}>
            <span className="block aspect-[16/10] overflow-hidden">
              <Img shot={s} />
            </span>
            <Caption shot={s} />
          </button>
        </li>
      ))}
    </ul>
  )
}

/* 3. Carousel: one swipeable row with arrows. */
function Carousel({ items, onOpen }) {
  const rail = useRef(null)
  const scroll = (dir) => rail.current?.scrollBy({ left: dir * 380, behavior: 'smooth' })
  const arrow = 'grid place-items-center size-10 rounded-full border border-line bg-layer/60 text-fg cursor-pointer hover:bg-fg/[0.06]'
  return (
    <div>
      <ul ref={rail} tabIndex={0} aria-label="Screenshots, scroll sideways" className="list-none flex gap-4 overflow-x-auto snap-x snap-mandatory pb-4 -mx-1 px-1">
        {items.map((s) => (
          <li key={s.src} className="snap-start shrink-0 w-[360px] max-sm:w-[82%]">
            <button type="button" onClick={() => onOpen(s.src)} aria-label={`${s.title}, open larger`} className={`${TILE} h-full`}>
              <span className="block aspect-[16/10] overflow-hidden">
                <Img shot={s} />
              </span>
              <Caption shot={s} />
            </button>
          </li>
        ))}
      </ul>
      <div className="flex gap-2 mt-2">
        <button type="button" aria-label="Previous screenshots" onClick={() => scroll(-1)} className={arrow}>
          <ChevronLeft size={18} aria-hidden />
        </button>
        <button type="button" aria-label="Next screenshots" onClick={() => scroll(1)} className={arrow}>
          <ChevronRight size={18} aria-hidden />
        </button>
      </div>
    </div>
  )
}

/* 4. Viewer: one big image with a row of thumbnails to switch. */
function Viewer({ items, onOpen }) {
  const [i, setI] = useState(0)
  const s = items[Math.min(i, items.length - 1)]
  if (!s) return null
  return (
    <div>
      <button type="button" onClick={() => onOpen(s.src)} aria-label={`${s.title}, open larger`} className={`${TILE} mb-3`}>
        <span className="block bg-layer-2 max-h-[520px] overflow-hidden">
          <Img shot={s} natural className="max-h-[520px] object-contain mx-auto" />
        </span>
        <Caption shot={s} />
      </button>
      <ul role="tablist" aria-label="Choose a screenshot" className="list-none flex gap-2 overflow-x-auto pb-1">
        {items.map((x, n) => (
          <li key={x.src} className="shrink-0">
            <button
              type="button"
              role="tab"
              aria-selected={n === i}
              aria-label={x.title}
              onClick={() => setI(n)}
              className={`block w-[120px] aspect-[16/10] overflow-hidden rounded-[10px] border-2 p-0 cursor-pointer transition-opacity ${n === i ? 'border-accent' : 'border-transparent opacity-70 hover:opacity-100'}`}
            >
              <Img shot={x} />
            </button>
          </li>
        ))}
      </ul>
    </div>
  )
}

/* 5. Bento: one big tile, captions on top of the images. */
function Bento({ items, onOpen }) {
  return (
    <ul className="list-none grid grid-cols-4 auto-rows-[180px] gap-4 grid-flow-dense max-lg:grid-cols-2 max-sm:grid-cols-1">
      {items.map((s, i) => (
        <li key={s.src} className={i === 0 ? 'col-span-2 row-span-2 max-sm:col-span-1 max-sm:row-span-1' : i === 3 ? 'col-span-2 max-sm:col-span-1' : ''}>
          <button type="button" onClick={() => onOpen(s.src)} aria-label={`${s.title}, open larger`} className={`${TILE} relative h-full`}>
            <Img shot={s} />
            <span className="absolute inset-x-0 bottom-0 p-4 pt-10 bg-gradient-to-t from-black/75 to-transparent">
              <span className="block text-[14px] font-semibold text-white">{s.title}</span>
              <span className="block text-[12px] text-white/80">{s.desc}</span>
            </span>
          </button>
        </li>
      ))}
    </ul>
  )
}

/* 6. Story: image and text side by side, switching sides down the page. */
function Story({ items, onOpen }) {
  return (
    <ul className="list-none flex flex-col gap-10">
      {items.map((s, i) => (
        <li key={s.src} className={`grid grid-cols-[1.4fr_1fr] gap-10 items-center max-md:grid-cols-1 max-md:gap-4 ${i % 2 ? 'md:[&>*:first-child]:order-2' : ''}`}>
          <button type="button" onClick={() => onOpen(s.src)} aria-label={`${s.title}, open larger`} className={TILE}>
            <Img shot={s} natural />
          </button>
          <div>
            <h4 className="text-[22px] font-semibold text-fg mb-2">{s.title}</h4>
            <p className="text-[15px] text-fg-2 leading-[1.65]">{s.desc}</p>
          </div>
        </li>
      ))}
    </ul>
  )
}

/* 7. Frames: each screenshot inside a window, with a title bar. */
function Frames({ items, onOpen }) {
  return (
    <ul className="list-none grid grid-cols-2 gap-6 items-start max-md:grid-cols-1">
      {items.map((s) => (
        <li key={s.src} className="rounded-[14px] border border-line-strong overflow-hidden acrylic">
          <div className="flex items-center gap-2 h-9 px-3 border-b border-line text-[12px] text-fg-2">
            <span className="size-3 rounded-[4px] bg-accent" aria-hidden />
            <span className="truncate">{s.title}</span>
            <span className="ml-auto flex gap-3 text-fg-3" aria-hidden>
              <Minus size={12} />
              <Square size={11} />
              <X size={12} />
            </span>
          </div>
          <button type="button" onClick={() => onOpen(s.src)} aria-label={`${s.title}, open larger`} className="block w-full p-0 border-0 bg-transparent cursor-pointer">
            <Img shot={s} natural />
          </button>
        </li>
      ))}
    </ul>
  )
}

/* Combos */
// 8. One large screenshot first, then a wall of the rest.
function FeaturedWall({ items, onOpen }) {
  const [f, ...rest] = items
  if (!f) return null
  return (
    <div className="flex flex-col gap-4">
      <button type="button" onClick={() => onOpen(f.src)} aria-label={`${f.title}, open larger`} className={TILE}>
        <span className="block bg-layer-2 max-h-[460px] overflow-hidden">
          <Img shot={f} natural className="max-h-[460px] object-contain mx-auto" />
        </span>
        <Caption shot={f} />
      </button>
      <Wall items={rest} onOpen={onOpen} />
    </div>
  )
}

// Filter chips by group over any layout.
function Filtered({ View, items, onOpen }) {
  const [filter, setFilter] = useState('All')
  const shown = filter === 'All' ? items : items.filter((s) => s.group === filter)
  return (
    <div>
      <div role="group" aria-label="Filter screenshots" className="flex flex-wrap gap-2 mb-6">
        {['All', ...GROUPS].map((g) => (
          <button key={g} type="button" aria-pressed={filter === g} onClick={() => setFilter(g)} className={`${PILL} ${filter === g ? PILL_ON : PILL_OFF}`}>
            {g}
            <span className={`ml-2 text-[12px] tabular-nums ${filter === g ? 'opacity-80' : 'text-fg-3'}`}>
              {g === 'All' ? items.length : items.filter((s) => s.group === g).length}
            </span>
          </button>
        ))}
      </div>
      <View key={filter} items={shown} onOpen={onOpen} />
    </div>
  )
}
const FilterWall = (p) => <Filtered View={Wall} {...p} />
const FilterGrid = (p) => <Filtered View={Grid} {...p} />
const FilterCarousel = (p) => <Filtered View={Carousel} {...p} />
const FilterViewer = (p) => <Filtered View={Viewer} {...p} />

export const LAYOUTS = {
  wall: Wall,
  grid: Grid,
  carousel: Carousel,
  viewer: Viewer,
  bento: Bento,
  story: Story,
  frames: Frames,
  featuredWall: FeaturedWall,
  filterWall: FilterWall,
  filterGrid: FilterGrid,
  filterCarousel: FilterCarousel,
  filterViewer: FilterViewer,
}

export default function Screenshots({ layout = LAYOUT, placeholderImages = false }) {
  const [open, setOpen] = useState(null) // src of the screenshot shown large
  const dialog = useRef(null)
  const shot = SHOTS.find((s) => s.src === open)
  const View = LAYOUTS[layout] ?? Wall

  useEffect(() => {
    const d = dialog.current
    if (open && d && !d.open) d.showModal()
  }, [open])

  return (
    <PlaceholderCtx.Provider value={placeholderImages}>
      <div className="mb-12">
        <h4 className="text-[15px] font-semibold text-fg mb-4">Screenshots</h4>
        <View items={SHOTS} onOpen={setOpen} />

        <dialog
          ref={dialog}
          onClose={() => setOpen(null)}
          onClick={(e) => e.target === dialog.current && dialog.current.close()}
          aria-label={shot?.title ?? 'Screenshot'}
          className="m-auto p-0 bg-transparent border-0 max-w-[94vw] max-h-[94vh] overflow-visible backdrop:bg-black/70"
        >
          {shot && (
            <div className="relative">
              <img src={shot.src} alt={shot.alt} className="block max-w-[94vw] max-h-[82vh] rounded-[14px] border border-line" />
              <p className="mt-3 text-center text-[14px] text-white">
                <strong className="font-semibold">{shot.title}</strong>. {shot.desc}
              </p>
              <button
                type="button"
                onClick={() => dialog.current?.close()}
                aria-label="Close"
                className="absolute -top-3 -right-3 grid place-items-center size-9 rounded-full border border-line bg-layer text-fg cursor-pointer"
              >
                <X size={16} aria-hidden />
              </button>
            </div>
          )}
        </dialog>
      </div>
    </PlaceholderCtx.Provider>
  )
}