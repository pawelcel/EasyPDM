// The page's moving parts, all optional: without JavaScript the page reads the same, only still.
// Animations stay off for visitors who asked their system for reduced motion.
(function () {
  "use strict";
  var root = document.documentElement;
  root.classList.remove("no-js");
  root.classList.add("js");
  var calm = window.matchMedia && window.matchMedia("(prefers-reduced-motion: reduce)").matches;

  /* ---------- 1. A messy file name becomes the one the PDM gives ---------- */
  // Plays once, on arrival, and then stays still: a loop pulled the eye away from the page.
  (function rename() {
    var oldEl = document.getElementById("old-name");
    var box = oldEl && oldEl.parentNode;
    if (!oldEl || calm) return;
    var text = oldEl.textContent;
    var n = 0;
    box.classList.remove("solved");
    oldEl.textContent = "";
    (function step() {
      oldEl.textContent = text.slice(0, ++n);
      if (n < text.length) setTimeout(step, 28 + Math.random() * 40);
      else setTimeout(function () { box.classList.add("solved"); }, 700);  // strike it, show the PDM's
    })();
  })();

  /* ---------- 2. Screenshots open full size ---------- */
  (function lightbox() {
    var box = document.createElement("div");
    box.className = "lightbox";
    box.setAttribute("role", "dialog");
    var lang = (root.getAttribute("lang") || "en").slice(0, 2);
    var words = { en: ["Screenshot", "Close"], pl: ["Zrzut ekranu", "Zamknij"], de: ["Screenshot", "Schließen"] }[lang] || ["Screenshot", "Close"];
    box.setAttribute("aria-label", words[0]);
    box.innerHTML = "<button aria-label=\"" + words[1] + "\">×</button>";
    document.body.appendChild(box);
    var big = document.createElement("img");  // added on the first click: an empty <img> would sit in the page meanwhile
    big.alt = "";
    function close() { box.classList.remove("open"); }
    box.addEventListener("click", close);
    document.addEventListener("keydown", function (e) { if (e.key === "Escape") close(); });
    Array.prototype.forEach.call(document.querySelectorAll(".shot img"), function (img) {
      img.addEventListener("click", function () {
        if (!big.parentNode) box.insertBefore(big, box.firstChild);
        big.src = img.currentSrc || img.src; big.alt = img.alt; box.classList.add("open");
      });
    });
  })();

  /* ---------- 3. Sections fade in as they scroll into view ---------- */
  // Shown once its top comes into the window -- or once it is above the window: an element
  // skipped by a fast scroll (End key, dragging the scrollbar) must not stay hidden, which an
  // IntersectionObserver alone allowed.
  (function reveal() {
    if (calm || !window.requestAnimationFrame) return;
    var items = Array.prototype.slice.call(document.querySelectorAll(".why .card, .feature, .cad-card, .install .card, .learn .card, .faq details, .reveal"));
    root.classList.add("anim");  // only now may anything start hidden
    items.forEach(function (el, n) {
      el.classList.add("reveal");
      el.style.transitionDelay = (n % 4) * 70 + "ms";
    });
    var queued = false;
    function check() {
      queued = false;
      var line = window.innerHeight * 0.92;
      items = items.filter(function (el) {
        if (el.getBoundingClientRect().top < line) { el.classList.add("in"); return false; }
        return true;
      });
      if (!items.length) { window.removeEventListener("scroll", later); window.removeEventListener("resize", later); }
    }
    function later() { if (!queued) { queued = true; requestAnimationFrame(check); } }
    window.addEventListener("scroll", later, { passive: true });
    window.addEventListener("resize", later);
    check();
  })();
})();
