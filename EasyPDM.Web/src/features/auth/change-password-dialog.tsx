import { useState, type FormEvent } from "react"

import { api, ApiError } from "@/api/client"
import { Button } from "@/components/ui/button"
import { Dialog, DialogContent, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog"
import { FormError } from "@/components/ui/form-error"
import { Input } from "@/components/ui/input"
import { Label } from "@/components/ui/label"
import { useLanguage } from "@/i18n/use-language"
import { MIN_PASSWORD_LENGTH } from "@/lib/password"

// One's own password, or with `other` somebody else's, which only an administrator sets. Both ask
// for the password of the person at the keyboard, so that a browser left open is not enough.
function ChangePasswordDialog({
  other,
  onClose,
  onChanged,
}: {
  other?: { id: string; username: string }
  onClose: () => void
  onChanged?: () => void
}) {
  const { t } = useLanguage()
  const [current, setCurrent] = useState("")
  const [password, setPassword] = useState("")
  const [repeated, setRepeated] = useState("")
  const [error, setError] = useState("")
  const [submitting, setSubmitting] = useState(false)

  async function submit(e: FormEvent) {
    e.preventDefault()
    if (!current) return setError(t("users.currentPasswordRequired"))
    if (!password) return setError(t("users.newPasswordRequired"))
    if (password.length < MIN_PASSWORD_LENGTH) {
      return setError(t("users.passwordTooShort", { min: String(MIN_PASSWORD_LENGTH) }))
    }
    if (password !== repeated) return setError(t("users.passwordsDiffer"))
    setSubmitting(true)
    setError("")
    try {
      if (other) await api.updateUser(other.id, { password, currentPassword: current })
      else await api.changePassword(current, password)
      onChanged?.()
      onClose()
    } catch (err) {
      // The new password was checked above, so what the server refuses is the current one.
      setError(
        !(err instanceof ApiError)
          ? t("users.resetPasswordFailed")
          : err.status === 400
            ? t(other ? "users.yourPasswordWrong" : "users.currentPasswordWrong")
            : err.status === 429
              ? t("login.errorTooMany")
              : err.message
      )
    } finally {
      setSubmitting(false)
    }
  }

  return (
    <Dialog open onOpenChange={(next) => !next && onClose()}>
      <DialogContent>
        <form onSubmit={submit} className="contents">
          <DialogHeader>
            <DialogTitle>
              {other ? t("users.resetPasswordTitle", { username: other.username }) : t("security.changePassword")}
            </DialogTitle>
          </DialogHeader>
          <div className="flex flex-col gap-2">
            <Label htmlFor="current-password">
              {t(other ? "users.yourPasswordLabel" : "users.currentPasswordLabel")}
            </Label>
            <Input
              id="current-password"
              type="password"
              autoComplete="current-password"
              autoFocus
              value={current}
              onChange={(e) => setCurrent(e.target.value)}
            />
            <Label htmlFor="new-password" className="mt-2">
              {t("users.newPasswordLabel")}
            </Label>
            <Input
              id="new-password"
              type="password"
              autoComplete="new-password"
              value={password}
              onChange={(e) => setPassword(e.target.value)}
            />
            <Label htmlFor="repeat-password" className="mt-2">
              {t("users.repeatPasswordLabel")}
            </Label>
            <Input
              id="repeat-password"
              type="password"
              autoComplete="new-password"
              value={repeated}
              onChange={(e) => setRepeated(e.target.value)}
            />
            <FormError>{error}</FormError>
          </div>
          <DialogFooter>
            <Button type="button" variant="outline" onClick={onClose}>
              {t("common.cancel")}
            </Button>
            <Button type="submit" disabled={submitting}>
              {submitting ? t("common.saving") : t("common.save")}
            </Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  )
}

export { ChangePasswordDialog }
