// The main path through the app in a real browser, with the committed frontend and a real server:
//   node e2e/main-path.mjs [http://127.0.0.1:5000]
// BROWSER picks the engine: chromium (default), firefox or webkit, which is Safari's.
// Needs the package "playwright" and a server with the default administrator. It leaves a project
// behind, so use a database made for it. On a failure it saves failure.png and exits with 1.
import assert from "node:assert/strict"
import { createRequire } from "node:module"

const browsers = createRequire(import.meta.url)(process.env.PLAYWRIGHT_MODULE ?? "playwright")
const url = process.argv[2] ?? "http://127.0.0.1:5000"
const project = `Press ${Date.now()}`

const browser = await browsers[process.env.BROWSER ?? "chromium"].launch()
const context = await browser.newContext({ viewport: { width: 1360, height: 850 }, acceptDownloads: true })
await context.addInitScript(() => localStorage.setItem("pdm_language", "en"))
const page = await context.newPage()
page.setDefaultTimeout(10_000)

const errors = []
// WebKit reports a request that leaving the page cut short (the app asks for the progress of
// uploads all the time) as one refused by access control. The app only calls its own server, where
// that cannot happen.
page.on("pageerror", (e) => /due to access control checks/.test(e.message) || errors.push(`page: ${e.message}`))
page.on("response", (r) => r.status() >= 500 && errors.push(`${r.status()} ${r.request().method()} ${r.url()}`))

const dialog = () => page.getByRole("dialog")
const button = (name, where = page) => where.getByRole("button", { name, exact: true })

async function step(name, run) {
  await run()
  assert.deepEqual(errors, [], name)
  console.log("ok", name)
}

async function login(password) {
  await page.locator("input").first().fill("admin")
  await page.fill("#login-password", password)
  await page.keyboard.press("Enter")
}

async function addPart(name) {
  await button("+ Item").click()
  await button("Part", dialog()).click()
  await page.fill("#node-name", name)
  await page.keyboard.press("Tab") // closes the list of suggested names
  await button("Manufactured", dialog()).click()
  await button("Add", dialog()).click()
  await dialog().waitFor({ state: "detached" })
  await page.getByText(name).first().click()
}

async function changeStatus(to) {
  await button(`→ ${to}`).click()
  await button("Change status", dialog()).click()
  await dialog().waitFor({ state: "detached" })
}

try {
  await step("a wrong password is refused", async () => {
    await page.goto(url)
    await login("wrong")
    await page.getByText(/wrong|incorrect|invalid/i).first().waitFor()
  })
  await step("log in", async () => {
    await login("admin")
    await button("Log out").waitFor()
  })
  await step("create a project", async () => {
    await page.goto(`${url}/?view=projects`)
    await button("+ Project").click()
    await page.fill("#new-project-name", project)
    await dialog().getByRole("button", { name: /create/i }).click()
    await dialog().waitFor({ state: "detached" })
  })
  await step("add a part", () => addPart("Shaft"))
  await step("attach a file and download it", async () => {
    await page.locator('input[type="file"]').first().setInputFiles({ name: "notes.txt", mimeType: "text/plain", buffer: Buffer.from("hardened") })
    const link = page.getByRole("link", { name: "notes.txt" })
    const file = await context.request.get(new URL(await link.getAttribute("href"), url).href)
    assert.equal(await file.text(), "hardened")
  })
  await step("review and release the part", async () => {
    await changeStatus("In review")
    await changeStatus("Released")
    await page.getByText("rev. A").first().waitFor()
    assert.ok(await page.getByRole("textbox", { name: "Name", exact: true }).isDisabled(), "a released part can be renamed")
  })
  await step("move a part to the recycle bin and restore it", async () => {
    await addPart("Washer")
    await button("Delete completely").click()
    await button("Move to recycle bin", dialog()).click()
    await dialog().waitFor({ state: "detached" })
    await page.goto(`${url}/?view=settings`)
    await page.getByText("Recycle bin", { exact: true }).first().click()
    await button("Restore").first().click()
    await page.getByText("Washer").waitFor({ state: "detached" })
  })
  await step("nothing is wider than a phone", async () => {
    await page.setViewportSize({ width: 390, height: 844 })
    for (const view of ["projects", "items", "users", "settings"]) {
      await page.goto(`${url}/?view=${view}`)
      await page.waitForLoadState("networkidle")
      const extra = await page.evaluate(() => document.documentElement.scrollWidth - innerWidth)
      assert.ok(extra <= 0, `${view}: ${extra} px too wide`)
    }
  })
} catch (e) {
  await page.screenshot({ path: "failure.png" })
  console.log((await page.locator("body").ariaSnapshot()).split("\n").filter((l) => /button|dialog|textbox|heading|alert/.test(l)).slice(-45).join("\n"))
  console.error(errors.join("\n"), e)
  process.exitCode = 1
} finally {
  await browser.close()
}
