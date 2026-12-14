export default function Logo({ size = 24, className = '' }) {
  return (
    <img
      src={`${import.meta.env.BASE_URL}appgroup.png`}
      alt=""
      width={size}
      height={size}
      draggable={false}
      className={`block rounded-[8px] object-cover ${className}`}
      style={{ width: size, height: size }}
    />
  )
}
