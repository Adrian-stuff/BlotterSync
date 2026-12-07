import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { pbkdf2Sync, randomBytes } from "node:crypto";
import { once } from "node:events";
import { access, mkdir, mkdtemp, rm } from "node:fs/promises";
import { tmpdir } from "node:os";
import path from "node:path";
import { DatabaseSync } from "node:sqlite";
import { setTimeout as delay } from "node:timers/promises";
import { fileURLToPath } from "node:url";
import { parseArgs } from "node:util";
import { chromium } from "playwright";

const project = fileURLToPath(new URL("../", import.meta.url));
const { values } = parseArgs({ options: { assembly: { type: "string" }, shots: { type: "string" } } });
const assembly = path.resolve(values.assembly ?? path.join(project, "bin/Release/net8.0/BlotterSync.dll"));
const webRoot = path.join(project, "wwwroot");
const shots = values.shots && path.resolve(values.shots);
const viewports = [
  { width: 1440, height: 900 },
  { width: 1024, height: 768 },
  { width: 768, height: 1024 },
  { width: 390, height: 844 },
  { width: 320, height: 720 },
];

async function findServer(child, readLog) {
  const deadline = Date.now() + 30000;
  while (Date.now() < deadline && child.exitCode === null && child.signalCode === null) {
    const address = readLog().match(/Now listening on: (http:\/\/127\.0\.0\.1:\d+)/)?.[1];
    if (address) {
      const response = await fetch(address + "/api/emergency-hotlines", { signal: AbortSignal.timeout(5000) });
      assert.ok(response.ok && (await response.json()).demo === true, "Layout checks require the isolated demo API.");
      return address;
    }
    await delay(100);
  }
  throw new Error("The isolated .NET layout fixture did not start.\n" + readLog());
}

function seedAdmin(database) {
  const username = "layout.admin";
  const password = randomBytes(24).toString("base64url");
  const salt = randomBytes(16);
  // ASP.NET Core Identity V3 uses this header followed by the salt and derived key.
  const header = Buffer.alloc(13);
  header[0] = 1;
  header.writeUInt32BE(2, 1);
  header.writeUInt32BE(100000, 5);
  header.writeUInt32BE(salt.length, 9);
  const hash = Buffer.concat([header, salt, pbkdf2Sync(password, salt, 100000, 32, "sha512")]).toString("base64");
  const db = new DatabaseSync(database);
  try {
    assert.equal(db.prepare("SELECT COUNT(*) AS count FROM Officers").get().count, 1);
    db.prepare("INSERT INTO Officers (BadgeNumber, FirstName, LastName, Username, PasswordHash, Role, ActiveStatus) VALUES (?, ?, ?, ?, ?, ?, 1)")
      .run("LAYOUT-ADMIN", "Layout", "Administrator", username, hash, "Admin");
  } finally {
    db.close();
  }
  return { username, password };
}

async function visible(locator, context) {
  try {
    await locator.waitFor({ state: "visible", timeout: 6000 });
  } catch (error) {
    throw new Error(context, { cause: error });
  }
}

async function noHorizontalOverflow(page, label) {
  const result = await page.evaluate(() => {
    const root = document.documentElement;
    const offenders = Array.from(document.querySelectorAll("main *, .topbar *")).filter(element => {
      if (element.closest(".table-wrap") || element.getClientRects().length === 0) return false;
      const bounds = element.getBoundingClientRect();
      return bounds.left < -1 || bounds.right > root.clientWidth + 1;
    }).slice(0, 8).map(element => element.className || element.tagName);
    return { content: root.scrollWidth, viewport: root.clientWidth, offenders };
  });
  assert.ok(result.content <= result.viewport + 1,
    label + ": page width " + result.content + " exceeds viewport " + result.viewport + ". " + result.offenders.join(", "));
}

function heading(page, name, level = 1) {
  return page.getByRole("heading", { name, exact: true, level });
}

