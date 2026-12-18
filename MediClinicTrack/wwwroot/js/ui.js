// Visual layer only: icons on buttons, hover labels, loading animations.
// Pages still work (with plain text buttons) if this file does not load.
(function () {
    "use strict";

    var paths = {
        x: "<path d='M6 6l12 12M18 6L6 18'/>",
        plus: "<path d='M12 5v14M5 12h14'/>",
        check: "<path d='M5 12l5 5 9-10'/>",
        edit: "<path d='M4 20h4L19 9l-4-4L4 16zM13 7l4 4'/>",
        role: "<circle cx='9' cy='8' r='4'/><path d='M2 21c0-4 3-6 7-6 1 0 2 .1 3 .4M15 14h6l-2-2M21 18h-6l2 2'/>",
        key: "<circle cx='7' cy='12' r='3.5'/><path d='M10.5 12H21M17 12v3M20 12v2'/>",
        power: "<path d='M12 3v9M6.3 6.8a8 8 0 1 0 11.4 0'/>",
        trash: "<path d='M4 7h16M10 11v6M14 11v6M6 7l1 13h10l1-13M9 7V4h6v3'/>",
        clock: "<circle cx='12' cy='12' r='9'/><path d='M12 7v5l3 2'/>",
        calendar: "<rect x='3' y='5' width='18' height='16' rx='2'/><path d='M3 10h18M8 3v4M16 3v4'/>",
        "calendar-plus": "<rect x='3' y='5' width='18' height='16' rx='2'/><path d='M3 10h18M8 3v4M16 3v4M12 13v5M9.5 15.5h5'/>",
        "calendar-x": "<rect x='3' y='5' width='18' height='16' rx='2'/><path d='M3 10h18M8 3v4M16 3v4M10 13.5l4 4M14 13.5l-4 4'/>",
        today: "<rect x='3' y='5' width='18' height='16' rx='2'/><path d='M3 10h18M8 3v4M16 3v4'/><circle cx='12' cy='15.5' r='1.5'/>",
        left: "<path d='M15 5l-7 7 7 7'/>",
        right: "<path d='M9 5l7 7-7 7'/>",
        back: "<path d='M19 12H5M11 6l-6 6 6 6'/>",
        search: "<circle cx='11' cy='11' r='7'/><path d='M16.5 16.5L21 21'/>",
        filter: "<path d='M3 5h18l-7 8v6l-4-2v-4z'/>",
        "filter-x": "<path d='M3 5h14l-5 6v8l-3-2v-6zM16 15l5 5M21 15l-5 5'/>",
        eye: "<path d='M2 12s3.5-7 10-7 10 7 10 7-3.5 7-10 7S2 12 2 12z'/><circle cx='12' cy='12' r='3'/>",
        list: "<path d='M9 6h11M9 12h11M9 18h11M4 6h.01M4 12h.01M4 18h.01'/>",
        copy: "<rect x='9' y='9' width='11' height='11' rx='2'/><path d='M5 15V5a1 1 0 0 1 1-1h10'/>",
        refresh: "<path d='M20 11a8 8 0 1 0-2 6M20 4v7h-7'/>",
        pause: "<path d='M9 5v14M15 5v14'/>",
        play: "<path d='M7 5l12 7-12 7z'/>",
        expand: "<path d='M7 9l5-5 5 5M7 15l5 5 5-5'/>",
        collapse: "<path d='M7 4l5 5 5-5M7 20l5-5 5 5'/>",
        shield: "<path d='M12 3l8 3v6c0 5-3.5 8-8 9-4.5-1-8-4-8-9V6z'/><path d='M9 12l2 2 4-4'/>",
        "user-plus": "<circle cx='9' cy='8' r='4'/><path d='M2 21c0-4 3-6 7-6s7 2 7 6M19 8v6M16 11h6'/>",
        users: "<circle cx='9' cy='8' r='4'/><path d='M2 21c0-4 3-6 7-6s7 2 7 6'/><path d='M16 4a4 4 0 0 1 0 8M22 21c0-3-2-5-5-5.7'/>"
    };

    // [button text, icon, true = show the icon alone (name appears on hover/focus)]
    // Main form actions and destructive confirmations keep their words on purpose.
    var rules = [
        [/^edit details$/, "edit", true], [/^change role$/, "role", true], [/^password link$/, "key", true],
        [/^(deactivate|reactivate)$/, "power", true], [/^remove$/, "trash", true], [/^working hours$/, "clock", true],
        [/^cancel appointment$/, "calendar-x", true], [/^cancel$/, "x", true], [/^clear filters$/, "filter-x", true],
        [/^back(\b| )/, "back", true], [/^previous( day| page)$/, "left", true], [/^next( day| page)$/, "right", true],
        [/^today$/, "today", true], [/^search$/, "search", true], [/^apply filters$/, "filter", true],
        [/^show (day|schedule|report|free times)$/, "eye", true], [/^(book|book appointment)$/, "calendar-plus", true],
        [/^review and confirm$/, "check", true], [/^open report$/, "right", true], [/^copy link$/, "copy", true],
        [/^make a new link$/, "refresh", true], [/^pause auto-refresh$/, "pause", true], [/^resume auto-refresh$/, "play", true],
        [/^expand all$/, "expand", true], [/^collapse all$/, "collapse", true],
        [/^see what each role can open$/, "shield", true], [/^see the full audit log$/, "list", true],
        [/^roles and access$/, "shield", true], [/^my requests$/, "list", true],
        [/^(register a new patient|new patient registration)$/, "user-plus", true], [/^find patient$/, "users", true],
        [/^open (daily schedule)$/, "calendar", false], [/^open (triage|follow-ups) list$/, "list", false],
        [/^request an appointment$/, "calendar-plus", false], [/^create (staff )?account$/, "user-plus", false],
        [/^(add facility|add practitioner|add hours)$/, "plus", false], [/^request follow-up$/, "calendar-plus", false],
        [/^(save details|save role|save|attended|submit request|register patient)$/, "check", false],
        [/^(did not attend|decline request|confirm cancellation|yes, cancel this request)$/, "x", false],
        [/^yes, remove$/, "trash", false]
    ];

    function svg(name) {
        var t = document.createElement("template");
        t.innerHTML = "<svg class='icon' viewBox='0 0 24 24' fill='none' stroke='currentColor' stroke-width='1.8' " +
            "stroke-linecap='round' stroke-linejoin='round' aria-hidden='true' focusable='false'>" + paths[name] + "</svg>";
        return t.content.firstChild;
    }

    function textNodes(el) {
        return Array.prototype.filter.call(el.childNodes, function (n) { return n.nodeType === 3 && n.textContent.trim(); });
    }

    function decorate(button) {
        var nodes = textNodes(button);
        if (!nodes.length) return;                      // already done, or icon only
        var label = nodes.map(function (n) { return n.textContent; }).join(" ").replace(/\s+/g, " ").trim();
        var rule = rules.filter(function (r) { return r[0].test(label.toLowerCase()); })[0];
        if (!rule) return;
        var span = document.createElement("span");
        span.className = "btn-label";
        span.textContent = label;
        button.insertBefore(span, nodes[0]);
        nodes.forEach(function (n) { n.remove(); });
        var old = button.querySelector(":scope > svg");
        if (old) old.remove();
        button.insertBefore(svg(rule[1]), button.firstChild);
        button.classList.toggle("icon-only", rule[2]);
        if (rule[2]) button.setAttribute("data-tip", label); else button.removeAttribute("data-tip");
    }

    function decorateAll(root) { root.querySelectorAll(".btn").forEach(decorate); }
    decorateAll(document);

    // schedule.js rewrites the pause button and replaces the board: decorate again.
    var main = document.getElementById("main-content");
    if (main) new MutationObserver(function () { decorateAll(main); }).observe(main, { childList: true, subtree: true });

    // ---- Hover / focus labels. One fixed element, so scrolling tables never clip it. ----
    var tip = document.createElement("div");
    tip.className = "tip";
    tip.hidden = true;
    tip.setAttribute("aria-hidden", "true");            // the control already has this name
    document.body.appendChild(tip);

    document.querySelectorAll("[title]").forEach(function (el) {   // avoid two tooltips
        el.setAttribute("data-tip", el.getAttribute("title"));
        el.removeAttribute("title");
    });

    var rail = window.matchMedia("(min-width: 992px) and (hover: hover)");
    var canHover = window.matchMedia("(hover: hover)");

    function show(el) {
        var isNav = el.classList.contains("app-nav-link");
        if (!canHover.matches || (isNav && !rail.matches)) return;
        tip.textContent = el.hasAttribute("data-toggle-password") ? el.getAttribute("aria-label") : el.getAttribute("data-tip");
        tip.hidden = false;
        var r = el.getBoundingClientRect(), w = tip.offsetWidth, h = tip.offsetHeight, x, y;
        if (isNav) { x = r.right + 10; y = r.top + (r.height - h) / 2; }
        else {
            x = Math.max(8, Math.min(r.left + (r.width - w) / 2, window.innerWidth - w - 8));
            y = r.top - h - 8 < 4 ? r.bottom + 8 : r.top - h - 8;
        }
        tip.style.left = x + "px";
        tip.style.top = y + "px";
    }
    function hide() { tip.hidden = true; }
    function target(e) { return e.target.closest && e.target.closest("[data-tip], [data-toggle-password]"); }

    document.addEventListener("mouseover", function (e) { var el = target(e); if (el) show(el); else hide(); });
    document.addEventListener("focusin", function (e) { var el = target(e); if (el && el.matches(":focus-visible")) show(el); });
    document.addEventListener("focusout", hide);
    document.addEventListener("click", hide);
    document.addEventListener("keydown", function (e) { if (e.key === "Escape") hide(); });
    window.addEventListener("scroll", hide, true);

    // ---- Toggles between related views ----
    function navHref(name) {
        var a = document.querySelector('.app-nav-link[data-tip="' + name + '"]');
        return a && a.getAttribute("href");
    }
    var here = location.pathname.replace(/\/(index)?$/i, "").toLowerCase();
    function same(href) { return href && href.replace(/\/(index)?$/i, "").toLowerCase() === here; }

    var groups = [
        [["Facilities", navHref("Facilities"), "list"], ["Practitioners", navHref("Practitioners"), "users"]],
        [["New request", navHref("Request an appointment"), "calendar-plus"], ["My requests", navHref("My requests"), "list"]]
    ];
    var content = document.querySelector(".app-content");
    groups.forEach(function (group, index) {
        if (!content || !group.every(function (g) { return g[1]; }) || !group.some(function (g) { return same(g[1]); })) return;
        var nav = document.createElement("nav");
        nav.className = "view-toggle";
        nav.setAttribute("aria-label", "Switch view");
        group.forEach(function (g) {
            var a = document.createElement("a");
            a.href = g[1];
            a.append(svg(g[2]), g[0]);
            if (same(g[1])) { a.className = "active"; a.setAttribute("aria-current", "page"); }
            a.addEventListener("click", function () {
                nav.querySelectorAll("a").forEach(function (o) { o.classList.toggle("active", o === a); });
            });
            nav.appendChild(a);
        });
        var header = content.querySelector(".dash-header");
        if (header) header.after(nav); else content.prepend(nav);
    });

    // ---- A back button on every inner page that does not already have one ----
    var home = document.querySelector(".app-nav-link");
    if (content && home && !same(home.getAttribute("href"))) {
        var hasBack = content.querySelector("[data-back-button]") ||
            Array.prototype.some.call(content.querySelectorAll("a"), function (a) { return /^\s*back\b/i.test(a.textContent); });
        if (!hasBack) {
            var parent = here.indexOf("/manager/reports/") === 0 ? "/Manager/Reports"
                : here.indexOf("/practitioner/") === 0 ? "/Practitioner"
                : home.getAttribute("href");
            var back = document.createElement("a");
            back.href = parent;
            back.className = "back-button";
            back.setAttribute("data-back-button", "");
            back.setAttribute("aria-label", "Back");
            back.setAttribute("data-tip", "Back");
            back.appendChild(svg("back"));
            content.prepend(back);
        }
    }

    // ---- Line chart for the monthly figures. The list stays for screen readers. ----
    function el(tag, attrs, text) {
        var node = document.createElementNS("http://www.w3.org/2000/svg", tag);
        for (var k in attrs) node.setAttribute(k, attrs[k]);
        if (text !== undefined) node.textContent = text;
        return node;
    }
    document.querySelectorAll(".bar-list").forEach(function (list) {
        var data = Array.prototype.map.call(list.children, function (li) {
            return { label: li.querySelector(".bar-label").textContent.trim(), value: +li.querySelector(".bar-value").textContent };
        });
        if (data.length < 2) return;
        var box = document.createElement("div");
        list.after(box);
        list.classList.add("visually-hidden");
        function draw() {
            var w = box.clientWidth, h = 220, left = 24, right = w - 24, top = 26, base = h - 30;
            var max = Math.max.apply(null, data.map(function (d) { return d.value; }).concat(1));
            var pts = data.map(function (d, i) {
                return [left + i * (right - left) / (data.length - 1), base - d.value / max * (base - top)];
            });
            var line = "M" + pts.map(function (p) { return p.join(" "); }).join(" L");
            var chart = el("svg", { "class": "line-chart", viewBox: "0 0 " + w + " " + h, height: h, "aria-hidden": "true" });
            [top, (top + base) / 2, base].forEach(function (y) { chart.appendChild(el("line", { "class": "grid", x1: 0, x2: w, y1: y, y2: y })); });
            chart.appendChild(el("path", { "class": "area", d: line + " L" + right + " " + base + " L" + left + " " + base + " Z" }));
            chart.appendChild(el("path", { "class": "line", d: line, pathLength: 1 }));
            data.forEach(function (d, i) {
                chart.appendChild(el("circle", { cx: pts[i][0], cy: pts[i][1], r: 4.5, "data-tip": d.label + ": " + d.value }));
                chart.appendChild(el("text", { "class": "value", x: pts[i][0], y: pts[i][1] - 11, "text-anchor": "middle" }, d.value));
                chart.appendChild(el("text", { x: pts[i][0], y: h - 8, "text-anchor": "middle" }, d.label.split(" ")[0].slice(0, 3)));
            });
            box.replaceChildren(chart);
        }
        draw();
        var width = box.clientWidth;
        window.addEventListener("resize", function () { if (box.clientWidth !== width) { width = box.clientWidth; draw(); } });
    });

    // ---- Numbers count up the first time each page is opened in this tab ----
    (function () {
        if (window.matchMedia("(prefers-reduced-motion: reduce)").matches) return;
        var key = "mct-counted:" + location.pathname;
        try { if (sessionStorage.getItem(key)) return; sessionStorage.setItem(key, "1"); } catch (e) { return; }
        var items = [];
        document.querySelectorAll(".stat-value, .role-list strong, .account-tab-count").forEach(function (node) {
            var m = node.textContent.trim().match(/^(\d+)(%?)$/);   // skips "N/A" and durations
            if (m) items.push({ node: node, end: +m[1], unit: m[2] });
        });
        var start;
        function frame(time) {
            start = start || time;
            var t = Math.min((time - start) / 200, 1);
            items.forEach(function (i) { i.node.textContent = Math.round(i.end * t) + i.unit; });
            if (t < 1) requestAnimationFrame(frame);
        }
        if (items.length) requestAnimationFrame(frame);
    })();

    // ---- Loading: a bar while the next page loads, a spinner on the pressed button ----
    var bar = document.createElement("div");
    bar.className = "page-progress";
    bar.hidden = true;
    bar.setAttribute("aria-hidden", "true");
    document.body.appendChild(bar);

    var timer;
    function skeleton() {
        var area = document.querySelector(".app-content, .auth-card");
        if (!area || area.classList.contains("is-skeleton")) return;
        var block = document.createElement("div");
        block.className = "skeleton";
        block.setAttribute("aria-hidden", "true");
        block.innerHTML = "<span></span><span></span><span></span><span></span><span></span>";
        area.appendChild(block);
        area.classList.add("is-skeleton");
    }

    function busy(button) {
        bar.hidden = false;
        clearTimeout(timer);
        timer = setTimeout(skeleton, 200);              // quick loads never flash it
        if (button && button.classList.contains("btn")) {
            button.classList.add("is-loading");         // not disabled: its value must still be sent
            button.setAttribute("aria-busy", "true");
        }
    }

    // Listen on window so confirm boxes and form validation have already had their say.
    window.addEventListener("submit", function (e) {
        if (!e.defaultPrevented) busy(e.submitter);
    });
    window.addEventListener("click", function (e) {
        var a = e.target.closest && e.target.closest("a[href]");
        if (!a || e.defaultPrevented || e.button !== 0 || e.ctrlKey || e.metaKey || e.shiftKey || e.altKey) return;
        if (a.target || a.hasAttribute("download") || a.origin !== location.origin) return;
        if (a.pathname === location.pathname && a.search === location.search && a.href.includes("#")) return;
        busy(a);
    });
    window.addEventListener("pageshow", function () {    // coming back with the Back button
        bar.hidden = true;
        clearTimeout(timer);
        document.querySelectorAll(".skeleton").forEach(function (n) {
            n.parentElement.classList.remove("is-skeleton");
            n.remove();
        });
        document.querySelectorAll(".is-loading").forEach(function (b) {
            b.classList.remove("is-loading");
            b.removeAttribute("aria-busy");
        });
    });
})();
