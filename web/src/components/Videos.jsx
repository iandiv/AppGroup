import { createContext, useContext, useEffect, useRef, useState } from 'react'
import { ChevronLeft, ChevronRight, ExternalLink, Play, X } from 'lucide-react'
import { PILL, PILL_OFF, PILL_ON, SECTION_PADDING, SECTION_SUBTITLE, SECTION_TITLE } from '../constants'
import Reveal from './Reveal'

// Videos by other creators that feature AppGroup. Add more here: { id: YouTube video id, title, by, lang, length, date? }.
export const VIDEOS = [
  { id: 'XmcVVNms8Kw', title: 'Create App Folders in Windows Taskbar - AppGroup', by: 'kilObit', lang: 'English', length: '6:29', date: 'Apr 2025' },
  { id: 'RkH6kI8OAPA', title: 'How to Create Folders on Windows 11 Taskbar (Clean Up Clutter!)', by: 'SamCux', lang: 'English', length: '6:52', date: 'Jun 2026' },
  { id: 'mWM_p3vLzS8', title: 'How to group taskbar icons, apps in Windows 11', by: 'TechNtech', lang: 'English', length: '2:25', date: 'Sep 2025' },
  { id: 'CJDNy2ocw3g', title: 'Windows 11 Taskbar Trick: Create Your Favorite Group Folders in Seconds!', by: 'NEXUS UI', lang: 'English', length: '2:12', date: 'Jul 2026' },
  { id: 'vxLWo5yNPdQ', title: 'How to Add Applications or Programs into Groups on the Windows Taskbar', by: 'OnlineComputerTips', lang: 'English', length: '3:44', date: 'Apr 2025' },
  { id: 'Xwa6XMI6mCY', title: 'How to Create App Folders in Windows Taskbar: Organize Your Apps with AppGroup', by: 'Arian Rahman', lang: 'English', length: '9:12' },
  { id: 'BHXiJhRkOIM', title: 'J’ai trouvé une appli géniale pour la barre des tâches Windows ! (App Group)', by: 'Mathys M', lang: 'Français', length: '8:07' },
  { id: '-SAsYzzz5_k', title: 'Crea Carpetas de Apps en la Barra de Tareas de Windows con AppGroup ¡Sin Complicaciones!', by: 'RAATECH', lang: 'Español', length: '6:26', date: 'Apr 2025' },
  { id: '0RFw3rawkWc', title: 'Cara Buat Folder Aplikasi di Taskbar Dengan App Group', by: 'Harry Shares', lang: 'Bahasa Indonesia', length: '6:43', date: 'Apr 2025' },
]
const LANGS = [...new Set(VIDEOS.map(({ lang }) => lang))]

// Pick one: 'grid' | 'theater' | 'carousel' | 'list' | 'bento' | 'shelvesLang' | 'shelvesLength'
// or a combo: 'featuredGrid' | 'filterGrid' | 'filterCarousel' | 'filterList'
export const LAYOUT = 'theater' // what the page used before

// The preview page cannot load YouTube images, so it draws coloured placeholders instead.
const PlaceholderCtx = createContext(false)
const HUES = [210, 265, 150, 25, 330, 185]
const hue = (id) => HUES[[...id].reduce((h, c) => (h * 31 + c.charCodeAt(0)) % 997, 0) % HUES.length]
const seconds = (len) => len.split(':').reduce((t, n) => t * 60 + Number(n), 0)

function Thumb({ video, big = false }) {
  const placeholder = useContext(PlaceholderCtx)
  return (
    <span className="relative block aspect-video bg-layer-2 overflow-hidden">
      {placeholder ? (
        <span className="absolute inset-0" style={{ background: `linear-gradient(135deg, hsl(${hue(video.id)} 70% 45%), hsl(${hue(video.id) + 40} 70% 30%))` }} />
      ) : (
        <img src={`https://img.youtube.com/vi/${video.id}/hqdefault.jpg`} alt="" loading="lazy" className="absolute inset-0 size-full object-cover" />
      )}
      <span className="absolute inset-0 grid place-items-center bg-black/20 transition-colors group-hover:bg-black/35">
        <span className={`grid place-items-center rounded-full bg-accent text-on-accent shadow-lg ${big ? 'size-16' : 'size-12'}`}>
          <Play size={big ? 26 : 20} fill="currentColor" aria-hidden />
        </span>
      </span>
      <span className="absolute bottom-2 right-2 rounded-[8px] bg-black/75 px-2 py-[2px] text-[12px] text-white tabular-nums">{video.length}</span>
    </span>
  )
}

