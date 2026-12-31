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
// uploads all the time) as a failed one, which the app words as a lost connection. The other
// engines do not, so there such an error still counts. Its messages come with the name in front.
const cutShort = (e) => process.env.BROWSER === "webkit" && /due to access control checks|^(Error: )?No connection to the server\.$/.test(e.message)
page.on("pageerror", (e) => cutShort(e) || errors.push(`page: ${e.message}`))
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
  await step("a reload opens the same item again", async () => {
    const name = page.getByRole("textbox", { name: "Name", exact: true })
    await page.goto(`${url}/?view=projects`)
    await page.getByRole("combobox").filter({ hasText: /project/i }).first().click()
    await page.getByRole("option", { name: project }).click()
    await page.getByText("Washer").first().click()
    await page.waitForURL(/view=projects&projectId=.+&item=/)
    const item = new URL(page.url()).searchParams.get("item")
    // In the project it was opened in, and from a link to the item alone.
    for (const address of [page.url(), `${url}/?item=${item}`]) {
      await page.goto(address)
      for (let i = 0; i < 2; i++) {
        await page.waitForFunction(() => document.querySelector("#part-name")?.value === "Washer")
        assert.equal(new URL(page.url()).searchParams.get("item"), item)
        if (address.includes("projectId")) await button("Remove from structure").waitFor()
        await page.reload()
      }
    }
    await name.waitFor()
  })
  await step("leaving the page in the middle of typing asks first", async () => {
    const leave = async () => {
      const asked = page.waitForEvent("dialog", { timeout: 1500 }).then(async (d) => {
        assert.equal(d.type(), "beforeunload")
        await d.dismiss()
        return true
      }, () => false)
      await page.evaluate(() => void setTimeout(() => location.reload(), 0))
      return asked
    }
    await page.locator("#part-prop-notes").click()
    await page.keyboard.type("half a no")
    assert.ok(await leave(), "the page was left without a question")
    assert.equal(await page.locator("#part-prop-notes").inputValue(), "half a no")
    const saved = page.waitForResponse((r) => r.request().method() !== "GET" && r.ok())
    await page.keyboard.press("Enter")
    await saved
    await page.waitForLoadState("networkidle")
    assert.ok(!(await leave()), "asked although everything was saved")
    await page.waitForFunction(() => document.querySelector("#part-prop-notes")?.value === "half a no")
  })
  await step("a save without a connection keeps the text, and it can be saved afterwards", async () => {
    const notes = page.locator("#part-prop-notes")
    const unconfirmed = page.getByText("The server did not confirm the save.")
    await context.setOffline(true)
    await notes.fill("typed offline")
    await notes.blur()
    await unconfirmed.waitFor()
    assert.equal(await notes.inputValue(), "typed offline")
    assert.equal(await page.getByText(/failed to fetch|networkerror|load failed/i).count(), 0)
    await context.setOffline(false)
    await page.waitForResponse((r) => r.url().endsWith("/api/auth/me") && r.ok())
    await page.waitForLoadState("networkidle")
    assert.equal(await notes.inputValue(), "typed offline")
    await notes.focus()
    await notes.blur()
    await unconfirmed.waitFor({ state: "detached" })
    await page.reload()
    await page.waitForFunction(() => document.querySelector("#part-prop-notes")?.value === "typed offline")
  })
  await step("a save whose answer got lost is shown as saved", async () => {
    const notes = page.locator("#part-prop-notes")
    const unconfirmed = page.getByText("The server did not confirm the save.")
    await page.route("**/properties", async (route) => {
      await route.fetch()
      await route.abort("connectionreset")
    }, { times: 1 })
    await notes.fill("saved, not confirmed")
    await notes.blur()
    await unconfirmed.waitFor()
    await unconfirmed.waitFor({ state: "detached" })
    assert.equal(await notes.inputValue(), "saved, not confirmed")
    await page.reload()
    await page.waitForFunction(() => document.querySelector("#part-prop-notes")?.value === "saved, not confirmed")
  })
  await step("a second change made before the page has read the first is not taken for a colleague's", async () => {
    const slow = async (route) => {
      await new Promise((done) => setTimeout(done, 1000))
      await route.continue()
    }
    await page.route(/\/api\/items\?/, slow)
    const currency = page.locator("#part-price ~ [role=combobox], #part-price ~ button").first()
    for (const name of ["EUR", "USD"]) {
      const saved = page.waitForResponse((r) => r.url().endsWith("/properties") && r.request().method() === "PATCH")
      await currency.click()
      await page.getByRole("option", { name }).click()
      assert.equal((await saved).status(), 200)
    }
    await page.waitForLoadState("networkidle")
    await page.unroute(/\/api\/items\?/, slow)
    const item = new URL(page.url()).searchParams.get("item")
    assert.equal(await page.evaluate(async (id) => (await (await fetch(`/api/items/${id}`)).json()).properties.currency, item), "USD")
  })
  await step("the bar over the list holds its buttons, in German at 200% too", async () => {
    await page.setViewportSize({ width: 800, height: 500 })
    const german = await context.newPage()
    await german.addInitScript(() => localStorage.setItem("pdm_language", "de"))
    await german.setViewportSize({ width: 800, height: 500 })
    const item = new URL(page.url()).searchParams.get("item")
    const projectId = await page.evaluate(async (name) => (await (await fetch("/api/projects")).json()).find((p) => p.name === name).id, project)
    for (const address of [`?item=${item}`, `?view=projects&projectId=${projectId}&item=${item}`]) {
      await german.goto(`${url}/${address}`)
      const last = german.locator("main button", { hasText: "Vollständig löschen" }).first()
      await last.waitFor()
      assert.equal(await german.evaluate(() => document.documentElement.lang), "de")
      const outside = await last.evaluate((b) => {
        const row = b.parentElement
        const bar = row.closest(".bg-card").getBoundingClientRect()
        return [...row.children].map((c) => c.getBoundingClientRect())
          .filter((r) => r.top < bar.top || r.bottom > bar.bottom || r.left < bar.left || r.right > bar.right).length
      })
      assert.equal(outside, 0, `${address}: buttons outside the bar`)
    }
    await german.close()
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
