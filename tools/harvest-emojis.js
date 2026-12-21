// One step of tools/harvest-emojis.py (dev only), run in the web session with Discord's emoji picker open: records the rendered headers and cells
// into window.__harv, scrolls the grid one viewport, and returns {done, cells}. With window.__harvRead set it returns the result instead:
// {categories: [category key per header, in order], emojis: [{c: key, n: [shortcodes], u: code points in hex joined by '-'}]} — standard emojis only (no data-id).
// Category keys = the picker's category column aria-labels (recent, people, nature, food, …; a server's own section is labeled with its name):
// headers and column items run in the same order. A cell's category = the header whose first row is the nearest at or above the cell's row.
(() => {
  const p = document.querySelector('#emoji-picker-tab-panel'); if (!p) return { error: 'no picker' };
  const g = p.querySelector('#emoji-picker-grid'); if (!g) return { error: 'no grid' };
  const scrolls = e => e.scrollHeight > e.clientHeight + 40 && /(auto|scroll)/.test(getComputedStyle(e).overflowY);
  let sc = g; while (sc && !scrolls(sc)) sc = sc.parentElement;
  if (!sc) sc = [...g.querySelectorAll('*')].find(scrolls);
  if (!sc) return { error: 'no scroller' };
  // a fresh harvest starts at the top of the grid (it keeps its scroll position between openings)
  if (!window.__harv) { window.__harv = { headers: {}, cells: {} }; sc.scrollTop = 0; return { done: false, cells: 0 }; }
  const h = window.__harv;
  const nav = [...p.querySelectorAll('[data-list-item-id^="emoji-picker-categories___"]')].map(e => e.getAttribute('aria-label'));
  if (window.__harvRead) {
    const starts = Object.entries(h.headers).sort((a, b) => a[1] - b[1]);
    const keyOf = row => { let k = null; starts.forEach(([text, start], i) => { if (start <= row) k = nav[i] || text; }); return k; };
    const emojis = Object.values(h.cells).filter(c => !c.id).map(c => ({ c: keyOf(c.row), n: c.names, u: c.u }));
    return { categories: starts.map(([text], i) => nav[i] || text), emojis };
  }
  // rendered items in document order: a header's first row = the row of the first cell after it
  let pending = [];
  [...g.querySelectorAll('*')].forEach(e => {
    if (/(^| )header_/.test(String(e.className)) && e.getAttribute('role') === 'button') pending.push(e.textContent.trim());
    else if (/^emoji-picker-grid-/.test(e.id)) {
      const row = +e.getAttribute('aria-rowindex');
      pending.forEach(t => { if (!(t in h.headers)) h.headers[t] = row; }); pending = [];
      const b = e.querySelector('button'); if (!b) return;
      const names = (e.textContent.trim() || (b.querySelector('img') || {}).alt || '').split(' ').filter(x => /^:.+:$/.test(x)).map(x => x.slice(1, -1));
      const s = b.getAttribute('data-surrogates') || '';
      h.cells[e.id + '@' + row] = { row, id: b.getAttribute('data-id'), u: [...s].map(ch => ch.codePointAt(0).toString(16)).join('-'), names: names.length ? names : [b.getAttribute('data-name')] };
    }
  });
  const before = sc.scrollTop; sc.scrollTop = before + sc.clientHeight * 0.8;
  return { done: sc.scrollTop === before, cells: Object.keys(h.cells).length };
})()
