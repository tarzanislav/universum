// ==UserScript==
// @name         UNIVERSUM – Zásobník TMDB
// @namespace    https://github.com/tarzanislav/universum
// @version      __UNIVERSUM_VERSION__
// @description  Filmy, seriály a plagáty z TMDB a ČSFD do Zásobníka TMDB v UNIVERSUM. Posiela len na tento počítač (127.0.0.1).
// @match        https://www.themoviedb.org/movie/*
// @match        https://www.themoviedb.org/tv/*
// @match        https://www.csfd.cz/film/*
// @match        https://www.csfd.sk/film/*
// @grant        GM_xmlhttpRequest
// @connect      127.0.0.1
// @updateURL    http://127.0.0.1:__UNIVERSUM_PORT__/universum.user.js?k=__UNIVERSUM_KEY__
// @downloadURL  http://127.0.0.1:__UNIVERSUM_PORT__/universum.user.js?k=__UNIVERSUM_KEY__
// @run-at       document-idle
// @noframes
// ==/UserScript==

(function () {
  'use strict';
  const PORT = __UNIVERSUM_PORT__;
  const KEY = '__UNIVERSUM_KEY__';
  const AUTOMATIC = __UNIVERSUM_AUTOMATIC__;
  const CSFD = /(^|\.)csfd\.(cz|sk)$/.test(location.hostname);
  const title = CSFD ? location.pathname.match(/^\/film\/(\d+)/) : location.pathname.match(/^\/(movie|tv)\/(\d+)/);
  if (!title) {
    return;
  }

  // ČSFD links the title on IMDb: UNIVERSUM finds it on TMDB by it
  function imdb() {
    const link = document.querySelector('a[href*="imdb.com/title/tt"]');
    const id = link && link.href.match(/\/title\/(tt\d{5,10})/);
    return id ? id[1] : null;
  }

  // a text of the page, its spaces joined; '' when there is none
  function text(selector) {
    const element = document.querySelector(selector);
    return element ? element.textContent.replace(/\s+/g, ' ').trim() : '';
  }

  // what a page of ČSFD says of its title (owner, 22. 11. 2026: a poster drawn by AI for a title not on TMDB) – the original
  // name, the genres, the countries and the plot; only to UNIVERSUM on this computer
  function about(data) {
    let described = null;
    document.querySelectorAll('script[type="application/ld+json"]').forEach(function (script) {
      try {
        const json = JSON.parse(script.textContent);
        if (json && (json['@type'] === 'Movie' || json['@type'] === 'TVSeries')) {
          described = json;
        }
      } catch (e) { }
    });
    const names = Array.prototype.map.call(document.querySelectorAll('.film-names li'), function (item) {
      return item.textContent.replace(/\s+/g, ' ').replace(/\((více|viac)\)/g, '').trim();
    }).filter(function (name) { return name.length > 0; });
    data.o = names.length > 0 ? names[0] : '';
    data.g = text('.genres') || (described && described.genre ? [].concat(described.genre).join(' / ') : '');
    data.c = text('.origin').split(/,\s*\d/)[0].trim();
    data.p = text('.plot-full p') || text('.plot-full') || text('.plot-preview p') || text('.plot-preview') ||
      (described && typeof described.description === 'string' ? described.description : '');
  }

  function post(path, data, done) {
    if (CSFD) {
      data.m = imdb();
      if (path === '/csfd') {
        about(data);
      }
    }

    GM_xmlhttpRequest({
      method: 'POST',
      url: 'http://127.0.0.1:' + PORT + path,
      headers: { 'Content-Type': 'application/json', 'X-Universum-Key': KEY },
      data: JSON.stringify(data),
      timeout: 5000,
      onload: function (answer) { done(answer.status); },
      onerror: function () { done(0); },
      ontimeout: function () { done(-1); }
    });
  }

  function send(button) {
    post(CSFD ? '/csfd' : '/tmdb', { u: location.href, t: document.title, a: !button }, function (status) {
      if (!button) {
        return;
      }

      if (status === 204 || status === 202) {
        button.textContent = __T_ADDED__;
      } else if (status === 0 && !CSFD) {
        // UNIVERSUM does not run: the address universum:// starts it with the page
        button.textContent = __T_OPENING__;
        location.href = 'universum://tmdb?u=' + encodeURIComponent(location.href) + '&t=' + encodeURIComponent(document.title);
      } else if (status <= 0) {
        button.textContent = __T_SILENT__;
      } else {
        button.textContent = __T_REFUSED__ + ' (' + status + ')';
      }
    });
  }

  const style = 'position:fixed;z-index:2147483647;border:0;border-radius:20px;color:#fff;cursor:pointer;' +
    'font:600 14px/1.2 system-ui,sans-serif;box-shadow:0 2px 10px rgba(0,0,0,.35);';
  const button = document.createElement('button');
  button.type = 'button';
  button.textContent = __T_BUTTON__;
  button.style.cssText = style + 'right:18px;bottom:18px;padding:9px 16px;background:#01b4e4';
  button.addEventListener('click', function () { send(button); });
  document.body.appendChild(button);

  // one film or series is sent by itself once (owner, 8. 11. 2026: its seasons and episodes are the same title)
  const sent = 'universum-' + (CSFD ? 'csfd' : title[1]) + '-' + (CSFD ? title[1] : title[2]);
  let known = false;
  try { known = sessionStorage.getItem(sent) === '1'; } catch (e) { }
  // owner, 17. 12. 2026: a page of ČSFD only by the click on its button (into Zásobník ČSFD), never by itself
  if (AUTOMATIC && !known && !CSFD) {
    try { sessionStorage.setItem(sent, '1'); } catch (e) { }
    send(null);
  }

  // a poster under the mouse gets the button "plagát do UNIVERSUM" (owner, 8. 11. 2026: posters of ČSFD too)
  function tmdbPoster(address) {
    if (/\/images\/posters/.test(location.pathname)) {
      return true;
    }

    const size = address.match(/\/t\/p\/w(\d+)_and_h(\d+)/);
    return !!size && size[2] / size[1] > 1.4 && size[2] / size[1] < 1.6;
  }

  function posterOf(img) {
    const addresses = [img.currentSrc, img.src, img.getAttribute('data-src')];
    const set = img.getAttribute('srcset') || img.getAttribute('data-srcset');
    if (set) {
      set.split(',').forEach(function (part) { addresses.push(part.trim().split(/\s+/)[0]); });
    }

    for (const raw of addresses) {
      if (!raw) {
        continue;
      }

      const address = raw.indexOf('//') === 0 ? 'https:' + raw : raw;
      if (CSFD ? /^https:\/\/image\.pmgstatic\.com\/(cache\/resized\/[a-z0-9]+\/)?files\/images\/film\/posters\//.test(address)
               : /^https:\/\/(image\.tmdb\.org|media\.themoviedb\.org)\/t\/p\/[a-z0-9_]+\/[A-Za-z0-9]+\.(jpg|png|webp)$/.test(address) && tmdbPoster(address)) {
        return address;
      }
    }

    return null;
  }

  const pick = document.createElement('button');
  pick.type = 'button';
  pick.style.cssText = style + 'display:none;padding:6px 12px;font-size:12px;background:#0d253f';
  document.body.appendChild(pick);
  let shown = null;
  let address = null;
  document.addEventListener('mousemove', function (e) {
    const img = document.elementsFromPoint(e.clientX, e.clientY).find(function (el) { return el.tagName === 'IMG'; });
    const found = img && img.getBoundingClientRect().width >= 60 ? posterOf(img) : null;
    if (!found) {
      pick.style.display = 'none';
      shown = null;
      return;
    }

    if (img !== shown) {
      shown = img;
      address = found;
      pick.textContent = __T_POSTER__;
    }

    const box = img.getBoundingClientRect();
    pick.style.left = (box.left + 6) + 'px';
    pick.style.top = (box.top + 6) + 'px';
    pick.style.display = 'block';
  }, { passive: true });
  window.addEventListener('scroll', function () { pick.style.display = 'none'; shown = null; }, { passive: true });
  pick.addEventListener('click', function (e) {
    e.preventDefault();
    e.stopPropagation();
    const chosen = address;
    pick.textContent = __T_SENDING__;
    post('/poster', { u: location.href, t: document.title, i: chosen, a: false }, function (status) {
      pick.textContent = status === 202 || status === 204 ? __T_POSTERSENT__ : status <= 0 ? __T_SILENT__ : __T_REFUSED__ + ' (' + status + ')';
    });
  }, true);
})();
