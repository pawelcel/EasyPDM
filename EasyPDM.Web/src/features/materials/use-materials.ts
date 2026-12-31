import { useCallback, useEffect, useState } from "react"

import { api } from "@/api/client"
import type { Material } from "@/api/types"
import { useReconnected } from "@/hooks/use-reconnected"

export function useMaterials() {
  const [materials, setMaterials] = useState<Material[]>([])

  const refetch = useCallback(async () => {
    setMaterials(await api.getMaterials())
  }, [])

  useEffect(() => {
    refetch()
  }, [refetch])
  useReconnected(refetch)

  return { materials, refetch }
}
