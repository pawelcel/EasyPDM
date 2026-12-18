import { useRef, useState } from "react"
import { Trash2, Upload } from "lucide-react"

import { api } from "@/api/client"
import { Badge } from "@/components/ui/badge"
import { Button } from "@/components/ui/button"
import { Dialog, DialogContent, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog"
import { FormError } from "@/components/ui/form-error"
import { Label } from "@/components/ui/label"
import { Textarea } from "@/components/ui/textarea"
import { useLanguage } from "@/i18n/use-language"

// What is wrong, and photos or files if wanted -- nothing else to fill in. On a phone the file
// button offers the camera.
function ReportProblemDialog({
  itemId,
  itemLabel,
  open,
  onOpenChange,
  onReported,
}: {
  itemId: string
  itemLabel: string
  open: boolean
  onOpenChange: (open: boolean) => void
  onReported: () => void | Promise<void>
}) {
  const { t } = useLanguage()
  const fileInputRef = useRef<HTMLInputElement>(null)
  const [description, setDescription] = useState("")
  const [files, setFiles] = useState<File[]>([])
  const [submitting, setSubmitting] = useState(false)
  const [error, setError] = useState("")

  function change(next: boolean) {
    if (!next) {
      setDescription("")
      setFiles([])
      setError("")
    }
    onOpenChange(next)
  }

  async function submit() {
    setSubmitting(true)
    setError("")
    try {
      const form = new FormData()
      form.append("description", description.trim())
      for (const file of files) form.append("files", file)
      await api.reportProblem(itemId, form)
      change(false)
      await onReported()
    } catch (err) {
      setError(err instanceof Error ? err.message : t("problem.reportFailed"))
    } finally {
      setSubmitting(false)
    }
  }

  return (
    <Dialog open={open} onOpenChange={change}>
      <DialogContent className="sm:max-w-lg">
        <DialogHeader>
          <DialogTitle>{t("problem.report")}</DialogTitle>
        </DialogHeader>
        <div className="text-[12.5px] text-muted-foreground">{itemLabel}</div>
        <div className="flex flex-col gap-2">
          <Label htmlFor="problem-description">{t("problem.descriptionLabel")}</Label>
          <Textarea
            id="problem-description"
            value={description}
            maxLength={4000}
            rows={4}
            placeholder={t("problem.descriptionPlaceholder")}
            onChange={(e) => setDescription(e.target.value)}
          />
          <input
            ref={fileInputRef}
            type="file"
            multiple
            className="hidden"
            onChange={(e) => {
              const picked = Array.from(e.target.files ?? [])
              e.target.value = ""
              setFiles((prev) => [...prev, ...picked])
            }}
          />
          <div className="flex flex-wrap items-center gap-1.5">
            <Button size="sm" variant="outline" onClick={() => fileInputRef.current?.click()}>
              <Upload className="size-3.5" /> {t("problem.addFile")}
            </Button>
            {files.map((file, index) => (
              <Badge key={`${file.name}-${index}`} variant="secondary">
                {file.name}
                <button
                  type="button"
                  aria-label={t("common.delete")}
                  onClick={() => setFiles((prev) => prev.filter((_, i) => i !== index))}
                >
                  <Trash2 className="size-3" />
                </button>
              </Badge>
            ))}
          </div>
          <FormError>{error}</FormError>
        </div>
        <DialogFooter>
          <Button variant="outline" onClick={() => change(false)}>
            {t("common.cancel")}
          </Button>
          <Button onClick={submit} disabled={submitting || !description.trim()}>
            {submitting ? t("common.saving") : t("problem.send")}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  )
}

export { ReportProblemDialog }
