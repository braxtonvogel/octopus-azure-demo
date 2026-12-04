// Walks the feature map (FEATURE-MAP.md) in a real browser against the running app.
// Fails (exit 1) on the first broken expectation, on any console error, and on any failed request.
// Leaves screenshots and a video in ./artifacts so a reviewer can look instead of reading code.
const { chromium } = require('playwright');
const fs = require('node:fs');
const path = require('node:path');

const base = process.env.BASE_URL || 'http://127.0.0.1:5088';
const out = path.join(__dirname, 'artifacts');
fs.rmSync(out, { recursive: true, force: true });
fs.mkdirSync(out, { recursive: true });

const problems = [];
let step = 0;
function check(cond, message) {
  if (!cond) { throw new Error(message); }
}

(async () => {
  const browser = await chromium.launch();
  const context = await browser.newContext({
    viewport: { width: 900, height: 700 },
    recordVideo: { dir: out, size: { width: 900, height: 700 } },
  });
  const page = await context.newPage();
  page.on('console', (m) => { if (m.type() === 'error') { problems.push(`console error: ${m.text()}`); } });
  page.on('pageerror', (e) => problems.push(`page error: ${e.message}`));
  page.on('requestfailed', (r) => problems.push(`request failed: ${r.url()} ${r.failure()?.errorText}`));
  page.on('response', (r) => { if (r.status() >= 400) { problems.push(`HTTP ${r.status()} for ${r.url()}`); } });

  const shot = (name) => page.screenshot({ path: path.join(out, `${String(++step).padStart(2, '0')}-${name}.png`), fullPage: true });
  const texts = () => page.locator('#notes-list li').evaluateAll((els) => els.map((li) => li.firstChild.textContent.trim()));
  // Adds a note and waits for the page that follows. Fails unless the server accepted it (a redirect back to the list).
  const add = async (text) => {
    await page.fill('#note-text', text);
    const [nav] = await Promise.all([page.waitForNavigation({ waitUntil: 'load' }), page.click('button[type=submit]')]);
    check(nav && nav.request().redirectedFrom(), `the note "${text.slice(0, 30)}" was not accepted by the server`);
  };

  try {
    // F1 Home page
    await page.goto(base + '/');
    check((await page.title()).includes('Notes'), 'F1: the page title does not contain "Notes"');
    check((await page.locator('h1').innerText()) === 'Notes', 'F1: the heading is not "Notes"');
    check(await page.locator('#note-text').isVisible(), 'F1: the note box is missing');
    check(await page.locator('button[type=submit]').isVisible(), 'F1: the Add note button is missing');
    await shot('home-empty');

    // F2 + F3 Add notes, newest first
    for (let i = 1; i <= 7; i++) { await add(`note ${i}`); }
    let list = await texts();
    check(list[0] === 'note 7', `F2/F3: the newest note should be first, got "${list[0]}"`);
    check(list.length === 5, `F4: page 1 should show 5 notes, got ${list.length}`);
    await shot('page-1');

    // F4 Paging
    check((await page.locator('#notes-list ~ nav a').allTextContents()).join() === 'Older', 'F4: page 1 should only offer "Older"');
    await Promise.all([page.waitForURL(/\?p=2$/), page.click('#notes-list ~ nav a:has-text("Older")')]);
    list = await texts();
    check(list.join() === 'note 2,note 1', `F4: page 2 should show note 2, note 1, got ${list.join()}`);
    check((await page.locator('#notes-list ~ nav a').allTextContents()).join() === 'Newer', 'F4: page 2 should only offer "Newer"');
    await shot('page-2');
    await Promise.all([page.waitForURL(/\/(\?p=1)?$/), page.click('#notes-list ~ nav a:has-text("Newer")')]);

    // F5 Markup is shown as text
    await add('<b id="bold-x">bold</b><script>window.__ran = true</script>');
    check((await texts())[0].includes('<b id="bold-x">'), 'F5: markup should be shown as text');
    check((await page.locator('#bold-x').count()) === 0, 'F5: a note created a real <b> element');
    check((await page.evaluate(() => window.__ran)) !== true, 'F5: a script inside a note ran');
    await shot('markup-as-text');

    // F6 Blank note
    const before = (await texts()).join('|');
    await page.fill('#note-text', '    ');
    const [blank] = await Promise.all([page.waitForNavigation({ waitUntil: 'load' }), page.click('button[type=submit]')]);
    check(blank && !blank.request().redirectedFrom(), 'F6: a blank note was accepted by the server');
    await page.goto(base + '/');
    check((await texts()).join('|') === before, 'F6: a blank note changed the list');

    // F7 Length limit
    await page.fill('#note-text', 'x'.repeat(600));
    const len = (await page.inputValue('#note-text')).length;
    check(len === 500, `F7: the box should hold at most 500 characters, held ${len}`);

    // F8 Counter is off by default
    check((await page.locator('#note-counter').count()) === 0, 'F8: the counter shows although the flag is off');
    await shot('final');
  } catch (e) {
    problems.unshift(e.message);
    await shot('failure').catch(() => {});
  }

  await context.close(); // flushes the video
  await browser.close();

  if (problems.length > 0) {
    console.error('RUNTIME VERIFICATION FAILED');
    problems.forEach((p) => console.error(' - ' + p));
    process.exit(1);
  }
  console.log(`RUNTIME VERIFICATION PASSED (F1-F8). Screenshots and video: ${out}`);
})();
