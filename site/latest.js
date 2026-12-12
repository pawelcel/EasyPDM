// Points "Download for Windows" straight at the installer of the latest release and shows its
// version. One request to GitHub's public API from the visitor's browser; if it fails (offline,
// rate limit), the button keeps linking to the release page, which works just as well.
(function () {
  var button = document.getElementById("dl-windows");
  var version = document.getElementById("version");
  if (!button || !window.fetch) return;
  fetch("https://api.github.com/repos/pawelcel/EasyPDM/releases/latest", { headers: { Accept: "application/vnd.github+json" } })
    .then(function (r) { return r.ok ? r.json() : null; })
    .then(function (release) {
      if (!release) return;
      var exe = (release.assets || []).find(function (a) { return /_Windows_v.*\.exe$/.test(a.name); });
      if (exe) button.href = exe.browser_download_url;
      // The word comes from the page (data-prefix), so each language version says it in its own.
      if (release.tag_name) version.textContent = (version.getAttribute("data-prefix") || "Version") + " " + release.tag_name.replace(/^v/, "");
    })
    .catch(function () { /* keep the release page link */ });
})();
