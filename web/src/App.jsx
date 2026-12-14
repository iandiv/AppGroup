import { useEffect, useState } from 'react'
import { Analytics } from '@vercel/analytics/react'
import { fetchReleases, fetchStarCount } from './lib/releases'
import Navbar from './components/Navbar'
import Hero from './components/Hero'
import HowItWorks from './components/HowItWorks'
import Testimonials from './components/Testimonials'
import Videos from './components/Videos'
import LaunchAll from './components/LaunchAll'
import Layouts from './components/Layouts'
import Agx from './components/Agx'
import Features from './components/Features'
import Comparison from './components/Comparison'
import Faq from './components/Faq'
import Changelog from './components/Changelog'
import About from './components/About'
import GetStarted from './components/GetStarted'
import Footer from './components/Footer'

// [element id, nav item it belongs to], in page order. The showcase sections above Features count as Features;
// the hero and "how it works" belong to no nav item, so nothing is highlighted there.
const TRACKED = [
  ['launch-all', 'features'],
  ['layouts', 'features'],
  ['extensions', 'features'],
  ['features', 'features'],
  ['compare', 'compare'],
  ['faq', 'faq'],
  ['about', 'about'],
  ['changelog', 'changelog'],
]

function sectionAtScrollLine() {
  const line = window.innerHeight * 0.35
  let current = ''
  for (const [id, nav] of TRACKED) {
    const el = document.getElementById(id)
    if (el && el.getBoundingClientRect().top <= line) current = nav
  }
  return current
}

export default function App() {
  const [downloadCount, setDownloadCount] = useState('12,895') // fallback if the GitHub API is unreachable
  const [starCount, setStarCount] = useState('—')
  const [releases, setReleases] = useState([])
  const [agxReleases, setAgxReleases] = useState([])
  const [openRelease, setOpenRelease] = useState(null)
  const [openAgx, setOpenAgx] = useState(null)
  const [activeSection, setActiveSection] = useState('')
  const [heroVisible, setHeroVisible] = useState(false)

  useEffect(() => {
    fetchStarCount().then(setStarCount).catch(() => {})
  }, [])

  useEffect(() => {
    fetchReleases()
      .then(({ totalDownloads, releases, agxReleases }) => {
        if (totalDownloads > 0) setDownloadCount(totalDownloads.toLocaleString())
        setReleases(releases)
        setAgxReleases(agxReleases)
        if (releases.length > 0) setOpenRelease(releases[0].key)
      })
      .catch(() => {})
  }, [])

  useEffect(() => {
    const id = setTimeout(() => setHeroVisible(true), 80)
    return () => clearTimeout(id)
  }, [])

  // Highlight the nav item for the section at the top of the screen. In the hero nothing is highlighted.
  useEffect(() => {
    let frame = 0
    const update = () => {
      frame = 0
      setActiveSection(sectionAtScrollLine())
    }
    const onScroll = () => {
      if (!frame) frame = requestAnimationFrame(update)
    }
    update()
    window.addEventListener('scroll', onScroll, { passive: true })
    window.addEventListener('resize', onScroll)
    return () => {
      window.removeEventListener('scroll', onScroll)
      window.removeEventListener('resize', onScroll)
      if (frame) cancelAnimationFrame(frame)
    }
  }, [])

  const scrollTo = (id) => {
    const el = document.getElementById(id)
    if (!el) return
    el.scrollIntoView({ behavior: 'smooth', block: 'start' })
  }

  const goHome = () => window.scrollTo({ top: 0, behavior: 'smooth' })

  return (
    <div className="text-fg-2 font-sans text-[15px] leading-relaxed antialiased overflow-x-hidden md:pt-[calc(var(--nav-h)+var(--nav-gap))] max-md:pb-[calc(var(--nav-h)+env(safe-area-inset-bottom))]">
      <Navbar activeSection={activeSection} onScrollTo={scrollTo} onHome={goHome} />
      <Hero
        heroVisible={heroVisible}
        downloadCount={downloadCount}
        starCount={starCount}
        latestVersion={releases[0]?.version ?? ''}
      />
      <HowItWorks />
      <LaunchAll />
      <Layouts />
      <Agx />
      <Testimonials />
      <Videos />
      <Features />
      <Comparison />
      <Faq />
      <GetStarted downloadCount={downloadCount} />
      <About />
      <Changelog
        releases={releases}
        openRelease={openRelease}
        onToggle={(key) => setOpenRelease((current) => (current === key ? null : key))}
        agxReleases={agxReleases}
        openAgx={openAgx}
        onToggleAgx={(key) => setOpenAgx((current) => (current === key ? null : key))}
      />
      <Footer />
      <Analytics />
    </div>
  )
}