const meta = ({ by, lang, date }) => (
  <span className="block text-[13px] text-fg-2">
    {by}
    <span className="text-fg-3"> · {lang}{date ? ` · ${date}` : ''}</span>
  </span>
)

const CARD_BTN = 'group w-full h-full text-left p-0 rounded-[20px] border border-line overflow-hidden cursor-pointer bg-layer/60 transition-colors hover:border-line-strong'

// Vertical card: thumbnail on top, text under it.
function Card({ video, onPlay, big = false, className = '' }) {
  return (
    <li className={className}>
      <button type="button" onClick={() => onPlay(video.id)} aria-label={`Play: ${video.title}, by ${video.by}`} className={`${CARD_BTN} flex flex-col`}>
        <Thumb video={video} big={big} />
        <span className="block p-4">
          <span className={`block font-semibold text-fg leading-[1.4] mb-2 ${big ? 'text-[clamp(16px,1.8vw,20px)]' : 'text-[14px]'}`}>{video.title}</span>
          {meta(video)}
        </span>
      </button>
    </li>
  )
}

// Horizontal row: small thumbnail on the left.
function Row({ video, onPlay, active = false }) {
  return (
    <li>
      <button
        type="button"
        onClick={() => onPlay(video.id)}
        aria-label={`Play: ${video.title}, by ${video.by}`}
        className={`group w-full text-left p-2 flex gap-3 items-center rounded-[14px] border cursor-pointer transition-colors ${
          active ? 'bg-accent-soft border-accent/40' : 'bg-transparent border-transparent hover:bg-fg/[0.06]'
        }`}
      >
        <span className="w-[140px] shrink-0 rounded-[10px] overflow-hidden max-sm:w-[110px]">
          <Thumb video={video} />
        </span>
        <span className="block min-w-0">
          <span className="block text-[14px] font-semibold text-fg leading-[1.35] mb-1">{video.title}</span>
          {meta(video)}
        </span>
      </button>
    </li>
  )
}

/* 1. Grid: three columns of equal cards. */
function Grid({ items, onPlay }) {
  return (
    <ul className="list-none grid grid-cols-3 gap-4 max-lg:grid-cols-2 max-sm:grid-cols-1">
      {items.map((v) => (
        <Card key={v.id} video={v} onPlay={onPlay} />
      ))}
    </ul>
  )
}

/* 2. Theater: a big player with a playlist beside it. Plays in place. */
function Theater({ items }) {
  const [id, setId] = useState(items[0]?.id)
  const [playing, setPlaying] = useState(false)
  const v = items.find((x) => x.id === id) ?? items[0]
  if (!v) return null
  const pick = (next) => {
    setId(next)
    setPlaying(false)
  }
  return (
    <div className="grid grid-cols-[1fr_340px] gap-6 items-start max-lg:grid-cols-1">
      <div>
        <div className="aspect-video rounded-[20px] overflow-hidden border border-line bg-black">
          {playing ? (
            <iframe
              src={`https://www.youtube-nocookie.com/embed/${v.id}?autoplay=1&rel=0`}
              title={v.title}
              allow="autoplay; encrypted-media; picture-in-picture; fullscreen"
              allowFullScreen
              className="size-full border-0"
            />
          ) : (
            <button type="button" onClick={() => setPlaying(true)} aria-label={`Play: ${v.title}`} className="group block size-full p-0 border-0 cursor-pointer bg-transparent">
              <Thumb video={v} big />
            </button>
          )}
        </div>
        <h3 className="text-[18px] font-semibold text-fg mt-4 mb-1">{v.title}</h3>
        {meta(v)}
      </div>
      <ul className="list-none flex flex-col gap-1 max-h-[480px] overflow-y-auto pr-1 max-lg:max-h-none">
        {items.map((x) => (
          <Row key={x.id} video={x} onPlay={pick} active={x.id === v.id} />
        ))}
      </ul>
    </div>
  )
}