async function deskChatActions(page, mobile) {
  const mode = page.getByRole("combobox", { name: "Action mode", exact: true });
  await visible(mode, "Action mode should be available in Connections.");
  await page.waitForFunction(() => document.querySelector("#desk-chat-action-mode")?.value === "manual");

  if (mobile) await page.getByRole("button", { name: "Toggle navigation" }).click();
  await page.getByRole("button", { name: "Ask the assistant", exact: true }).click();
  const composer = page.getByRole("textbox", { name: "Message", exact: true });
  await visible(composer, "Desk Chat should open with its message composer.");
  assert.equal(await mode.count(), 0, "Desk Chat should leave its mode setting in Connections.");
  assert.equal(await page.getByRole("button", { name: /^Create (an )?incident report$/i }).count(), 0);
  assert.equal(await page.getByRole("button", { name: "Approve and file" }).count(), 0);
  await noHorizontalOverflow(page, "Desk Chat");

  if (page.viewportSize().width !== viewports[0].width) return;
  const date = "2026-12-05T07:00:00Z";
  const prompt = "Someone reported a missing umbrella. Could you log that in the blotter?";
  const proposal = {
    id: "33a93fcb-59b4-4aa3-8c92-1bd1e489cb39", conversationId: "f".repeat(32),
    mode: "manual", status: "pending", category: "Lost and Found", incidentDate: date,
    location: "Synthetic library", narrative: "A synthetic visitor reported a missing umbrella.",
  };
  await page.route("**/api/agent/chats/*/actions", route => route.fulfill({ json: [proposal] }));
  await page.route("**/api/agent/chat/stream", route => {
    assert.equal(route.request().postDataJSON().message, prompt);
    return route.fulfill({
      contentType: "application/x-ndjson",
      body: JSON.stringify({ type: "chat", chat: {
        id: proposal.conversationId, title: prompt, mode: "chatgpt", status: "open", createdAt: date,
        messages: [{ role: "user", content: prompt, at: date }], steps: [], actions: [proposal],
      } }) + "\n",
    });
  });
  await composer.fill(prompt);
  await page.getByRole("button", { name: "Send", exact: true }).click();
  const card = page.getByRole("region", { name: "Incident report", exact: true });
  await visible(card.getByRole("button", { name: "Approve and file" }), "Approval should appear only after a proposal.");
  await visible(card.getByRole("button", { name: "Reject report" }), "The generated proposal should be rejectable.");
  await page.route("**/api/agent/actions/*/decision", route => {
    assert.equal(route.request().postDataJSON().decision, "reject");
    return route.fulfill({ json: { ...proposal, status: "rejected" } });
  });
  await card.getByRole("button", { name: "Reject report" }).click();
  await visible(card.getByText("Rejected · Manual review"), "A rejected proposal should show its outcome.");
  assert.equal(await card.getByRole("button", { name: "Approve and file" }).count(), 0);
  await noHorizontalOverflow(page, "Desk Chat proposal");
}

async function workspace(page, base, mobile) {
  await page.goto(base + "/workspace.html");
  await page.getByRole("button", { name: "Explore the demo workspace", exact: true }).click();
  await visible(heading(page, "Incident overview"), "The signed-in workspace did not render.");
  await noHorizontalOverflow(page, "Incident overview");
  const menu = page.getByRole("button", { name: "Toggle navigation" });
  if (mobile) {
    await visible(menu, "The mobile navigation toggle is missing.");
    await menu.click();
    assert.equal(await menu.getAttribute("aria-expanded"), "true", "Mobile navigation did not open.");
  } else {
    assert.equal(await menu.isVisible(), false, "Desktop unexpectedly shows the mobile navigation toggle.");
  }
  await page.getByRole("button", { name: /^Incident register\b/ }).click();
  await visible(heading(page, "Incident register"), "The incident register did not open.");
  if (mobile) assert.equal(await menu.getAttribute("aria-expanded"), "false", "Mobile navigation did not close after choosing a page.");
  const search = page.getByRole("searchbox", { name: "Search incidents" });
  await search.fill("black wallet");
  await page.getByRole("button", { name: "Lost and Found", exact: true }).click();
  await visible(heading(page, "Incident detail", 2), "Filtered incident detail did not open.");
  await visible(page.getByRole("button", { name: "Prepare incident brief" }), "Incident brief action is missing.");
  await noHorizontalOverflow(page, "Incident detail");
  if (mobile) await menu.click();
  await page.getByRole("button", { name: "Connections", exact: true }).click();
  await visible(heading(page, "SQLite local database", 3), "The demo Connections panel did not render.");
  await noHorizontalOverflow(page, "Connections");
  await deskChatActions(page, mobile);
  await page.goto(base + "/workspace.html");
  await visible(heading(page, "Incident overview"), "The restored workspace did not render.");
  assert.equal(new URL(page.url()).pathname, "/dashboard.html", "The old workspace address did not move to the shared workspace.");
  const linkedRequests = [];
  page.on("request", request => {
    if (new URL(request.url()).pathname === "/api/staff/incident-density/linked") linkedRequests.push(request);
  });
  await page.goto(base + "/staff-analytics.html");
  await visible(page.getByText(/Verified incidents assigned to you/), "Officer map must use verified records.");
  assert.equal(linkedRequests.length, 0, "The officer analytics page requested administrator map data.");
}

