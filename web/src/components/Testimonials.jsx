import { useRef, useState } from 'react'
import { ChevronLeft, ChevronRight, ExternalLink } from 'lucide-react'
import { KOFI_TIP_URL, PILL, PILL_OFF, PILL_ON, SECTION_PADDING, SECTION_TITLE } from '../constants'

// Real, public comments only: Ko-fi supporter messages and GitHub issues. Quotes are verbatim.
// Each entry: { text, name, source, href }. Add more here; nothing renders while the list is empty.
const KOFI = 'https://ko-fi.com/iandiv'
const GH = 'https://github.com/iandiv/AppGroup/issues/'
export const QUOTES = [
  { text: 'You made my Windows 11 work again like it should.', name: 'Pmeter', source: 'Ko-fi', href: KOFI },
  { text: 'Definitely worth checking out and supporting.', name: 'u/_UA_', source: 'Reddit', href: 'https://www.reddit.com/r/Windows11/comments/1k8zs2q/appgroup_a_good_solution_to_those_who_want_to/' },
  { text: 'I gave it a quick test and it works great.', name: 'UndeadKitten', source: 'GitHub', href: GH + '50' },
  { text: 'it makes Windows 11 much more usable and my desktop clean.', name: 'Giuseppe C.', source: 'Ko-fi', href: KOFI },
  { text: 'This app is really excellent, thanks man.', name: 'mdx079', source: 'Reddit', href: 'https://www.reddit.com/r/foss/comments/1coeh87/comment/n3ayn8n/' },
  { text: 'simple but useful open-source utility', name: 'Techno360', source: 'Blog', href: 'https://techno360.in/app-group-windows-11-taskbar-organizer/amp/' },
  { text: 'Literally something I’m looking for right now!', name: 'EpisodeAnon27', source: 'YouTube', href: 'https://www.youtube.com/watch?v=XmcVVNms8Kw&lc=UgzK6cBe0tWdqOXjwUB4AaABAg' },
  { text: 'the icon groups are finally back', name: 'redba', source: 'Ko-fi', href: KOFI },
  { text: '4th one I’ve tried, works great.', name: 'BuschyX', source: 'GitHub', href: 'https://github.com/tjackenpacken/taskbar-groups/issues/317' },
  { text: 'version 1.5 works fine now, and it’s far better than earlier versions!', name: 'RoundHog', source: 'GitHub', href: GH + '81' },
  { text: 'This tool solves a very unique issue', name: 'demolishuntube', source: 'YouTube', href: 'https://www.youtube.com/watch?v=XmcVVNms8Kw&lc=UgxXEYqNcKfFWzkycKd4AaABAg' },
  { text: 'I wanted to wholeheartedly thank you for this awesome program!', name: 'adrianolszewski', source: 'GitHub', href: GH + '92' },
  { text: 'that’s a great video for a great app!', name: 'Marcells44', source: 'YouTube', href: 'https://www.youtube.com/watch?v=RkH6kI8OAPA' },
  { text: 'a fantastic project', name: 'DiMOSTov', source: 'GitHub', href: GH + '67' },
  { text: 'Great, I tested it and it really does get better.', name: 'xaviersoares', source: 'GitHub', href: GH + '43' },
  { text: 'Thank you for this project, it’s exactly what I need.', name: 'Mahantor', source: 'GitHub', href: GH + '29' },
  { text: 'has provided me with a lot of convenience.', name: 'FIPABCS', source: 'GitHub', href: GH + '40' },
  { text: 'looking for this for a long time thx!', name: 'igyysdaddy191', source: 'YouTube', href: 'https://www.youtube.com/watch?v=XmcVVNms8Kw&lc=Ugxg1iXZ9oL_QyCkgdx4AaABAg' },
  { text: 'Thanks for creating this tool!', name: 'mian196', source: 'GitHub', href: GH + '32' },
]

const PLATFORM_COLOR = { Reddit: '#ff4500', GitHub: '#8b949e', YouTube: '#ff2d2d', 'Ko-fi': '#29abe0', Blog: '#a78bfa' }
const AVATAR_COLORS = ['#4f8ef7', '#7c4fff', '#34d97b', '#f7914f', '#e0589b', '#16a6b6']

