(function () {
  var link = document.getElementById('back-to-top');
  if (!link) return;
  function update() { link.hidden = window.scrollY < 400; }
  window.addEventListener('scroll', update, { passive: true });
  update();
})();
