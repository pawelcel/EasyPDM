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

  var lang = (root.getAttribute("lang") || "en").slice(0, 2);
  var WORDS = {
    en: { shot: "Screenshot", close: "Close", prev: "Previous screenshot", next: "Next screenshot", show: "Show screenshot" },
    pl: { shot: "Zrzut ekranu", close: "Zamknij", prev: "Poprzedni zrzut", next: "Następny zrzut", show: "Pokaż zrzut" },
    de: { shot: "Screenshot", close: "Schließen", prev: "Vorheriger Screenshot", next: "Nächster Screenshot", show: "Screenshot zeigen" },
  }[lang] || null;
  if (!WORDS) WORDS = { shot: "Screenshot", close: "Close", prev: "Previous screenshot", next: "Next screenshot", show: "Show screenshot" };

  /* ---------- 2. Screenshots open full size; arrows go through their group ---------- */
  // A group is the images inside one [data-gallery] (the hero carousel, the feature screenshots);
  // an image outside any opens alone, without arrows.
  var lightbox = (function () {
    var box = document.createElement("div");
    box.className = "lightbox";
    box.setAttribute("role", "dialog");
    box.setAttribute("aria-modal", "true");
    box.setAttribute("aria-label", WORDS.shot);
    box.innerHTML =
      "<button class=\"lb-close\" aria-label=\"" + WORDS.close + "\">×</button>" +
      "<button class=\"lb-prev\" aria-label=\"" + WORDS.prev + "\">‹</button>" +
      "<button class=\"lb-next\" aria-label=\"" + WORDS.next + "\">›</button>" +
      "<figure class=\"lb-figure\"><figcaption class=\"lb-caption\"></figcaption></figure>" +
      "<div class=\"lb-count\"></div>";
    document.body.appendChild(box);
    var fig = box.querySelector(".lb-figure");
    var big = document.createElement("img");  // added on the first open: an empty <img> would sit in the page meanwhile
    var list = [], at = 0, onClose = null, lastFocus = null;

    function show(i) {
      at = (i + list.length) % list.length;
      var img = list[at];
      if (!big.parentNode) fig.insertBefore(big, fig.firstChild);
      big.src = img.currentSrc || img.src;
      big.alt = img.alt;
      box.querySelector(".lb-caption").textContent = img.alt;
      box.querySelector(".lb-count").textContent = list.length > 1 ? (at + 1) + " / " + list.length : "";
      box.classList.toggle("single", list.length < 2);
    }
    function open(images, i, closed) {
      list = images; onClose = closed || null; lastFocus = document.activeElement;
      show(i);
      box.classList.add("open");
      box.querySelector(list.length > 1 ? ".lb-next" : ".lb-close").focus({ preventScroll: true });
    }
    function close() {
      if (!box.classList.contains("open")) return;
      box.classList.remove("open");
      if (onClose) onClose(at);
      if (lastFocus && lastFocus.focus) lastFocus.focus({ preventScroll: true });
    }
    box.addEventListener("click", function (e) {
      var t = e.target;
      if (t.closest(".lb-prev")) show(at - 1);
      else if (t.closest(".lb-next")) show(at + 1);
      else if (t === big) { if (list.length > 1) show(at + 1); }
      else close();                                  // the backdrop or the × closes
    });
    document.addEventListener("keydown", function (e) {
      if (!box.classList.contains("open")) return;
      if (e.key === "Escape") close();
      else if (e.key === "ArrowRight") { e.preventDefault(); show(at + 1); }
      else if (e.key === "ArrowLeft") { e.preventDefault(); show(at - 1); }
    });
    var x0 = null;                                   // a swipe on a phone goes to the next or previous one
    box.addEventListener("touchstart", function (e) { x0 = e.touches[0].clientX; }, { passive: true });
    box.addEventListener("touchend", function (e) {
      if (x0 === null || list.length < 2) return;
      var dx = e.changedTouches[0].clientX - x0; x0 = null;
      if (Math.abs(dx) > 50) show(at + (dx < 0 ? 1 : -1));
    });

    Array.prototype.forEach.call(document.querySelectorAll(".shot img"), function (img) {
      if (img.closest(".carousel")) return;        // the carousel opens its own way (below)
      img.addEventListener("click", function () {
        var group = img.closest("[data-gallery]");
        var images = group ? Array.prototype.slice.call(group.querySelectorAll(".shot img")).filter(function (x) { return !x.closest(".carousel"); }) : [img];
        open(images, images.indexOf(img));
      });
    });
    return { open: open };
  })();

  /* ---------- 3. The hero screenshots take turns every 3 seconds ---------- */
  // Paused while the pointer or keyboard focus is on it, while it is scrolled out of sight or the
  // tab is hidden, and while a screenshot is open full size. No automatic turning at all for
  // anyone who asked for reduced motion; the dots still work.
  (function carousel() {
    var fig = document.querySelector(".carousel");
    if (!fig) return;
    var slides = Array.prototype.slice.call(fig.querySelectorAll(".slide"));
    if (slides.length < 2) return;
    var dots = document.createElement("div");
    dots.className = "dots";
    fig.parentNode.insertBefore(dots, fig.nextSibling);
    var at = 0, timer = null, hover = false, seen = true, zoomed = false;
    slides.forEach(function (img, i) {
      var d = document.createElement("button");
      d.type = "button";
      d.setAttribute("aria-label", WORDS.show + " " + (i + 1) + ": " + img.alt);
      d.addEventListener("click", function () { show(i); restart(); });
      dots.appendChild(d);
      img.addEventListener("click", function () {
        zoomed = true; stop();
        lightbox.open(slides, at, function (i) { zoomed = false; show(i); restart(); });
      });
    });
    function show(i) {
      at = (i + slides.length) % slides.length;
      slides.forEach(function (img, n) { img.classList.toggle("on", n === at); });
      Array.prototype.forEach.call(dots.children, function (d, n) {
        if (n === at) d.setAttribute("aria-current", "true"); else d.removeAttribute("aria-current");
      });
    }
    function stop() { if (timer) { clearInterval(timer); timer = null; } }
    function restart() {
      stop();
      if (calm || hover || !seen || zoomed || document.hidden) return;
      timer = setInterval(function () { show(at + 1); }, 3000);
    }
    fig.parentNode.addEventListener("mouseenter", function () { hover = true; stop(); });
    fig.parentNode.addEventListener("mouseleave", function () { hover = false; restart(); });
    fig.parentNode.addEventListener("focusin", function () { hover = true; stop(); });
    fig.parentNode.addEventListener("focusout", function () { hover = false; restart(); });
    document.addEventListener("visibilitychange", restart);
    if ("IntersectionObserver" in window) {
      new IntersectionObserver(function (entries) { seen = entries[0].isIntersecting; restart(); }).observe(fig);
    }
    show(0);
    restart();
  })();

  /* ---------- 4. Sections fade in as they scroll into view ---------- */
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
