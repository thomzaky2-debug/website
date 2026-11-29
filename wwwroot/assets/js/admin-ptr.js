(function () {
  // Pull-to-refresh for the installed admin app (standalone PWA or Android WebView app).
  var standalone = (window.matchMedia && matchMedia('(display-mode: standalone)').matches) || navigator.standalone === true;
  // The Android admin app is a plain WebView (UA contains "wv"), which has no native pull-to-refresh either.
  standalone = standalone || /; wv\)/.test(navigator.userAgent);
  if (!standalone) return;
  document.documentElement.classList.add('ptr-enabled');
  var THRESHOLD = 70, MAX = 110;
  var el = document.createElement('div');
  el.className = 'ptr-indicator';
  el.setAttribute('aria-hidden', 'true');
  el.innerHTML = '<svg viewBox="0 0 24 24" width="22" height="22" fill="none" stroke="currentColor" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"><path d="M20 12a8 8 0 1 1-2.6-5.9"/><path d="M20 4v5h-5"/></svg>';
  document.body.appendChild(el);
  var startY = 0, startX = 0, pulling = false, dist = 0, busy = false, tracking = false;

  function blocked(target) {
    if (!target || !target.closest) return true;
    if (target.closest('input,textarea,select,[contenteditable="true"],[role="dialog"],dialog[open],details[open] > summary + *,.custom-select-menu')) return true;
    if (document.activeElement && /^(INPUT|TEXTAREA|SELECT)$/.test(document.activeElement.tagName)) return true;
    for (var n = target; n && n !== document.body; n = n.parentElement) {
      var cs = getComputedStyle(n);
      if (/(auto|scroll)/.test(cs.overflowY) && n.scrollHeight > n.clientHeight && n.scrollTop > 0) return true;
      if (/(auto|scroll)/.test(cs.overflowX) && n.scrollWidth > n.clientWidth) return true;
    }
    return false;
  }
  function setPull(d) {
    dist = d;
    el.style.transform = 'translate(-50%, ' + (d - 48) + 'px) rotate(' + (d * 3) + 'deg)';
    el.style.opacity = String(Math.min(1, d / THRESHOLD));
    el.classList.toggle('ptr-ready', d >= THRESHOLD);
  }
  function reset() {
    pulling = false; tracking = false;
    el.classList.add('ptr-animate');
    el.style.transform = ''; el.style.opacity = '';
    el.classList.remove('ptr-ready', 'ptr-loading');
    setTimeout(function () { el.classList.remove('ptr-animate'); }, 250);
    dist = 0; busy = false;
  }
  document.addEventListener('touchstart', function (e) {
    tracking = false; pulling = false;
    if (busy || e.touches.length !== 1 || window.scrollY > 0 || blocked(e.target)) return;
    startY = e.touches[0].clientY; startX = e.touches[0].clientX; tracking = true;
  }, { passive: true });
  document.addEventListener('touchmove', function (e) {
    if (!tracking || busy) return;
    var dy = e.touches[0].clientY - startY, dx = e.touches[0].clientX - startX;
    if (!pulling) {
      if (window.scrollY > 0 || dy < 0) { tracking = false; return; }
      if (Math.abs(dx) > Math.abs(dy) || dy < 12) return;
      pulling = true;
    }
    if (e.cancelable) e.preventDefault();
    setPull(Math.min(MAX, (dy - 12) * 0.5));
  }, { passive: false });
  function end() {
    if (!pulling) { tracking = false; return; }
    if (dist >= THRESHOLD) {
      busy = true; pulling = false; tracking = false;
      el.classList.add('ptr-animate', 'ptr-loading');
      el.style.transform = 'translate(-50%, 16px)'; el.style.opacity = '1';
      var done = function () { setTimeout(reset, 250); };
      try {
        var p = window.NileShopAsync && window.NileShopAsync.refresh();
        if (p && p.then) p.then(function (ok) { if (ok === false) location.reload(); else done(); }, function () { location.reload(); });
        else location.reload();
      } catch (err) { location.reload(); }
    } else reset();
  }
  document.addEventListener('touchend', end, { passive: true });
  document.addEventListener('touchcancel', function () { if (pulling) reset(); tracking = false; }, { passive: true });
})();
