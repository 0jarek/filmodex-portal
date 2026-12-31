/** Znak Filmodex: karta z kartoteki z perforacją taśmy i literą F. Ten sam kształt ma ikona karty przeglądarki (assets/icon.svg). */
export function Logo({ className }: { className?: string }) {
  return (
    <svg viewBox="4 6 24 20" fill="currentColor" aria-hidden="true" className={className}>
      <path
        fillRule="evenodd"
        d="M4 8.500A2.500 2.500 0 0 1 6.500 6h7.200a2 2 0 0 1 1.500.7L17.100 9H25.500A2.500 2.500 0 0 1 28 11.500v12a2.500 2.500 0 0 1-2.500 2.500h-19A2.500 2.500 0 0 1 4 23.500ZM6.500 11.500v2.500H9v-2.500Zm0 5v2.500H9v-2.500Zm0 5V24H9v-2.500Zm16.500-10v2.500h2.500v-2.500Zm0 5v2.500h2.500v-2.500Zm0 5V24h2.500v-2.500ZM12 12v11.500h2.900v-4.300h4.300v-2.500h-4.300v-2.100h5.100V12Z"
      />
    </svg>
  )
}
