(function () {
  var root = document.documentElement;
  document.addEventListener('click', function (event) {
    var button = event.target.closest && event.target.closest('[data-shop-view]');
    if (!button) return;
    var mode = button.getAttribute('data-shop-view') === 'list' ? 'list' : 'grid';
    root.setAttribute('data-shop-view', mode);
    try { localStorage.setItem('shopView', mode); } catch (e) { }
  });
})();