async function dashboard(page, base, mobile, admin) {
  await page.goto(base + "/dashboard.html");
  await visible(heading(page, "Staff sign-in"), "The unsigned dashboard did not route to staff sign-in.");
  await page.getByLabel("Username", { exact: true }).fill(admin.username);
  await page.getByLabel("Password", { exact: true }).fill(admin.password);
  await page.getByRole("button", { name: "Sign in", exact: true }).click();
  await visible(heading(page, "Incident overview"), "Signing in did not open the shared workspace.");
  const menu = page.getByRole("button", { name: "Toggle navigation" });
  if (mobile) await menu.click();
  await page.getByRole("button", { name: "Digital blotter", exact: true }).click();
  await visible(heading(page, "Incident management", 2), "The admin incident register did not render.");
  if (mobile) {
    const cards = page.getByRole("list", { name: "Incident records" });
    await visible(cards, "Mobile administrator records should appear as readable cards.");
    await cards.getByText("Incident narrative", { exact: true }).first().click();
    await visible(cards.getByText(/The property boundaries have not been verified/),
      "An expanded mobile record did not show its narrative.");
  } else {
    await visible(page.getByRole("table"), "Desktop administrator records should appear in a table.");
  }
  await noHorizontalOverflow(page, "Digital blotter");
  await page.getByRole("button", { name: "Encode new blotter" }).click();
  await visible(page.getByRole("dialog", { name: "Encode digital blotter" }), "Encode dialog did not open.");
  await noHorizontalOverflow(page, "Encode dialog");
  await page.getByRole("button", { name: "Close", exact: true }).click();
  if (mobile) await menu.click();
  await page.getByRole("button", { name: "Reports", exact: true }).click();
  await visible(page.getByRole("button", { name: "Export analytics CSV" }), "Administrator export action is missing.");
  await page.evaluate(() => {
    window.print = () => {
      window.printedTracking = [...document.querySelectorAll(".print-report article")]
        .map(article => article.querySelector("dd").textContent);
      setTimeout(() => window.dispatchEvent(new Event("afterprint")), 0);
    };
  });
  const print = page.getByRole("button", { name: "Print blotter report" });
  const blotter = page.getByLabel("Blotter to print");
  assert.equal(await print.isDisabled(), true);
  const choices = (await blotter.locator("option").allTextContents()).slice(1, 3)
    .map(label => label.split(" · ")[0].trim());
  for (const tracking of choices) {
    await page.getByLabel("Find a blotter").fill(tracking);
    assert.equal(await blotter.locator("option").count(), 2);
    await blotter.selectOption(await blotter.locator("option").nth(1).getAttribute("value"));
    await page.getByRole("button", { name: "Add blotter", exact: true }).click();
  }
  await print.click();
  await page.locator(".print-report").waitFor({ state: "detached" });
  assert.deepEqual(await page.evaluate(() => window.printedTracking), choices);
  await page.getByRole("button", { name: "Remove " + choices[0], exact: true }).click();
  await print.click();
  await page.locator(".print-report").waitFor({ state: "detached" });
  assert.deepEqual(await page.evaluate(() => window.printedTracking), choices.slice(1));
  await noHorizontalOverflow(page, "Administrator reports");
  if (mobile) await menu.click();
  await page.getByRole("button", { name: "Incident trends", exact: true }).click();
  const trends = page.getByRole("region", { name: "Incident trends" });
  await visible(trends, "The administrator trends section did not render.");
  await trends.getByLabel("Reporting period").selectOption("0");
  await visible(heading(page, "Incidents by month", 3), "All-history trends did not load.");
  await visible(heading(page, "Incident categories", 3), "The category chart did not load.");
  await visible(heading(page, "Current case status", 3), "The status chart did not load.");
  const density = trends.getByRole("region", { name: "Incident density map" });
  await visible(density.getByText("PostGIS location data is not configured for this server."),
    "The local PostGIS coverage message did not appear.");
  assert.match(await density.innerText(), /Map shows the last 12 weeks/);
  await page.route("**/api/staff/incident-density/linked?*", async route => {
    const query = new URL(route.request().url()).searchParams;
    assert.equal((Date.parse(query.get("through")) - Date.parse(query.get("from"))) / 86400000, 83);
    await route.fulfill({ json: {
      coverage: { spatialStatus: "Available", matchingIncidents: 8, mappedIncidents: 6 },
      cells: [{ latitude: 14.64, longitude: 121.09, count: 4 }, { latitude: 14.645, longitude: 121.09, count: 2 }],
    } });
  });
  await trends.getByRole("button", { name: "Refresh", exact: true }).click();
  await visible(density.getByText("6 mapped of 8 incidents."), "The map coverage did not render.");
  const map = density.getByRole("group", { name: "Mapped incident counts by grid cell" });
  await visible(map.getByRole("button", { name: "Zoom in" }), "The Leaflet map did not load.");
  assert.equal(await map.locator(".leaflet-interactive").count(), 2, "The map did not render both density cells.");
  await noHorizontalOverflow(page, "Incident trends");
  if (mobile) await menu.click();
  await page.getByRole("button", { name: "Advisories", exact: true }).click();
  await visible(heading(page, "Safety advisories", 2), "The administrator advisory editor did not render.");
  await visible(page.getByRole("button", { name: "Save draft" }), "The advisory draft action is missing.");
  await noHorizontalOverflow(page, "Administrator advisories");
  if (mobile) await menu.click();
  await page.getByRole("button", { name: /^Incident register\b/ }).click();
  await visible(heading(page, "Incident register"), "The desk register did not open from the same workspace.");
  await page.unroute("**/api/staff/incident-density/linked?*");
  await page.route("**/api/staff/incident-density/linked?*", async route => {
    const params = new URL(route.request().url()).searchParams;
    const selected = params.get("from") === "2026-09-14" && params.get("through") === "2026-12-06";
    await route.fulfill({ json: {
      coverage: { spatialStatus: "Available", matchingIncidents: 8, mappedIncidents: selected ? 6 : 2 },
      cells: [{ latitude: 14.64, longitude: 121.09, count: selected ? 6 : 2 }],
    } });
  });
  await page.goto(base + "/staff-analytics.html");
  const applyFilters = page.getByRole("button", { name: "Apply filters" });
  await visible(page.getByText("2 mapped of 8 incidents."), "The standalone admin map did not use Supabase-linked locations.");
  await page.getByLabel("From", { exact: true }).fill("2026-09-14");
  await page.getByLabel("Through", { exact: true }).fill("2026-12-06");
  await applyFilters.click();
  await visible(page.getByText("6 mapped of 8 incidents."), "The standalone admin map did not apply the date range.");
  await visible(heading(page, "Verified incidents by local hour", 2), "Verified chart scope was not shown.");
}

