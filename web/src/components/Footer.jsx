import { REPO_URL } from '../constants'
import Logo from './Logo'

const LINKS = [
  ['GitHub', REPO_URL],
  ['Releases', `${REPO_URL}/releases`],
  ['Issues', `${REPO_URL}/issues`],
  ['Discussions', `${REPO_URL}/discussions`],
  ['Support', 'https://ko-fi.com/iandiv'],
  ['Developer', 'https://iandiv.github.io'],
]

export default function Footer() {
  return (
    <footer className="px-10 py-8 flex items-center justify-between gap-4 flex-wrap max-w-[1180px] mx-auto max-sm:px-5">
      <div className="flex items-center gap-2 text-[13px] text-fg-3">
        <Logo size={18} />
        © 2026 IanDiv · AppGroup · MIT License
      </div>
      <div className="flex gap-x-5 gap-y-2 flex-wrap">
        {LINKS.map(([label, href]) => (
          <a
            key={label}
            href={href}
            target="_blank"
            rel="noopener noreferrer"
            className="text-[13px] text-fg-3 no-underline hover:text-fg transition-colors"
          >
            {label}
          </a>
        ))}
      </div>
    </footer>
  )
}
