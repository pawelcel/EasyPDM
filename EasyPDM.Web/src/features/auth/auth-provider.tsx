import { useEffect, useState, type ReactNode } from "react"

import { api, UNAUTHORIZED_EVENT } from "@/api/client"
import type { CurrentUser } from "@/api/types"
import { AuthContext } from "@/features/auth/auth-context"
import { keepDraftsOf } from "@/hooks/use-draft"
import { useReconnected } from "@/hooks/use-reconnected"

function AuthProvider({ children }: { children: ReactNode }) {
  const [user, setUser] = useState<CurrentUser | null>(null)
  const [loading, setLoading] = useState(true)

  async function refetch() {
    try {
      const me = await api.getMe()
      keepDraftsOf(me.id)
      setUser(me)
    } catch {
      setUser(null)
    } finally {
      setLoading(false)
    }
  }

  // The page was opened during an outage: the login screen came up although the session is valid.
  useReconnected(() => {
    if (!user) return refetch()
  })

  async function logout() {
    try {
      await api.logout()
    } finally {
      setUser(null)
    }
  }

  useEffect(() => {
    refetch()
    // Sesja mogła wygasnąć (albo ktoś inny usunął konto) w trakcie pracy — dowolne wywołanie
    // API zwracające 401 od razu wraca do ekranu logowania, zamiast po cichu psuć resztę UI.
    const onUnauthorized = () => setUser(null)
    window.addEventListener(UNAUTHORIZED_EVENT, onUnauthorized)
    return () => window.removeEventListener(UNAUTHORIZED_EVENT, onUnauthorized)
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [])

  return (
    <AuthContext.Provider value={{ user, loading, refetch, logout }}>
      {children}
    </AuthContext.Provider>
  )
}

export { AuthProvider }