async function kiosk(page, base) {
  await page.goto(base + "/kiosk.html");
  await visible(heading(page, "Barangay Malanday public safety kiosk"), "The kiosk did not render.");
  const hotlines = page.getByRole("link", { name: /^Call Demo/ });
  await visible(hotlines.first(), "Demo hotline contacts did not load.");
  assert.equal(await hotlines.count(), 4, "The kiosk did not render all four demo contacts.");
  for (const link of await hotlines.all()) assert.match(await link.getAttribute("href"), /^tel:\+120255501\d\d$/);
  await visible(page.getByText("No active safety advisories.", { exact: true }), "The advisory empty state did not appear.");
  await visible(page.getByRole("combobox", { name: "Reporting period", exact: true }), "The demo public analytics controls did not render.");
  await visible(page.getByRole("table", { name: "Published counts for the selected period" }), "The published analytics table did not render.");
  await noHorizontalOverflow(page, "Public kiosk");
}

async function check(browser, base, viewport, route, run) {
  const mobile = viewport.width <= 700;
  const context = await browser.newContext({ viewport, isMobile: mobile, hasTouch: mobile, reducedMotion: "reduce" });
  const page = await context.newPage();
  page.setDefaultTimeout(7000);
  const errors = [];
  page.on("pageerror", error => errors.push(error.message));
  page.on("response", response => {
    if (response.status() >= 400 && new URL(response.url()).pathname.startsWith("/react/")) {
      errors.push("Frontend asset failed: " + response.status() + " " + response.url());
    }
  });
  const name = route + "-" + viewport.width + "x" + viewport.height;
  try {
    await run(page, base, mobile);
    assert.deepEqual(errors, [], "Browser or asset errors");
    console.log("PASS " + name);
    return true;
  } catch (error) {
    console.error("FAIL " + name + ": " + error.message);
    if (error.cause) console.error(error.cause.message);
    return false;
  } finally {
    try {
      if (shots) {
        await page.evaluate(() => window.scrollTo(0, 0));
        await page.screenshot({ path: path.join(shots, name + ".png"), fullPage: true });
      }
    } finally {
      await context.close();
    }
  }
}

