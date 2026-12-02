// Field-test documents of the live site's test set (D-112): a tester guide per set (sets 1-5), role cards for a field session (set 6),
// a preview of each with every password replaced, and a small TEST lab report PDF for the "Rapor PDF" field.
//   node tools/tester-guide/build.mjs --in <folder with test-set-logins.csv, test-set-logins.txt, test-set-sets.csv> --out <folder>
// Options: --guides 1-5 (sets that get a guide), --cards 6 (the set of the role cards), --no-pdf.
// The inputs hold live passwords: this script never prints them. They are written only into the documents in --out; the previews
// carry •••••• instead. The platform administrator's account is never put into any document.
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { renderGuide, renderCards } from './content.mjs';

const here = path.dirname(fileURLToPath(import.meta.url));
const repo = path.resolve(here, '..', '..');
const MASK = '••••••';
const EXCLUDED = new Set(['selin.aydin']);   // the platform administrator: never in a document

// ---------------------------------------------------------------- arguments
const args = process.argv.slice(2);
const opt = (name, def) => { const i = args.indexOf('--' + name); return i >= 0 && args[i + 1] && !args[i + 1].startsWith('--') ? args[i + 1] : def; };
const flag = name => args.includes('--' + name);
if (flag('help') || !opt('in') || !opt('out')) {
    console.log('usage: node tools/tester-guide/build.mjs --in <Downloads> --out <Downloads\\TOP4-saha-testi> [--guides 1-5] [--cards 6] [--no-pdf]');
    process.exit(flag('help') ? 0 : 1);
}
const IN = path.resolve(opt('in')), OUT = path.resolve(opt('out'));
const range = s => { const [a, b] = String(s).split('-').map(Number); return Array.from({ length: (b || a) - a + 1 }, (_, i) => a + i); };
const GUIDE_SETS = range(opt('guides', '1-5'));
const CARD_SET = Number(opt('cards', '6'));

// ---------------------------------------------------------------- inputs (read, never printed)
function csv(file) {
    const text = fs.readFileSync(path.join(IN, file), 'utf8').replace(/^﻿/, '');
    const rows = [];
    let row = [], cell = '', quoted = false;
    for (let i = 0; i < text.length; i++) {
        const c = text[i];
        if (quoted) {
            if (c === '"' && text[i + 1] === '"') { cell += '"'; i++; }
            else if (c === '"') quoted = false;
            else cell += c;
        } else if (c === '"') quoted = true;
        else if (c === ',') { row.push(cell); cell = ''; }
        else if (c === '\n' || c === '\r') {
            if (c === '\r' && text[i + 1] === '\n') i++;
            row.push(cell); cell = '';
            if (row.some(x => x !== '')) rows.push(row);
            row = [];
        } else cell += c;
    }
    row.push(cell);
    if (row.some(x => x !== '')) rows.push(row);
    const head = rows.shift().map(h => h.trim().toLowerCase());
    return rows.map(r => Object.fromEntries(head.map((h, i) => [h, (r[i] ?? '').trim()])));
}

const passwords = new Map();
const accounts = csv('test-set-logins.csv')
    .filter(r => r.username && !EXCLUDED.has(r.username))
    .map(r => {
        passwords.set(r.username, r.password);
        const set = /\(set (\d+)\)/i.exec(r.role)?.[1];
        return { user: r.username, person: r.person, org: r.organization, role: r.role.replace(/\s*\(set \d+\)/i, ''), order: Number(r['login order']) || 99, set: set ? Number(set) : null };
    })
    .sort((a, b) => a.order - b.order || (a.set ?? 0) - (b.set ?? 0));
if (!accounts.length) throw new Error('test-set-logins.csv: no accounts');

