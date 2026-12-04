// The few things the site does in the browser: copy buttons, the header's glass deepening as you scroll,
// the logo playing its \< animation, the language menu, and opening the release an address names. The install tabs are a live
// component, so they need nothing here.
(function () {
  document.addEventListener('click', function (e) {
    var btn = e.target.closest('[data-copy]');
    if (!btn) return;
    var label = btn.querySelector('.copy-label');
    if (label && !btn.dataset.idle) btn.dataset.idle = label.textContent;
    var idle = btn.dataset.idle || '';
    var copied = btn.dataset.copied || 'Copied';
    var select = btn.dataset.select || 'Select it';
    var done = function (text) {
      if (label) label.textContent = text;
      setTimeout(function () { if (label) label.textContent = idle; }, 1800);
    };
    if (navigator.clipboard) navigator.clipboard.writeText(btn.dataset.copy || '').then(function () { done(copied); }, function () { done(select); });
    else done(select);
  });

  var header = document.querySelector('.site-header');
  var onScroll = function () { if (header) header.classList.toggle('scrolled', scrollY > 8); };
  addEventListener('scroll', onScroll, { passive: true });
  onScroll();

  var play = function (logo) {
    if (logo.classList.contains('is-playing')) return;
    logo.classList.add('is-playing');
    var chev = logo.querySelector('.ks-chev');
    if (chev) chev.addEventListener('animationend', function () { logo.classList.remove('is-playing'); }, { once: true });
  };
  document.querySelectorAll('.ks-logo').forEach(function (logo) {
    var host = logo.closest('a, .ks-logo-host') || logo;
    host.addEventListener('mouseenter', function () { play(logo); });
    host.addEventListener('focus', function () { play(logo); });
    if (logo.hasAttribute('data-autoplay')) setTimeout(function () { play(logo); }, 500);
  });

  // The language: kept in the orimovo_lang cookie that every orimovo.co.uk site shares, so the
  // choice follows the visitor there. It holds the language alone (pt, zh), as the other sites
  // read it. A language picked from the menu sets it, and so does ?lang=, which other Orimovo
  // sites add to their links, when the page has moved to that language; then ?lang= is taken
  // out of the address.
  var remember = function (code) {
    var shared = /(^|\.)orimovo\.co\.uk$/.test(location.hostname) ? '; domain=orimovo.co.uk' : '';
    var secure = location.protocol === 'https:' ? '; Secure' : '';
    document.cookie = 'orimovo_lang=' + code.split('-')[0].toLowerCase() + '; path=/; max-age=31536000; SameSite=Lax' + shared + secure;
  };
  var params = new URLSearchParams(location.search);
  if (params.has('lang')) {
    var asked = params.get('lang').split('-')[0].toLowerCase();
    if (asked === document.documentElement.lang.split('-')[0].toLowerCase()) remember(asked);
    params.delete('lang');
    var rest = params.toString();
    history.replaceState(history.state, '', location.pathname + (rest ? '?' + rest : '') + location.hash);
  }

  // The header's menus (language and, on narrow screens, the links) are details elements:
  // a click outside or Escape closes them, and opening one closes the other.
  var menus = document.querySelectorAll('.lang-menu, .nav-menu');
  menus.forEach(function (m) {
    m.addEventListener('toggle', function () { if (m.open) menus.forEach(function (o) { if (o !== m) o.open = false; }); });
  });
  document.addEventListener('click', function (e) { menus.forEach(function (m) { if (m.open && !m.contains(e.target)) m.open = false; }); });
  document.addEventListener('keydown', function (e) {
    if (e.key !== 'Escape') return;
    menus.forEach(function (m) { if (m.open) { m.open = false; m.querySelector('summary').focus(); } });
  });
  var menu = document.querySelector('.lang-menu');
  if (menu) {
    menu.addEventListener('click', function (e) {
      var choice = e.target.closest('[data-lang]');
      if (choice) remember(choice.dataset.lang);
    });
  }

  // The releases page: an address naming a release (/releases#v0.56.1) opens it, and scrolls to it.
  var openRelease = function () {
    var id = decodeURIComponent(location.hash.slice(1));
    var release = id && document.getElementById(id);
    if (!release || release.tagName !== 'DETAILS') return;
    release.open = true;
    release.scrollIntoView();
  };
  addEventListener('hashchange', openRelease);
  openRelease();
})();
