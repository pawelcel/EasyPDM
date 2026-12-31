import { useEffect, useRef } from "react"

import { RECONNECTED_EVENT } from "@/api/client"

// Reads again what the page shows once the server answers after an outage: a change whose answer got
// lost may have been saved.
export function useReconnected(refetch: () => unknown) {
  const latest = useRef(refetch)
  useEffect(() => {
    latest.current = refetch
  })
  useEffect(() => {
    // A failure here starts the wait for the server anew (client.ts).
    const onReconnected = () => void Promise.resolve(latest.current()).catch(() => {})
    window.addEventListener(RECONNECTED_EVENT, onReconnected)
    return () => window.removeEventListener(RECONNECTED_EVENT, onReconnected)
  }, [])
}
