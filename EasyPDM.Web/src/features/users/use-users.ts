import { useCallback, useEffect, useState } from "react"

import { api } from "@/api/client"
import type { ManagedUser } from "@/api/types"
import { useReconnected } from "@/hooks/use-reconnected"

export function useUsers() {
  const [users, setUsers] = useState<ManagedUser[]>([])

  const refetch = useCallback(async () => {
    setUsers(await api.getUsers())
  }, [])

  useEffect(() => {
    refetch()
  }, [refetch])
  useReconnected(refetch)

  return { users, refetch }
}