/* 3. Carousel: one swipeable row with arrows. */
function Carousel({ items, onPlay }) {
  const rail = useRef(null)
  const scroll = (dir) => rail.current?.scrollBy({ left: dir * 340, behavior: 'smooth' })
  const arrow = 'grid place-items-center size-10 rounded-full border border-line bg-layer/60 text-fg cursor-pointer hover:bg-fg/[0.06]'
  return (
    <div>
      <ul ref={rail} tabIndex={0} aria-label="Videos, scroll sideways" className="list-none flex gap-4 overflow-x-auto snap-x snap-mandatory pb-4 -mx-1 px-1">
        {items.map((v) => (
          <Card key={v.id} video={v} onPlay={onPlay} className="snap-start shrink-0 w-[320px] max-sm:w-[82%]" />
        ))}
      </ul>
      <div className="flex gap-2 mt-2">
        <button type="button" aria-label="Previous videos" onClick={() => scroll(-1)} className={arrow}>
          <ChevronLeft size={18} aria-hidden />
        </button>
        <button type="button" aria-label="Next videos" onClick={() => scroll(1)} className={arrow}>
          <ChevronRight size={18} aria-hidden />
        </button>
      </div>
    </div>
  )
}

/* 4. List: compact rows in two columns. Fits the most videos in the least height. */
function List({ items, onPlay }) {
  return (
    <ul className="list-none grid grid-cols-2 gap-x-6 gap-y-1 max-md:grid-cols-1">
      {items.map((v) => (
        <Row key={v.id} video={v} onPlay={onPlay} />
      ))}
    </ul>
  )
}

/* 5. Bento: one big tile and the rest packed around it. */
function Bento({ items, onPlay }) {
  return (
    <ul className="list-none grid grid-cols-4 gap-4 grid-flow-dense max-lg:grid-cols-2 max-sm:grid-cols-1">
      {items.map((v, i) => (
        <Card key={v.id} video={v} onPlay={onPlay} big={i === 0} className={i === 0 ? 'col-span-2 row-span-2 max-sm:col-span-1 max-sm:row-span-1' : ''} />
      ))}
    </ul>
  )
}

/* 6 and 7. Shelves: a labelled row per group, like a streaming app. */
function Shelves({ groups, onPlay }) {
  return (
    <div className="flex flex-col gap-10">
      {groups.map(({ label, note, items }) =>
        items.length === 0 ? null : (
          <section key={label} aria-label={label}>
            <h3 className="text-[18px] font-semibold text-fg">{label}</h3>
            {note && <p className="text-[13px] text-fg-3 mb-4">{note}</p>}
            {!note && <div className="mb-4" />}
            <Carousel items={items} onPlay={onPlay} />
          </section>
        ),
      )}
    </div>
  )
}
function ShelvesLang({ items, onPlay }) {
  const english = items.filter((v) => v.lang === 'English')
  const other = items.filter((v) => v.lang !== 'English')
  return (
    <Shelves
      onPlay={onPlay}
      groups={[
        { label: 'In English', items: english },
        { label: 'In other languages', note: [...new Set(other.map((v) => v.lang))].join(', '), items: other },
      ]}
    />
  )
}
function ShelvesLength({ items, onPlay }) {
  const quick = items.filter((v) => seconds(v.length) < 240)
  const full = items.filter((v) => seconds(v.length) >= 240)
  return (
    <Shelves
      onPlay={onPlay}
      groups={[
        { label: 'Quick looks', note: 'Under 4 minutes', items: quick },
        { label: 'Full guides', note: '4 minutes and longer', items: full },
      ]}
    />
  )
}

/* Combos */
// 8. A wide featured video, then the rest in a grid.
function FeaturedGrid({ items, onPlay }) {
  const [f, ...rest] = items
  return (
    <div className="flex flex-col gap-4">
      <button
        type="button"
        onClick={() => onPlay(f.id)}
        aria-label={`Play: ${f.title}, by ${f.by}`}
        className={`${CARD_BTN} grid grid-cols-[1.5fr_1fr] max-md:grid-cols-1`}
      >
        <Thumb video={f} big />
        <span className="flex flex-col justify-center gap-3 p-8 max-sm:p-5">
          <span className="text-[12px] uppercase tracking-wide text-accent">Start here</span>
          <span className="text-[clamp(20px,2.4vw,28px)] font-semibold text-fg leading-[1.25]">{f.title}</span>
          {meta(f)}
        </span>
      </button>
      <Grid items={rest} onPlay={onPlay} />
    </div>
  )
}

