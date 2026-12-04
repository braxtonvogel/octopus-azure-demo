// A small CLI an agent (or a person) can reuse to use the app the way a user does.
//   node driver.cjs add "text"      add a note
//   node driver.cjs list [page]     print the notes on a page, newest first, then the paging links
//   node driver.cjs shot out.png [page]   screenshot of a page
// BASE_URL defaults to http://127.0.0.1:5088 (see run.sh).
const { chromium } = require('playwright');

const base = process.env.BASE_URL || 'http://127.0.0.1:5088';

async function withPage(fn) {
  const browser = await chromium.launch();
  try {
    const page = await (await browser.newContext({ viewport: { width: 900, height: 700 } })).newPage();
    return await fn(page);
  } finally {
    await browser.close();
  }
}

const pageUrl = (n) => (n && n !== '1' ? `${base}/?p=${n}` : `${base}/`);

async function readPage(page) {
  const notes = await page.locator('#notes-list li').evaluateAll((els) =>
    els.map((li) => (li.firstChild ? li.firstChild.textContent.trim() : '')));
  const links = await page.locator('#notes-list ~ nav a').allTextContents();
  return { notes, links };
}

async function main() {
  const [cmd, a, b] = process.argv.slice(2);
  if (cmd === 'add' && a) {
    await withPage(async (page) => {
      await page.goto(base + '/');
      await page.fill('#note-text', a);
      // A saved note is a redirect back to the list. A rejected one (blank, too long) is the form shown again.
      const [nav] = await Promise.all([page.waitForNavigation({ waitUntil: 'load' }), page.click('button[type=submit]')]);
      if (!nav || !nav.ok() || !nav.request().redirectedFrom()) {
        throw new Error(`the note was not saved (HTTP ${nav ? nav.status() : 'none'}${nav && nav.ok() ? ', the server showed the form again' : ''})`);
      }
      console.log('added');
    });
  } else if (cmd === 'list') {
    await withPage(async (page) => {
      await page.goto(pageUrl(a));
      const { notes, links } = await readPage(page);
      notes.forEach((t, i) => console.log(`${i + 1}. ${t}`));
      console.log(`links: ${links.join(', ') || '(none)'}`);
    });
  } else if (cmd === 'shot' && a) {
    await withPage(async (page) => {
      await page.goto(pageUrl(b));
      await page.screenshot({ path: a, fullPage: true });
      console.log(`saved ${a}`);
    });
  } else {
    console.error('usage: driver.cjs add "text" | list [page] | shot out.png [page]');
    process.exit(2);
  }
}

main().catch((e) => { console.error(e.message); process.exit(1); });
