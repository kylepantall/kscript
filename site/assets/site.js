// The few things the site does in the browser: copy buttons, the header's glass deepening as you scroll, and
// the logo playing its \< animation. The install tabs are a live component, so they need nothing here.
(function () {
  document.addEventListener('click', function (e) {
    var btn = e.target.closest('[data-copy]');
    if (!btn) return;
    var label = btn.querySelector('.copy-label');
    var done = function (text) {
      if (label) label.textContent = text;
      setTimeout(function () { if (label) label.textContent = 'Copy'; }, 1800);
    };
    if (navigator.clipboard) navigator.clipboard.writeText(btn.dataset.copy || '').then(function () { done('Copied'); }, function () { done('Select it'); });
    else done('Select it');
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
})();
