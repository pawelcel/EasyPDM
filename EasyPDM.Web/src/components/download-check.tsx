import { useEffect, useState } from "react"

import { UNAUTHORIZED_EVENT } from "@/api/client"
import { Button } from "@/components/ui/button"
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog"
import { useLanguage } from "@/i18n/use-language"
import { downloadFile } from "@/lib/download-file"

// Stored files; not the ZIPs and exports, which are made on request.
const STORED_FILE = /^\/api\/(?!settings\/).+\/(file|download)$/

// A download the server refuses -- the stored file is missing or damaged -- shows up in the browser
// only as a failed one, without the reason. So a click on a link to a stored file first asks for
// the file's first byte, and the reason is shown here. In one place for all links in the pages.
function DownloadCheck() {
  const { t } = useLanguage()
  const [problem, setProblem] = useState<{ status: number; text: string } | null>(null)

  useEffect(() => {
    async function check(url: string) {
      try {
        const res = await fetch(url, { headers: { Range: "bytes=0-0" }, cache: "no-store" })
        // 416: an empty file has no first byte.
        if (!res.ok && res.status !== 416) {
          if (res.status === 401) window.dispatchEvent(new Event(UNAUTHORIZED_EVENT))
          else setProblem({ status: res.status, text: await res.text() })
          return
        }
        await res.body?.cancel()
      } catch {
        // No answer: the browser reports that itself.
      }
      downloadFile(url, true)
    }

    function onClick(event: MouseEvent) {
      if (event.defaultPrevented || event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return
      const link = event.target instanceof Element ? event.target.closest("a") : null
      if (!link || link.dataset.checked !== undefined) return
      const url = new URL(link.href, window.location.href)
      if (url.origin !== window.location.origin || !STORED_FILE.test(url.pathname)) return
      event.preventDefault()
      void check(link.href)
    }

    document.addEventListener("click", onClick)
    return () => document.removeEventListener("click", onClick)
  }, [])

  if (!problem) return null
  return (
    <Dialog open onOpenChange={(open) => !open && setProblem(null)}>
      <DialogContent>
        <DialogHeader>
          <DialogTitle>{t("download.refusedTitle")}</DialogTitle>
          <DialogDescription>
            {problem.status === 409 ? t("download.damaged") : problem.status === 404 ? t("download.missing") : problem.text}
          </DialogDescription>
        </DialogHeader>
        <DialogFooter>
          <Button variant="outline" onClick={() => setProblem(null)}>
            {t("common.ok")}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  )
}

export { DownloadCheck }
