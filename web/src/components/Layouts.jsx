import { useState } from 'react'
import { SECTION_PADDING, SECTION_SUBTITLE, SECTION_TITLE } from '../constants'
import { CheckList, Pill, Segmented } from './Showcase'

const GH = 'https://github.com/user-attachments/assets'
const IMAGES = {
  'default-bottom': [`${GH}/4129bc50-9bf6-4e26-9282-bd1d32461632`, 'AppGroup Default layout, header at bottom'],
  'default-top': [`${GH}/85db9020-94ac-491b-b7e3-d18429db97b1`, 'AppGroup Default layout, header at top'],
  'card-bottom': [`${GH}/f9f0cfb8-b5cd-4274-b498-0c61527511da`, 'AppGroup Card layout, header at bottom'],
  'card-top': [`${GH}/b0afdd7f-4bfe-4c17-a031-f6721f86c020`, 'AppGroup Card layout, header at top'],
}
const POINTS = [
  'Default and Card layouts, with the header on top or bottom',
  'Adjustable grid columns and four icon sizes',
  'Light and dark themes, plus accent options',
  'A live preview that reflects your wallpaper',
]

export default function Layouts() {
  const [layout, setLayout] = useState('default')
  const [header, setHeader] = useState('top')
  const [src, alt] = IMAGES[`${layout}-${header}`]

  return (
    <section id="layouts" className={SECTION_PADDING}>
      <div className="max-w-[1100px] mx-auto grid grid-cols-[minmax(0,460px)_1fr] gap-16 items-center max-lg:grid-cols-1 max-lg:gap-10">
        <div className="rounded-[20px] border border-line-strong overflow-hidden p-6 grid place-items-center acrylic order-2 lg:order-1 max-lg:order-2">
          <img key={src} src={src} alt={alt} className="rounded-[14px] border border-line w-full max-w-[420px]" />
        </div>

        <div className="order-1 lg:order-2">
          <Pill>Make it yours</Pill>
          <h2 className={SECTION_TITLE}>Make your groups look the way you like.</h2>
          <p className={`${SECTION_SUBTITLE} mb-6`}>
            Switch the options to see the real thing. Each group can have its own layout and header.
          </p>
          <CheckList items={POINTS} />
          <div className="flex flex-wrap gap-3">
            <Segmented
              label="Layout"
              value={layout}
              onChange={setLayout}
              options={[{ id: 'default', text: 'Default' }, { id: 'card', text: 'Card' }]}
            />
            <Segmented
              label="Header position"
              value={header}
              onChange={setHeader}
              options={[{ id: 'top', text: 'Header top' }, { id: 'bottom', text: 'Header bottom' }]}
            />
          </div>
        </div>
      </div>
    </section>
  )
}
