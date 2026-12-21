using Newtonsoft.Json;

namespace DiscordBridge
{
    public sealed partial class GifSite
    {
        /// <summary>
        /// Tenor's result grid, search and front page alike: `.UniversalGifList` > `figure.UniversalGifListItem[data-width][data-height]` >
        /// `a[href^="/view/"]` (the GIF's page, id = its trailing number) > `div.Gif` > `picture` > mp4 + webp `source`s and the medium GIF's
        /// `img`. Tenor's combined results also hold stickers (`div.Sticker`, a transparent WebP) and an upload card (`div.Gif.Card`, no /view/
        /// link): neither is taken. Structure only, never words; media only from Tenor's own hosts.
        /// </summary>
        internal static class Script
        {
            private const string CellsOf = @"const cellsOf = (doc) => {
  const grid = doc.querySelector('.UniversalGifList');
  const cells = [];
  if (grid) for (const f of grid.querySelectorAll('figure.UniversalGifListItem')) {
    const a = f.querySelector('a[href^=""/view/""]'); if (!a) continue;
    const href = a.getAttribute('href'); const m = /-(\d+)$/.exec(href); if (!m) continue;
    const img = a.querySelector(':scope > div.Gif picture img'); const src = img && img.getAttribute('src');
    if (!src || !/^https:\/\/media\d*\.tenor\.com\//.test(src)) continue;
    cells.push({ id: m[1], page: 'https://tenor.com' + href, url: src, w: +f.getAttribute('data-width') || 0, h: +f.getAttribute('data-height') || 0 });
  }
  return { cells, grid: !!grid };
};";

            /// <summary>
            /// Klipy's shown page (search or /gifs), rendered by its own scripts: `a[href="/gifs/&lt;slug&gt;"]` cells (stickers, clips and memes link
            /// elsewhere) whose picture is an `img` on Klipy's media hosts (`static*.klipy.com/ii/&lt;hash&gt;/…`; a blurred `data:` preview until it
            /// loads, lazily, near the view). id = the slug; page = the link Discord's picker sends. Structure only, never words.
            /// </summary>
            public const string KlipyRead = @"(() => {
  const cells = [], seen = new Set(), links = document.querySelectorAll('a[href^=""/gifs/""]');
  for (const a of links) {
    const href = a.getAttribute('href'), m = /^\/gifs\/([A-Za-z0-9_-]+)$/.exec(href); if (!m || seen.has(m[1])) continue;
    const img = [...a.querySelectorAll('img')].find(i => /^https:\/\/static\d*\.klipy\.com\/ii\//.test(i.getAttribute('src') || '')); if (!img) continue;
    seen.add(m[1]); const r = a.getBoundingClientRect();
    cells.push({ id: m[1], page: 'https://klipy.com' + href, url: img.getAttribute('src'), w: img.naturalWidth || Math.round(r.width), h: img.naturalHeight || Math.round(r.height) });
  }
  const de = document.documentElement;
  return { cells, grid: links.length > 0, ready: false, y: Math.round(window.scrollY), vh: window.innerHeight, sh: de.scrollHeight };
})()";

            /// <summary>
            /// Klipy's next page: it renders 36 cells as the page scrolls, then a button right below the grid (the first `button` after the last cell,
            /// within 400 px of it; live: "Load More", 36 → 46) appends more. Pressed (a script click: our own browser, not Discord); false = none.
            /// </summary>
            public const string KlipyMore = @"(() => {
  const last = [...document.querySelectorAll('a[href^=""/gifs/""]')].pop(); if (!last) return false;
  const lb = last.getBoundingClientRect().bottom;
  const b = [...document.querySelectorAll('button')].find(x => (last.compareDocumentPosition(x) & Node.DOCUMENT_POSITION_FOLLOWING) && x.getBoundingClientRect().top >= lb - 1 && x.getBoundingClientRect().top - lb < 400);
  if (!b) return false; b.scrollIntoView({ block: 'center' }); b.click(); return true;
})()";

            /// <summary>The cells the shown page holds (hydrated: only those near the view are rendered) and where it is scrolled.</summary>
            public const string Read = "(() => { " + CellsOf + @"
  const r = cellsOf(document), de = document.documentElement;
  r.ready = document.readyState === 'complete'; r.y = Math.round(window.scrollY); r.vh = window.innerHeight; r.sh = de.scrollHeight;
  return r;
})()";

            /// <summary>
            /// The search page's HTML as the server sends it (every cell of its first ~50, before any script hides the far ones), fetched from the
            /// tenor.com page already shown and parsed in the page: no navigation, no hydration, no scrolling. A promise (CDP awaitPromise).
            /// </summary>
            public static string Fetch(string url) => "(async () => { " + CellsOf + @"
  let res;
  try { res = await fetch(" + JsonConvert.SerializeObject(url) + @", { credentials: 'same-origin' }); } catch (e) { return { cells: [], grid: false, ready: true, status: 0 }; }
  if (!res.ok) return { cells: [], grid: false, ready: true, status: res.status };
  const r = cellsOf(new DOMParser().parseFromString(await res.text(), 'text/html'));
  r.ready = true; r.status = res.status; return r;
})()";

            /// <summary>A GIF page's `og:image` link, fetched from the tenor.com page shown (no navigation); null when absent. A promise.</summary>
            public static string PagePicture(string url) => @"(async () => {
  let res; try { res = await fetch(" + JsonConvert.SerializeObject(url) + @", { credentials: 'same-origin' }); } catch (e) { return null; }
  if (!res.ok) return null;
  const m = new DOMParser().parseFromString(await res.text(), 'text/html').querySelector('meta[property=""og:image""]');
  return m ? m.getAttribute('content') : null;
})()";

            /// <summary>To the page's end, where the site appends its next results (the cells skipped on the way were fetched before).</summary>
            public const string ScrollEnd = "(() => { window.scrollTo(0, document.documentElement.scrollHeight); return Math.round(window.scrollY); })()";

            /// <summary>One viewport further down (most of one: cells cut at the edge render on both steps).</summary>
            public const string ScrollStep = "(() => { window.scrollBy(0, Math.round(window.innerHeight * 0.8)); return Math.round(window.scrollY); })()";
        }
    }
}
