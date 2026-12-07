// 文档站点脚本：主题切换、移动端导航、复制按钮、本页目录高亮、站内搜索。
// 在 <head> 里同步加载：先设好主题避免闪烁，其余等 DOM 就绪。
(function () {
  "use strict";
  var KEY = "u8co-theme";
  var root = document.documentElement;
  try {
    var saved = localStorage.getItem(KEY);
    if (saved === "light" || saved === "dark") root.setAttribute("data-theme", saved);
  } catch (e) { /* 存储不可用时跟随系统 */ }

  function systemDark() {
    return window.matchMedia && window.matchMedia("(prefers-color-scheme: dark)").matches;
  }

  function toggleTheme() {
    var current = root.getAttribute("data-theme") || (systemDark() ? "dark" : "light");
    var next = current === "dark" ? "light" : "dark";
    root.setAttribute("data-theme", next);
    try { localStorage.setItem(KEY, next); } catch (e) { /* 忽略 */ }
  }

  function setupNav() {
    var button = document.querySelector(".nav-toggle");
    var scrim = document.querySelector(".scrim");
    if (!button) return;
    function set(open) {
      document.body.classList.toggle("nav-open", open);
      button.setAttribute("aria-expanded", open ? "true" : "false");
      if (scrim) scrim.hidden = !open;
    }
    button.addEventListener("click", function () { set(!document.body.classList.contains("nav-open")); });
    if (scrim) scrim.addEventListener("click", function () { set(false); });
    document.addEventListener("keydown", function (e) { if (e.key === "Escape") set(false); });
    // 只滚动侧栏本身，不动页面（免得打断 #锚点 跳转）。
    var sidebar = document.querySelector(".sidebar");
    var current = document.querySelector('.sidebar a[aria-current="page"]');
    if (sidebar && current) {
      var top = current.getBoundingClientRect().top - sidebar.getBoundingClientRect().top;
      sidebar.scrollTop += top - sidebar.clientHeight / 2;
    }
  }

  function copyText(text, button) {
    // 按钮原文存一次：连点时不会把「已复制」当成原文。
    if (!button.hasAttribute("data-label")) button.setAttribute("data-label", button.textContent);
    function done() {
      button.classList.add("done");
      button.textContent = "已复制";
      clearTimeout(button._copyTimer);
      button._copyTimer = setTimeout(function () {
        button.textContent = button.getAttribute("data-label");
        button.classList.remove("done");
      }, 1200);
    }
    function fallback() {
      var area = document.createElement("textarea");
      area.value = text;
      area.setAttribute("readonly", "");
      area.style.position = "fixed";
      area.style.top = "-1000px";
      area.style.opacity = "0";
      document.body.appendChild(area);
      area.select();
      try { if (document.execCommand("copy")) done(); } catch (e) { /* 忽略 */ }
      document.body.removeChild(area);
    }
    if (navigator.clipboard && navigator.clipboard.writeText) {
      navigator.clipboard.writeText(text).then(done, fallback);
      return;
    }
    fallback();
  }

  function setupCopy() {
    document.addEventListener("click", function (e) {
      var button = e.target.closest ? e.target.closest("button.copy") : null;
      if (!button) return;
      var text = button.getAttribute("data-copy");
      if (text === null) {
        var block = button.closest(".code");
        var code = block ? block.querySelector("pre code") : null;
        text = code ? code.textContent : "";
      }
      copyText(text, button);
    });
  }

  function setupToc() {
    var links = Array.prototype.slice.call(document.querySelectorAll(".toc a"));
    if (!links.length || !("IntersectionObserver" in window)) return;
    var byId = {};
    links.forEach(function (a) { byId[decodeURIComponent(a.getAttribute("href").slice(1))] = a; });
    var observer = new IntersectionObserver(function (entries) {
      entries.forEach(function (entry) {
        if (!entry.isIntersecting) return;
        links.forEach(function (a) { a.classList.remove("active"); });
        var link = byId[entry.target.id];
        if (link) link.classList.add("active");
      });
    }, { rootMargin: "-60px 0px -70% 0px" });
    Object.keys(byId).forEach(function (id) {
      var heading = document.getElementById(id);
      if (heading) observer.observe(heading);
    });
  }

  // ---------- 搜索 ----------
  var index = null;
  var loading = null;

  function loadIndex() {
    if (index) return Promise.resolve(index);
    if (loading) return loading;
    var base = document.body.getAttribute("data-root") || "";
    loading = fetch(base + "search-index.json").then(function (r) {
      if (!r.ok) throw new Error("search-index.json " + r.status);
      return r.json();
    }).then(function (data) {
      index = data.pages || [];
      index.forEach(function (page) {
        page._title = (page.title || "").toLowerCase();
        page._text = [page.title, page.summary, page.keys || ""].join(" ").toLowerCase();
        (page.sections || []).forEach(function (s) {
          s._title = (s.title || "").toLowerCase();
          s._text = [s.title, s.keys || ""].join(" ").toLowerCase();
        });
      });
      return index;
    }).catch(function (err) {
      loading = null;  // 下次再试，不把一次失败缓存下来
      throw err;
    });
    return loading;
  }

  function search(query) {
    var q = query.trim().toLowerCase();
    if (!q || !index) return [];
    var hits = [];
    index.forEach(function (page) {
      if (page._text.indexOf(q) >= 0) {
        hits.push({ score: page._title.indexOf(q) >= 0 ? 0 : 2, title: page.title, page: page.summary, url: page.url });
      }
      (page.sections || []).forEach(function (s) {
        if (s._text.indexOf(q) < 0) return;
        hits.push({ score: s._title.indexOf(q) >= 0 ? 1 : 3, title: s.title, page: page.title, url: page.url + "#" + s.id });
      });
    });
    hits.sort(function (a, b) { return a.score - b.score; });
    return hits.slice(0, 20);
  }

  function resultItem(hit, i, base) {
    var li = document.createElement("li");
    li.setAttribute("role", "option");
    li.id = "search-option-" + i;
    var a = document.createElement("a");
    a.href = base + hit.url;
    a.tabIndex = -1;
    var t = document.createElement("span");
    t.className = "r-title";
    t.textContent = hit.title;
    var p = document.createElement("span");
    p.className = "r-page";
    p.textContent = hit.page || "";
    a.appendChild(t);
    a.appendChild(p);
    li.appendChild(a);
    return li;
  }

  function setupSearch() {
    var input = document.getElementById("search-input");
    var list = document.getElementById("search-results");
    var status = document.getElementById("search-status");
    if (!input || !list) return;
    var base = document.body.getAttribute("data-root") || "";
    var selected = -1;
    var current = [];

    function close() {
      list.hidden = true;
      if (status && status.className === "search-empty") status.className = "visually-hidden";
      input.setAttribute("aria-expanded", "false");
      input.removeAttribute("aria-activedescendant");
      selected = -1;
      current = [];
    }
    function mark() {
      Array.prototype.forEach.call(list.children, function (li, i) {
        li.setAttribute("aria-selected", i === selected ? "true" : "false");
        if (i === selected && li.scrollIntoView) li.scrollIntoView({ block: "nearest" });
      });
      if (selected >= 0) input.setAttribute("aria-activedescendant", "search-option-" + selected);
      else input.removeAttribute("aria-activedescendant");
    }
    function show(hits) {
      current = hits;
      selected = hits.length ? 0 : -1;
      list.textContent = "";
      hits.forEach(function (hit, i) { list.appendChild(resultItem(hit, i, base)); });
      setStatus(hits.length ? hits.length + " 个结果" : "没有结果", !hits.length);
      list.hidden = !hits.length;
      input.setAttribute("aria-expanded", hits.length ? "true" : "false");
      mark();
    }
    // 结果数只念给读屏；「没有结果」「加载失败」也显示出来。
    function setStatus(text, visible) {
      if (!status) return;
      status.textContent = text;
      status.className = visible && text ? "search-empty" : "visually-hidden";
    }
    function go(url) {
      close();
      window.location.href = url;
    }
    function run() {
      if (!input.value.trim()) { close(); setStatus("", false); return; }
      loadIndex().then(function () { show(search(input.value)); }, function () {
        close();
        setStatus("搜索索引加载失败", true);
      });
    }
    input.addEventListener("input", run);
    input.addEventListener("focus", function () { loadIndex().catch(function () {}); if (input.value.trim()) run(); });
    input.addEventListener("keydown", function (e) {
      if (e.isComposing || e.keyCode === 229) return;  // 输入法正在组字
      if (e.key === "Escape") { close(); input.blur(); return; }
      if (list.hidden || !current.length) return;
      if (e.key === "ArrowDown") { selected = (selected + 1) % current.length; mark(); e.preventDefault(); }
      else if (e.key === "ArrowUp") { selected = (selected - 1 + current.length) % current.length; mark(); e.preventDefault(); }
      else if (e.key === "Enter" && selected >= 0) { e.preventDefault(); go(base + current[selected].url); }
    });
    list.addEventListener("click", function (e) {
      var a = e.target.closest ? e.target.closest("a") : null;
      if (a) close();  // 同页锚点也收起下拉
    });
    document.addEventListener("click", function (e) {
      if (!e.target.closest || !e.target.closest(".search")) close();
    });
    document.addEventListener("keydown", function (e) {
      var el = document.activeElement;
      var tag = (el && el.tagName) || "";
      var editable = tag === "INPUT" || tag === "TEXTAREA" || tag === "SELECT" || (el && el.isContentEditable);
      if (e.key === "/" && !editable && !e.metaKey && !e.ctrlKey && !e.altKey) {
        input.focus();
        e.preventDefault();
      }
    });
  }

  document.addEventListener("DOMContentLoaded", function () {
    var theme = document.querySelector(".theme-toggle");
    if (theme) theme.addEventListener("click", toggleTheme);
    setupNav();
    setupCopy();
    setupToc();
    setupSearch();
  });
})();
