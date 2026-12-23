// Starts a download the way a click on a link does, so that DownloadCheck sees it too.
export function downloadFile(url: string, checked = false) {
  const link = document.createElement("a")
  link.href = url
  link.download = ""
  if (checked) link.dataset.checked = ""
  document.body.append(link)
  link.click()
  link.remove()
}
