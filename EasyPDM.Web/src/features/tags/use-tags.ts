import { useCallback, useEffect, useState } from "react"

import { api } from "@/api/client"
import type { Tag } from "@/api/types"

export function useTags() {
  const [tags, setTags] = useState<Tag[]>([])

  const refetch = useCallback(async () => {
    setTags(await api.getTags())
  }, [])

  useEffect(() => {
    refetch().catch(() => {
      // An expired session: the login page is on its way (UNAUTHORIZED_EVENT).
    })
  }, [refetch])

  return { tags, refetch }
}
