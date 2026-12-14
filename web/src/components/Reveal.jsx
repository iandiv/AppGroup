// Plain wrapper. Sections no longer animate in on scroll; the hero is the only entrance.
export default function Reveal({ children, className = '', style = {} }) {
  return (
    <div className={className} style={style}>
      {children}
    </div>
  )
}