await access(assembly).catch(() => { throw new Error("Build the .NET 8 app first or pass --assembly: " + assembly); });
if (shots) await mkdir(shots, { recursive: true });
const fixture = await mkdtemp(path.join(tmpdir(), "blottersync-layout-"));
const database = path.join(fixture, "layout.db");
const env = {
  ...process.env, ASPNETCORE_ENVIRONMENT: "Development", DOTNET_ENVIRONMENT: "Development",
  DatabaseProvider: "SQLite", Database__EnsureCreated: "true", Demo__Enabled: "true",
  ConnectionStrings__LocalConnection: "Data Source=" + database,
  ResidentIntake__DatabasePath: path.join(fixture, "resident-intake.db"),
  AdministrativeAudit__DatabasePath: path.join(fixture, "administrative-audit.db"),
  PublicAnalytics__DatabasePath: path.join(fixture, "public-analytics.db"),
  Jwt__Key: randomBytes(48).toString("base64"), Jwt__Issuer: "BlotterSyncLayout", Jwt__Audience: "LayoutFixture",
  AI__Provider: "local", AI__ApiKey: "",
  Logging__LogLevel__Default: "Warning",
  "Logging__LogLevel__Microsoft.Hosting.Lifetime": "Information",
};
const server = spawn("dotnet", [assembly, "--urls", "http://127.0.0.1:0", "--webroot", webRoot], { cwd: fixture, env, windowsHide: true });
let log = "", launchError;
server.on("error", error => { launchError = error; log += "\n" + error.message; });
for (const stream of [server.stdout, server.stderr]) {
  stream.setEncoding("utf8").on("data", chunk => { log = (log + chunk).slice(-10000); });
}
let browser;
try {
  const base = await findServer(server, () => log);
  const admin = seedAdmin(database);
  browser = await chromium.launch({ executablePath: process.env.LAYOUT_BROWSER_PATH });
  const checks = [["workspace", workspace], ["dashboard", (page, url, mobile) => dashboard(page, url, mobile, admin)], ["kiosk", kiosk]];
  let passed = 0;
  const total = viewports.length * checks.length;
  for (const viewport of viewports) {
    for (const [route, run] of checks) {
      if (await check(browser, base, viewport, route, run)) passed++;
    }
  }
  console.log(passed + "/" + total + " layout checks passed.");
  if (passed !== total) process.exitCode = 1;
} finally {
  try {
    await browser?.close();
  } finally {
    if (!launchError && server.exitCode === null && server.signalCode === null) {
      const exited = once(server, "exit");
      server.kill();
      await exited;
    }
    await rm(fixture, { recursive: true, force: true, maxRetries: 3 });
  }
}
