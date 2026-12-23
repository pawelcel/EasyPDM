import { useCallback, useEffect, useState } from "react"

// Same width as Tailwind's `md`, below which the views show the list OR the details.
const PHONE = "(max-width: 767.98px)"
const isMarked = (state: unknown) =>
  !!(state && typeof state === "object" && (state as { phoneDetails?: boolean }).phoneDetails)

/**
 * On a phone a list and its details do not fit side by side, so they are two screens. Which of the
 * two is hidden is left to CSS (`max-md:hidden`), so a wide window never notices `open`.
 *
 * Opening the details adds a browser history entry: the phone's own "back" then returns to the list
 * instead of leaving EasyPDM.
 */
function usePhoneDetails(initiallyOpen = false) {
  const [open, setOpen] = useState(initiallyOpen)

  useEffect(() => {
    const onPopState = (e: PopStateEvent) => setOpen(isMarked(e.state))
    window.addEventListener("popstate", onPopState)
    return () => window.removeEventListener("popstate", onPopState)
  }, [])

  const show = useCallback(() => {
    setOpen(true)
    // After the current effects: App writes the new view into the address in one of them, and that
    // address belongs to the list this entry is put on top of.
    window.setTimeout(() => {
      if (window.matchMedia(PHONE).matches && !isMarked(window.history.state)) {
        window.history.pushState({ phoneDetails: true }, "")
      }
    }, 0)
  }, [])

  const back = useCallback(() => {
    setOpen(false)
    if (isMarked(window.history.state)) window.history.back()
  }, [])

  return { open, show, back }
}

export { usePhoneDetails }