// Filter chips by language over any layout.
function Filtered({ View, items, onPlay }) {
  const [lang, setLang] = useState('All')
  const shown = lang === 'All' ? items : items.filter((v) => v.lang === lang)
  return (
    <div>
      <div role="group" aria-label="Filter videos by language" className="flex flex-wrap gap-2 mb-6">
        {['All', ...LANGS].map((l) => (
          <button key={l} type="button" aria-pressed={lang === l} onClick={() => setLang(l)} className={`${PILL} ${lang === l ? PILL_ON : PILL_OFF}`}>
            {l}
            <span className={`ml-2 text-[12px] tabular-nums ${lang === l ? 'opacity-80' : 'text-fg-3'}`}>
              {l === 'All' ? items.length : items.filter((v) => v.lang === l).length}
            </span>
          </button>
        ))}
      </div>
      <View key={lang} items={shown} onPlay={onPlay} />
    </div>
  )
}
// 9. The grid with language chips (this is what the page used before).
function FilterGrid(props) {
  return <Filtered View={Grid} {...props} />
}
// 10. Chips over a swipeable row.
function FilterCarousel(props) {
  return <Filtered View={Carousel} {...props} />
}
// 11. Chips over compact rows.
function FilterList(props) {
  return <Filtered View={List} {...props} />
}

export const LAYOUTS = {
  grid: Grid,
  theater: Theater,
  carousel: Carousel,
  list: List,
  bento: Bento,
  shelvesLang: ShelvesLang,
  shelvesLength: ShelvesLength,
  featuredGrid: FeaturedGrid,
  filterGrid: FilterGrid,
  filterCarousel: FilterCarousel,
  filterList: FilterList,
}

export default function Videos({ layout = LAYOUT, placeholderThumbs = false }) {
  const [open, setOpen] = useState(null) // video id shown in the popup
  const dialog = useRef(null)
  const video = VIDEOS.find((v) => v.id === open)
  const View = LAYOUTS[layout] ?? Grid

  useEffect(() => {
    const d = dialog.current
    if (open && d && !d.open) d.showModal()
  }, [open])

  return (
    <PlaceholderCtx.Provider value={placeholderThumbs}>
      <section id="videos" className={SECTION_PADDING}>
        <div className="max-w-[1100px] mx-auto">
          <Reveal>
            <h2 className={`${SECTION_TITLE} mb-3`}>See it in action.</h2>
            <p className={`${SECTION_SUBTITLE} mb-8`}>
              Creators have made walkthroughs of AppGroup, from two-minute quick looks to full setup guides, in several languages.
            </p>
          </Reveal>

          <View items={VIDEOS} onPlay={setOpen} />
          <p className="mt-6 text-[13px] text-fg-3">These videos are made by other people. Details can differ from the latest AppGroup version.</p>
        </div>

        <dialog
          ref={dialog}
          onClose={() => setOpen(null)}
          onClick={(e) => e.target === dialog.current && dialog.current.close()}
          aria-label={video?.title ?? 'Video'}
          className="m-auto p-0 bg-transparent border-0 overflow-visible max-w-[94vw] backdrop:bg-black/75"
        >
          {video && (
            <div className="relative w-[min(94vw,960px)]">
              <div className="aspect-video rounded-[14px] overflow-hidden bg-black">
                <iframe
                  src={`https://www.youtube-nocookie.com/embed/${video.id}?autoplay=1&rel=0`}
                  title={video.title}
                  allow="autoplay; encrypted-media; picture-in-picture; fullscreen"
                  allowFullScreen
                  className="size-full border-0"
                />
              </div>
              <a
                href={`https://www.youtube.com/watch?v=${video.id}`}
                target="_blank"
                rel="noopener noreferrer"
                className="mt-3 inline-flex items-center gap-2 text-[13px] text-white no-underline hover:underline"
              >
                <ExternalLink size={14} aria-hidden /> Watch on YouTube
              </a>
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
      </section>
    </PlaceholderCtx.Provider>
  )
}