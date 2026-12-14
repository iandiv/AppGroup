import { marked } from 'marked'
import DOMPurify from 'dompurify'
import { REPO_URL } from '../constants'

const API = 'https://api.github.com/repos/iandiv/AppGroup'

// An AGX extension release. Matches the tag/title or an .agx asset, never the body:
// AppGroup's own notes link to releases?q=agxrelease and would be misclassified.
const isAgx = (r) =>
  /agx/i.test(`${r.tag_name} ${r.name ?? ''}`) ||
  (r.assets.some((a) => /\.agx$/i.test(a.name)) && !r.assets.some((a) => /setup|portable/i.test(a.name)))

// Markdown -> sanitized HTML. GitHub callouts (> [!NOTE]) become styled boxes.
function markdownToHtml(md) {
  const html = DOMPurify.sanitize(marked.parse(md, { gfm: true }))
    .replace(/\(#(\d+)\)/g, `(<a href="${REPO_URL}/issues/$1">#$1</a>)`)
  const doc = new DOMParser().parseFromString(html, 'text/html')

  doc.querySelectorAll('img, table').forEach((el) => el.remove())
  doc.querySelectorAll('a[href^="http"]').forEach((a) => {
    a.target = '_blank'
    a.rel = 'noopener'
  })
  doc.querySelectorAll('blockquote').forEach((bq) => {
    const first = bq.firstElementChild
    const m = first?.textContent.match(/^\s*\[!(\w+)\]/)
    if (!m) return
    const kind = m[1].toLowerCase()
    first.innerHTML = first.innerHTML.replace(/^\s*\[!\w+\]\s*(<br\s*\/?>)?\s*/, '')
    if (!first.textContent.trim()) first.remove()
    const box = doc.createElement('div')
    box.className = `callout callout-${kind}`
    box.innerHTML = `<div class="callout-title">${kind.toUpperCase()}</div><div class="callout-body">${bq.innerHTML}</div>`
    bq.replaceWith(box)
  })
  return doc.body.innerHTML
}

function toRelease(release, isLatest = false) {
  // Drop the "thank you / sponsors" footer from release notes.
  const body = (release.body ?? '')
    .split(/\n#{1,6}\s*Support AppGroup/i)[0]
    .split(/🍵/)[0]
    .split(/❤️ Thank You/)[0]
    .split(/AppGroup is actively maintained/i)[0]
    .split(/Ko-fi Supporters/i)[0]

  const agx = isAgx(release)
  const asset = agx
    ? release.assets.find((a) => /\.agx$/i.test(a.name)) ?? release.assets[0]
    : release.assets.find((a) => /Bundled-Setup/.test(a.name)) ??
      release.assets.find((a) => /Setup/.test(a.name)) ??
      release.assets[0]

  return {
    version: agx ? release.name || release.tag_name : release.tag_name,
    key: release.tag_name,
    date: new Date(release.published_at).toLocaleDateString('en-US', { month: 'short', day: 'numeric', year: 'numeric' }),
    isLatest,
    body: markdownToHtml(body),
    downloadUrl: asset?.browser_download_url ?? release.html_url,
    downloadCount: release.assets.reduce((sum, a) => sum + a.download_count, 0),
  }
}

// Resolves to { totalDownloads, releases, agxReleases } or rejects on network failure.
export async function fetchReleases() {
  const res = await fetch(`${API}/releases?per_page=100`)
  const data = await res.json()
  const totalDownloads = data.reduce((sum, r) => sum + r.assets.reduce((s, a) => s + a.download_count, 0), 0)
  const stable = data.filter((r) => !r.prerelease)
  const releases = stable.filter((r) => !isAgx(r)).map((r, i) => toRelease(r, i === 0))
  const agxReleases = stable.filter(isAgx).map((r) => toRelease(r))
  return { totalDownloads, releases, agxReleases }
}

export async function fetchStarCount() {
  const res = await fetch(API)
  const data = await res.json()
  return data.stargazers_count.toLocaleString()
}
