export function formatSize(size: number | null): string {
  if (size === null) return ""
  if (size < 1024) return `${size} B`
  if (size < 1024 * 1024) return `${(size / 1024).toFixed(1)} KB`
  return `${(size / (1024 * 1024)).toFixed(1)} MB`
}

export function formatUploadedAt(uploadedAt: string | null, language: string): string {
  if (!uploadedAt) return ""
  return new Date(uploadedAt).toLocaleString(language)
}
