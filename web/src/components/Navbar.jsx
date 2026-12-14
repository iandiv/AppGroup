import { ArrowLeftRight, CircleHelp, History, LayoutGrid, Moon, Sun, User } from 'lucide-react'
import { NAV_ITEMS, REPO_URL } from '../constants'
import Logo from './Logo'
import { GitHubIcon } from './icons'
import { useTheme } from './useTheme'

const NAV_ICONS = { features: LayoutGrid, compare: ArrowLeftRight, faq: CircleHelp, changelog: History, about: User }

// WinUI 3 control states: hover = SubtleFill secondary (6%), pressed = tertiary (4%).
const SUBTLE = 'hover:bg-fg/[0.06] active:bg-fg/[0.04] active:text-fg-2 transition-colors'
const ICON_BUTTON = `grid place-items-center size-10 rounded-[8px] border-0 bg-transparent cursor-pointer text-fg-2 hover:text-fg ${SUBTLE}`
const SEPARATOR = 'max-md:hidden w-px h-5 mx-1 bg-line shrink-0'

// Top NavigationView (48px pane, 40px items, 4px control radius, 3px selection indicator), as a
// floating acrylic bar that is only as wide as its content. Below 768px it becomes a docked bottom
// tab bar: icon over label, indicator at the bottom edge, and the theme switch moves to the top corner.
export default function Navbar({ activeSection, onScrollTo, onHome }) {
  const [theme, toggleTheme] = useTheme()
  const nextTheme = theme === 'dark' ? 'light' : 'dark'
  const themeIcon = theme === 'dark' ? <Sun size={16} /> : <Moon size={16} />
  const themeLabel = `Switch to ${nextTheme} theme`

  return (
    <>
      <nav
        aria-label="Main"
        className="acrylic nav-float fixed z-[100] inset-x-0 bottom-0 border-t border-line pb-[env(safe-area-inset-bottom)] md:inset-x-auto md:bottom-auto md:top-[var(--nav-gap)] md:left-1/2 md:-translate-x-1/2 md:w-max md:max-w-[calc(100vw-24px)] md:border md:rounded-[14px] md:pb-0"
      >
        <div className="h-[var(--nav-h)] px-2 flex items-center md:gap-1">
          <a
            href="#"
            onClick={(e) => {
              e.preventDefault()
              onHome()
            }}
            aria-label="AppGroup, back to top"
            className={`max-md:hidden flex items-center gap-2 h-10 px-3 rounded-[8px] no-underline text-fg font-semibold text-[14px] ${SUBTLE}`}
          >
            <Logo size={20} />
            <span className="hidden lg:inline">AppGroup</span>
          </a>
          <span aria-hidden className={SEPARATOR} />

          <ul className="flex items-center gap-1 list-none max-md:flex-1">
            {NAV_ITEMS.map(({ label, id }) => {
              const Icon = NAV_ICONS[id]
              const active = activeSection === id
              return (
                <li key={id} className="max-md:flex-1 max-md:min-w-0 max-md:px-0.5">
                  <button
                    onClick={() => onScrollTo(id)}
                    aria-current={active ? 'true' : undefined}
                    className={`relative flex items-center gap-2 h-10 px-3 rounded-[8px] border-0 cursor-pointer text-[14px] leading-5 transition-colors max-md:w-full max-md:h-12 max-md:rounded-[14px] max-md:flex-col max-md:justify-center max-md:gap-1 max-md:px-1 max-md:text-[12px] max-md:leading-4 max-[360px]:text-[11px] ${
                      active ? 'bg-fg/[0.06] text-fg' : `bg-transparent text-fg-2 hover:text-fg ${SUBTLE}`
                    }`}
                  >
                    <Icon size={16} />
                    <span>{label}</span>
                    <span
                      aria-hidden
                      className={`absolute h-[3px] rounded-full bg-accent transition-transform duration-200 ease-out inset-x-3 bottom-0 max-md:inset-x-0 max-md:mx-auto max-md:w-4 max-md:bottom-1 ${
                        active ? 'scale-x-100' : 'scale-x-0'
                      }`}
                    />
                  </button>
                </li>
              )
            })}
          </ul>

          <span aria-hidden className={SEPARATOR} />
          <div className="max-md:hidden flex items-center gap-1">
            <a href={REPO_URL} target="_blank" rel="noopener" aria-label="AppGroup on GitHub" title="GitHub" className={ICON_BUTTON}>
              <GitHubIcon size={16} />
            </a>
            <button onClick={toggleTheme} aria-label={themeLabel} title={themeLabel} className={ICON_BUTTON}>
              {themeIcon}
            </button>
          </div>
        </div>
      </nav>

      {/* Phones: the bottom bar only has the five sections, so the theme switch sits in the corner. */}
      <button
        onClick={toggleTheme}
        aria-label={themeLabel}
        className={`${ICON_BUTTON} acrylic md:hidden fixed z-[100] right-3 top-[calc(12px+env(safe-area-inset-top))] border border-line`}
      >
        {themeIcon}
      </button>
    </>
  )
}