// Pick one: 'wall' | 'featured' | 'carousel' | 'spotlight' | 'thread' | 'bento' | 'marquee' | 'split'
// or a combo: 'featuredCarousel' | 'spotlightMarquee' | 'filterWall'
// newer: 'editorial' | 'byPlatform' | 'strip' | 'filterThread' | 'filterCarousel' | 'spotlightWall'
export const LAYOUT = 'filterWall'

function initial(name) {
  return (name.replace(/^u\//, '').match(/[A-Za-z0-9]/)?.[0] ?? '?').toUpperCase()
}
function avatarColor(name) {
  let h = 0
  for (const ch of name) h = (h * 31 + ch.charCodeAt(0)) % 997
  return AVATAR_COLORS[h % AVATAR_COLORS.length]
}

function Avatar({ name, size = 40 }) {
  return (
    <span
      aria-hidden
      className="grid place-items-center rounded-full font-semibold text-white shrink-0"
      style={{ width: size, height: size, fontSize: size * 0.4, background: avatarColor(name) }}
    >
      {initial(name)}
    </span>
  )
}

function Who({ name, source, size }) {
  return (
    <div className="flex items-center gap-3 min-w-0">
      <Avatar name={name} size={size} />
      <div className="min-w-0">
        <div className="text-[14px] font-semibold text-fg truncate">{name}</div>
        <div className="flex items-center gap-[6px] text-[12px] text-fg-3">
          <span className="size-[7px] rounded-full shrink-0" style={{ background: PLATFORM_COLOR[source] ?? 'var(--fg-3)' }} aria-hidden />
          {source}
        </div>
      </div>
    </div>
  )
}

function Source({ href, decorative }) {
  return (
    <a
      href={href}
      tabIndex={decorative ? -1 : undefined}
      target="_blank"
      rel="noopener noreferrer"
      className="mt-4 pt-3 border-t border-line flex items-center gap-2 text-[12px] text-fg-3 no-underline hover:text-fg transition-colors"
    >
      <ExternalLink size={13} aria-hidden /> View original comment
    </a>
  )
}

// size: 'sm' | 'md' | 'lg'
function Comment({ text, name, source, href, size = 'md', className = '', decorative = false }) {
  const textCls = { sm: 'text-[14px]', md: 'text-[15px]', lg: 'text-[clamp(20px,2.4vw,26px)] leading-[1.4]' }[size]
  return (
    <li aria-hidden={decorative || undefined} className={`acrylic border border-line rounded-[20px] ${size === 'lg' ? 'p-8 max-sm:p-6' : 'p-5'} flex flex-col ${className}`}>
      <div className="mb-3">
        <Who name={name} source={source} size={size === 'lg' ? 48 : 40} />
      </div>
      <blockquote className={`${textCls} text-fg leading-[1.6] flex-1`}>“{text}”</blockquote>
      <Source href={href} decorative={decorative} />
    </li>
  )
}

const PLATFORMS = [...new Set(QUOTES.map(({ source }) => source))]

/* 1. Wall: staggered columns, every comment the same weight. */
function Wall({ items = QUOTES }) {
  return (
    <ul className="list-none columns-3 gap-4 max-lg:columns-2 max-md:columns-1">
      {items.map((q) => (
        <Comment key={q.name} {...q} className="mb-4 break-inside-avoid" />
      ))}
    </ul>
  )
}

/* 2. Featured: two big quotes on top, the rest as a compact grid. */
function FeaturedPair({ items }) {
  return (
    <ul className="list-none grid grid-cols-2 gap-4 max-md:grid-cols-1">
      {items.map((q) => (
        <Comment key={q.name} {...q} size="lg" />
      ))}
    </ul>
  )
}
function Featured() {
  const rest = QUOTES.slice(2)
  return (
    <div className="flex flex-col gap-4">
      <FeaturedPair items={QUOTES.slice(0, 2)} />
      <ul className="list-none grid grid-cols-4 gap-4 max-lg:grid-cols-2 max-md:grid-cols-1">
        {rest.map((q) => (
          <Comment key={q.name} {...q} size="sm" />
        ))}
      </ul>
    </div>
  )
}

/* 3. Carousel: one swipeable row with arrow buttons. */
function Carousel({ items = QUOTES }) {
  const rail = useRef(null)
  const scroll = (dir) => rail.current?.scrollBy({ left: dir * 340, behavior: 'smooth' })
  const arrow = 'grid place-items-center size-10 rounded-full border border-line bg-layer/60 text-fg cursor-pointer hover:bg-fg/[0.06]'
  return (
    <div>
      <ul
        ref={rail}
        tabIndex={0}
        aria-label="Comments, scroll sideways"
        className="list-none flex gap-4 overflow-x-auto snap-x snap-mandatory pb-4 -mx-1 px-1"
      >
        {items.map((q) => (
          <Comment key={q.name} {...q} className="snap-start shrink-0 w-[320px] max-sm:w-[82%]" />
        ))}
      </ul>
      <div className="flex gap-2 mt-2">
        <button type="button" aria-label="Previous comments" onClick={() => scroll(-1)} className={arrow}>
          <ChevronLeft size={18} aria-hidden />
        </button>
        <button type="button" aria-label="Next comments" onClick={() => scroll(1)} className={arrow}>
          <ChevronRight size={18} aria-hidden />
        </button>
      </div>
    </div>
  )
}

/* 4. Spotlight: one large quote at a time, picked from a row of avatars. */
function Spotlight({ items = QUOTES }) {
  const [i, setI] = useState(0)
  const q = items[i]
  return (
    <div className="acrylic border border-line rounded-[20px] p-10 max-sm:p-6 text-center">
      <blockquote aria-live="polite" className="text-[clamp(22px,3.2vw,34px)] font-semibold text-fg leading-[1.3] max-w-[30ch] mx-auto mb-8">
        “{q.text}”
      </blockquote>
      <div className="flex justify-center mb-3">
        <Who name={q.name} source={q.source} size={44} />
      </div>
      <a href={q.href} target="_blank" rel="noopener noreferrer" className="inline-flex items-center gap-2 text-[12px] text-fg-3 no-underline hover:text-fg">
        <ExternalLink size={13} aria-hidden /> View original comment
      </a>
      <div role="tablist" aria-label="Choose a comment" className="flex flex-wrap justify-center gap-2 mt-8">
        {items.map(({ name }, n) => (
          <button
            key={name}
            type="button"
            role="tab"
            aria-selected={n === i}
            aria-label={`Comment by ${name}`}
            onClick={() => setI(n)}
            className={`rounded-full p-[3px] border-2 bg-transparent cursor-pointer transition-colors ${n === i ? 'border-accent' : 'border-transparent opacity-70 hover:opacity-100'}`}
          >
            <Avatar name={name} size={34} />
          </button>
        ))}
      </div>
    </div>
  )
}

/* 5. Thread: one column that reads like a comment section. */
function Thread({ items = QUOTES }) {
  return (
    <ul className="list-none max-w-[720px] flex flex-col gap-5">
      {items.map(({ text, name, source, href }) => (
        <li key={name} className="flex gap-3">
          <Avatar name={name} size={40} />
          <div className="min-w-0 flex-1">
            <div className="rounded-[14px] bg-layer-2 px-4 py-3">
              <div className="flex items-center gap-2 mb-1">
                <span className="text-[14px] font-semibold text-fg">{name}</span>
                <span className="size-[7px] rounded-full" style={{ background: PLATFORM_COLOR[source] ?? 'var(--fg-3)' }} aria-hidden />
                <span className="text-[12px] text-fg-3">{source}</span>
              </div>
              <p className="text-[15px] text-fg leading-[1.6]">“{text}”</p>
            </div>
            <a href={href} target="_blank" rel="noopener noreferrer" className="inline-flex items-center gap-1 mt-1 ml-2 text-[12px] text-fg-3 no-underline hover:text-fg">
              <ExternalLink size={12} aria-hidden /> View original
            </a>
          </div>
        </li>
      ))}
    </ul>
  )
}

/* 6. Bento: one big tile and a mix of sizes, packed tightly. */
function Bento() {
  const BIG = new Set([0])
  const WIDE = new Set([4, 7])
  return (
    <ul className="list-none grid grid-cols-4 gap-4 grid-flow-dense max-lg:grid-cols-2 max-md:grid-cols-1">
      {QUOTES.map((q, n) => (
        <Comment
          key={q.name}
          {...q}
          size={BIG.has(n) ? 'lg' : 'sm'}
          className={BIG.has(n) ? 'col-span-2 row-span-2 max-md:col-span-1 max-md:row-span-1' : WIDE.has(n) ? 'col-span-2 max-md:col-span-1' : ''}
        />
      ))}
    </ul>
  )
}

/* 7. Marquee: two rows drifting in opposite directions. Pauses on hover; still and scrollable with reduced motion. */
function MarqueeRow({ items, reverse }) {
  return (
    <div className="marquee overflow-hidden max-w-full">
      <ul className={`marquee-track list-none flex gap-4 w-max ${reverse ? 'marquee-reverse' : ''}`} aria-label="Comments">
        {items.map((q) => (
          <Comment key={q.name} {...q} size="sm" className="w-[300px] shrink-0" />
        ))}
        {items.map((q) => (
          <Comment key={`${q.name}-copy`} {...q} size="sm" decorative className="w-[300px] shrink-0 marquee-copy" />
        ))}
      </ul>
    </div>
  )
}
function Marquee({ items = QUOTES }) {
  const half = Math.ceil(items.length / 2)
  return (
    <div className="flex flex-col gap-4">
      <MarqueeRow items={items.slice(0, half)} />
      <MarqueeRow items={items.slice(half)} reverse />
    </div>
  )
}

/* 8. Split: a sticky summary on the left, the thread on the right. */
function Split() {
  return (
    <div className="grid grid-cols-[280px_1fr] gap-12 items-start max-lg:grid-cols-1 max-lg:gap-8">
      <div className="acrylic border border-line rounded-[20px] p-6 lg:sticky lg:top-[calc(var(--nav-h)+var(--nav-gap)+24px)]">
        <div className="text-[44px] font-semibold text-fg leading-none tabular-nums">{QUOTES.length}</div>
        <div className="text-[14px] text-fg-2 mt-1 mb-5">public messages from users</div>
        <ul className="list-none flex flex-col gap-2">
          {PLATFORMS.map((p) => (
            <li key={p} className="flex items-center gap-2 text-[13px] text-fg-2">
              <span className="size-[8px] rounded-full" style={{ background: PLATFORM_COLOR[p] ?? 'var(--fg-3)' }} aria-hidden />
              {p}
              <span className="ml-auto tabular-nums text-fg-3">{QUOTES.filter(({ source }) => source === p).length}</span>
            </li>
          ))}
        </ul>
      </div>
      <Thread />
    </div>
  )
}

/* Combos */
// 9. Two big quotes, then the rest in a carousel.
function FeaturedCarousel() {
  return (
    <div className="flex flex-col gap-6">
      <FeaturedPair items={QUOTES.slice(0, 2)} />
      <Carousel items={QUOTES.slice(2)} />
    </div>
  )
}
// 10. One spotlight quote, with every comment drifting by underneath.
function SpotlightMarquee() {
  return (
    <div className="flex flex-col gap-8">
      <Spotlight />
      <Marquee />
    </div>
  )
}
// 11. Filter by platform, then show the matching comments as a wall. Shows the first few, with a button for the rest.
function Filtered({ View, limit, chips = true, items = QUOTES }) {
  const [platform, setPlatform] = useState('All')
  const [all, setAll] = useState(false)
  const platforms = [...new Set(items.map(({ source }) => source))]
  const matching = platform === 'All' ? items : items.filter(({ source }) => source === platform)
  const shown = limit && !all ? matching.slice(0, limit) : matching
  const hidden = matching.length - shown.length
  return (
    <div>
      {chips && (
        <div role="group" aria-label="Filter by platform" className="flex flex-wrap gap-2 mb-6">
          {['All', ...platforms].map((p) => (
            <button
              key={p}
              type="button"
              aria-pressed={platform === p}
              onClick={() => {
                setPlatform(p)
                setAll(false)
              }}
              className={`${PILL} ${platform === p ? PILL_ON : PILL_OFF}`}
            >
              {p}
              <span className={`ml-2 text-[12px] tabular-nums ${platform === p ? 'opacity-80' : 'text-fg-3'}`}>
                {p === 'All' ? items.length : items.filter(({ source }) => source === p).length}
              </span>
            </button>
          ))}
        </div>
      )}
      <View key={platform} items={shown} />
      {hidden > 0 && (
        <button
          type="button"
          onClick={() => setAll(true)}
          className="mt-2 h-10 px-5 rounded-full border border-line bg-layer/60 text-[14px] text-fg cursor-pointer hover:bg-fg/[0.06]"
        >
          Show {hidden} more
        </button>
      )}
    </div>
  )
}
function FilterWall() {
  return <Filtered View={Wall} limit={9} />
}

/* 12. Editorial: big type, one comment per row. */
function Editorial({ items = QUOTES.slice(0, 6) }) {
  return (
    <ul className="list-none max-w-[860px]">
      {items.map(({ text, name, source, href }) => (
        <li key={name} className="py-8 border-t border-line first:border-t-0 first:pt-0">
          <blockquote className="text-[clamp(22px,3vw,34px)] font-semibold text-fg leading-[1.25] mb-4">“{text}”</blockquote>
          <div className="flex flex-wrap items-center gap-x-4 gap-y-2">
            <Who name={name} source={source} size={36} />
            <a href={href} target="_blank" rel="noopener noreferrer" className="inline-flex items-center gap-1 text-[12px] text-fg-3 no-underline hover:text-fg">
              <ExternalLink size={12} aria-hidden /> View original
            </a>
          </div>
        </li>
      ))}
    </ul>
  )
}

/* 13. By platform: one column per source, like a board. */
function ByPlatform() {
  return (
    <div className="grid gap-4 items-start grid-cols-[repeat(auto-fit,minmax(240px,1fr))]">
      {PLATFORMS.map((p) => {
        const list = QUOTES.filter(({ source }) => source === p)
        return (
          <section key={p} aria-label={p}>
            <h3 className="flex items-center gap-2 text-[14px] font-semibold text-fg mb-3">
              <span className="size-[9px] rounded-full" style={{ background: PLATFORM_COLOR[p] ?? 'var(--fg-3)' }} aria-hidden />
              {p}
              <span className="font-normal text-fg-3 tabular-nums">{list.length}</span>
            </h3>
            <ul className="list-none flex flex-col gap-3">
              {list.map((q) => (
                <Comment key={q.name} {...q} size="sm" />
              ))}
            </ul>
          </section>
        )
      })}
    </div>
  )
}

/* 14. Strip: three short quotes in one quiet row. Made to sit near the top of the page. */
function Strip() {
  const short = [...QUOTES].sort((x, y) => x.text.length - y.text.length).slice(0, 3)
  return (
    <ul className="list-none grid grid-cols-3 gap-0 max-md:grid-cols-1 rounded-[20px] border border-line acrylic overflow-hidden">
      {short.map(({ text, name, source, href }) => (
        <li key={name} className="p-6 border-l border-line first:border-l-0 max-md:border-l-0 max-md:border-t max-md:first:border-t-0">
          <p className="text-[17px] text-fg leading-[1.45] mb-4">“{text}”</p>
          <a href={href} target="_blank" rel="noopener noreferrer" className="no-underline">
            <Who name={name} source={source} size={32} />
          </a>
        </li>
      ))}
    </ul>
  )
}

/* Combos, round two */
// 15. Filter chips over a thread.
function FilterThread() {
  return <Filtered View={Thread} limit={6} />
}
// 16. Filter chips over a swipeable row.
function FilterCarousel() {
  return <Filtered View={Carousel} />
}
// 17. One spotlight quote, then a wall of the rest with a show-more button.
function SpotlightWall() {
  return (
    <div className="flex flex-col gap-8">
      <Spotlight items={QUOTES.slice(0, 5)} />
      <Filtered View={Wall} limit={6} chips={false} items={QUOTES.slice(5)} />
    </div>
  )
}

export const LAYOUTS = {
  wall: Wall,
  featured: Featured,
  carousel: Carousel,
  spotlight: Spotlight,
  thread: Thread,
  bento: Bento,
  marquee: Marquee,
  split: Split,
  featuredCarousel: FeaturedCarousel,
  spotlightMarquee: SpotlightMarquee,
  filterWall: FilterWall,
  editorial: Editorial,
  byPlatform: ByPlatform,
  strip: Strip,
  filterThread: FilterThread,
  filterCarousel: FilterCarousel,
  spotlightWall: SpotlightWall,
}

export default function Testimonials({ layout = LAYOUT }) {
  if (QUOTES.length === 0) return null
  const View = LAYOUTS[layout] ?? Wall
  return (
    <section id="people" className={SECTION_PADDING}>
      <div className="max-w-[1100px] mx-auto">
        <h2 className={`${SECTION_TITLE} mb-3`}>From people who use it</h2>
        <p className="text-[15px] text-fg-2 mb-10">
          Messages from{' '}
          <a href={KOFI_TIP_URL} target="_blank" rel="noopener noreferrer" className="text-accent underline underline-offset-2">
            Ko-fi supporters
          </a>{' '}
          and people on Reddit, GitHub, YouTube and blogs.
        </p>
        <View />
      </div>
    </section>
  )
}
