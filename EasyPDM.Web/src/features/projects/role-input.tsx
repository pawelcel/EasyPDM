import { Input } from "@/components/ui/input"
import { DraftNote } from "@/components/draft-note"
import { useDraft } from "@/hooks/use-draft"

// The role of a person in a project, saved when the field is left.
function RoleInput({
  draftKey,
  role,
  autoFocus,
  placeholder,
  label,
  onSave,
}: {
  draftKey: string
  role: string
  autoFocus: boolean
  placeholder: string
  label: string
  // Resolves to the error, or null when it was saved.
  onSave: (role: string) => Promise<unknown>
}) {
  const draft = useDraft(role, draftKey)
  return (
    <div className="flex-1">
      <Input
        autoFocus={autoFocus}
        value={draft.text}
        placeholder={placeholder}
        aria-label={label}
        aria-invalid={draft.unconfirmed || undefined}
        onChange={(e) => draft.set(e.target.value)}
        onBlur={() => {
          const next = draft.text.trim()
          if (next !== role) void onSave(next).then((err) => err && draft.failed(err))
        }}
      />
      <DraftNote draft={draft} />
    </div>
  )
}

export { RoleInput }