// the live address, the test inbox and the finished batch's Honey Story: only URLs are taken from the txt (password lines never match)
const txt = fs.readFileSync(path.join(IN, 'test-set-logins.txt'), 'utf8');
const urls = [...txt.matchAll(/https:\/\/[^\s"'<>)]+/g)].map(m => m[0].replace(/[.,;]+$/, ''));
const base = urls.find(u => /^https:\/\/[^/]+\/?$/.test(u))?.replace(/\/$/, '') ?? new URL(urls[0]).origin;
const inbox = urls.find(u => /\/TestInbox\b/i.test(u)) ?? base + '/TestInbox';
const story = urls.find(u => /\/honeystory\//i.test(u));
if (!story) throw new Error('test-set-logins.txt: no Honey Story link');
const historyBatch = /batch "([^"]+)"/.exec(txt)?.[1] ?? null;

function expand(rangeText) {
    const [a, b] = rangeText.split(/\s+-\s+/).map(s => s.trim());
    const m1 = /^(.*?)(\d+)$/.exec(a), m2 = /^(.*?)(\d+)$/.exec(b ?? a);
    if (!m1 || !m2 || m1[1] !== m2[1]) throw new Error('cannot expand the code range ' + rangeText);
    const width = m1[2].length, out = [];
    for (let n = Number(m1[2]); n <= Number(m2[2]); n++) out.push(m1[1] + String(n).padStart(width, '0'));
    return out;
}
const sets = csv('test-set-sets.csv').map(r => {
    const ap = /^(.+?)\s*\/\s*(.+?)\s*\/\s*(.+?)\s*\(\s*([-\d.]+)\s*,\s*([-\d.]+)\s*\)\s*,\s*(\d+)\s*hives?$/i.exec(r.apiary);
    if (!ap) throw new Error(`set ${r.set}: cannot read the apiary`);
    const name = r['beekeeper to register'];
    const cut = name.lastIndexOf(' ');
    return {
        n: Number(r.set), consumerUser: r['consumer username'], consumerName: r.consumer,
        bee: {
            name, first: name.slice(0, cut), last: name.slice(cut + 1), birth: r['birth date'],
            birthTr: r['birth date'].split('-').reverse().join('.'), registry: r['registry number'],
            phone: r['beekeeper phone'], digits: r['beekeeper phone'].replace(/\D/g, ''),
            province: ap[1], district: ap[2], locality: ap[3], lat: ap[4], lng: ap[5], hives: ap[6]
        },
        labels: expand(r['seal labels']), plastics: expand(r['plastic seals']), box: r['association container']
    };
});

// suggested values (docs/partner-test/values.json) and the chestnut values of the test set's own history (TestSetCast.json)
const values = JSON.parse(fs.readFileSync(path.join(repo, 'docs', 'partner-test', 'values.json'), 'utf8'));
const castPath = path.join(repo, 'TOP4HONEYCHAINS', 'TOP4HoneyChains.Web', 'Services', 'OrgModel', 'TestSet', 'TestSetCast.json');
const cast = JSON.parse(fs.readFileSync(castPath, 'utf8'));
const own = cast.history?.values ?? {};
const suggested = key => own[key] ?? values.numbers[key] ?? values.texts[key];
const ccp0 = values.ccp0;

// ---------------------------------------------------------------- HTML helpers (passwords only through pw/pwText)
function helpers(mask) {
    const esc = s => String(s ?? '').replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');
    const copy = v => mask === 'cards' ? '' : ` <button class="copy" data-copy="${esc(v)}" type="button">Kopyala</button>`;
    const secret = user => {
        const p = passwords.get(user);
        if (p === undefined) throw new Error('no password for ' + user);
        return p;
    };
    return {
        mask: mask === true,
        esc, copy,
        ui: t => `<span class="ui">${esc(t)}</span>`,
        val: (v, c = true) => `<span class="val">${esc(v)}</span>${c ? copy(v) : ''}`,
        code: v => `<span class="val">${esc(v)}</span>`,
        msg: t => `<span class="msg">"${esc(t)}"</span>`,
        arrow: ' <span class="arrow">→</span> ',
        link: (u, text) => `<a class="url" href="${esc(u)}" target="_blank" rel="noopener">${esc(text ?? u)}</a>`,
        pw: user => mask === true ? `<span class="pw">${MASK}</span>` : `<span class="pw">${esc(secret(user))}</span>${copy(secret(user))}`,
        pwText: user => mask === true ? MASK : esc(secret(user))
    };
}

// ---------------------------------------------------------------- output
const read = p => fs.readFileSync(path.join(here, p), 'utf8');
const fill = (tpl, map) => tpl.replace(/\{\{(\w+)\}\}/g, (_, k) => map[k] ?? '');
fs.mkdirSync(OUT, { recursive: true });
const written = [];
const context = { base, inbox, story, historyBatch, accounts, sets, suggested, ccp0 };

function write(name, html) {
    fs.writeFileSync(path.join(OUT, name + '.html'), html, 'utf8');
    written.push(name + '.html');
}

for (const n of GUIDE_SETS) {
    const set = sets.find(s => s.n === n);
    if (!set) throw new Error(`no set ${n} in test-set-sets.csv`);
    for (const preview of n === GUIDE_SETS[0] ? [false, true] : [false]) {
        const page = renderGuide({ ...context, set }, helpers(preview));
        const name = `TOP4-test-rehberi-set${n}` + (preview ? '-onizleme' : '');
        write(name, fill(read('templates/guide.html'), {
            storageKey: `top4-saha-testi-set${n}${preview ? '-onizleme' : ''}`, title: page.title, subtitle: page.subtitle,
            drawer: page.drawer, body: page.body, css: read('assets/guide.css'), js: read('assets/guide.js')
        }));
    }
}
{
    const set = sets.find(s => s.n === CARD_SET);
    if (!set) throw new Error(`no set ${CARD_SET} in test-set-sets.csv`);
    for (const preview of [false, true]) {
        const page = renderCards({ ...context, set }, helpers(preview ? true : 'cards'));
        const name = `TOP4-rol-kartlari-set${CARD_SET}` + (preview ? '-onizleme' : '');
        write(name, fill(read('templates/cards.html'), { title: page.title, body: page.body, css: read('assets/cards.css'), js: '' }));
    }
}
// a TEST lab report for the "Rapor PDF" field (never the guide's own PDF: that one holds passwords)
write('TOP4-ornek-laboratuvar-raporu', read('templates/lab-report.html'));

if (!flag('no-pdf')) {
    const pw = path.join(repo, 'docs', 'manual', 'capture', 'node_modules', 'playwright-core', 'index.mjs');
    const { chromium } = await import(pathToFileURL(pw).href);
    const browser = await chromium.launch({ channel: 'chrome', headless: true });
    try {
        const page = await browser.newPage();
        for (const file of written) {
            await page.goto(pathToFileURL(path.join(OUT, file)).href, { waitUntil: 'networkidle' }).catch(() => {});
            await page.evaluate(() => document.querySelectorAll('details').forEach(d => { d.open = true; }));
            await page.emulateMedia({ media: 'print' });
            const pdf = file.replace(/\.html$/, '.pdf');
            await page.pdf({ path: path.join(OUT, pdf), format: 'A4', printBackground: true, preferCSSPageSize: true });
            await page.emulateMedia({ media: 'screen' });
        }
    } finally { await browser.close(); }
    // the lab report is wanted as PDF only
    fs.rmSync(path.join(OUT, 'TOP4-ornek-laboratuvar-raporu.html'), { force: true });
}
console.log(`written to ${OUT}:`);
for (const f of written) console.log('  ' + f.replace(/\.html$/, '') + (flag('no-pdf') ? '.html' : f.startsWith('TOP4-ornek') ? '.pdf' : '.html/.pdf'));
