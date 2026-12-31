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
  // Resolves to whether it was saved.
  onSave: (role: string) => Promise<boolean>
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
          if (next !== role) void onSave(next).then((ok) => ok || draft.keep())
        }}
      />
      <DraftNote show={draft.unconfirmed} />
    </div>
  )
}

export { RoleInput }
