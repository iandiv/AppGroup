export const REPO_URL = 'https://github.com/iandiv/AppGroup'
export const RELEASES_LATEST_URL = `${REPO_URL}/releases/latest`
export const KOFI_TIP_URL = 'https://ko-fi.com/iandiv/tip'

export const NAV_ITEMS = [
  { label: 'Features', id: 'features' },
  { label: 'Compare', id: 'compare' },
  { label: 'FAQ', id: 'faq' },
  { label: 'About', id: 'about' },
  { label: 'Changelog', id: 'changelog' },
]

// Shared Tailwind class strings. Radius: 10px controls, 14px expanders and rows, 20px cards and flyouts.
export const SECTION_TITLE = 'text-[clamp(28px,3.4vw,40px)] font-semibold text-fg leading-[1.1] mb-3'
export const SECTION_SUBTITLE = 'text-[16px] text-fg-2 max-w-[56ch] leading-[1.65]'
export const SECTION_PADDING = 'px-10 py-24 max-sm:px-5 max-sm:py-16'
export const CARD = 'acrylic border border-line rounded-[20px]'
const BTN = 'inline-flex items-center justify-center gap-2 min-h-[32px] px-[11px] py-[5px] rounded-[10px] text-[14px] font-normal no-underline transition-colors'
export const BTN_PRIMARY = `${BTN} btn-accent`
export const BTN_LG = 'min-h-[44px] px-5 text-[15px] font-semibold rounded-[14px]'
export const BTN_SECONDARY = `${BTN} btn-std`

// Pill chips shared by every tab row and the testimonial filter.
export const PILL = 'h-9 px-4 rounded-full border text-[14px] whitespace-nowrap cursor-pointer transition-colors'
export const PILL_ON = 'bg-accent border-accent text-on-accent font-semibold'
export const PILL_OFF = 'bg-layer/60 border-line text-fg-2 hover:text-fg hover:bg-fg/[0.06]'
