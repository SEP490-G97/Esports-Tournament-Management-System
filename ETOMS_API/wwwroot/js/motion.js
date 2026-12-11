// =====================================================================================================
// ETOMS — giao diện v3 (10/12/2026): khung giao diện + hiệu ứng GSAP cho MỌI trang.
// Nạp ngay sau layout.js (gsap.min.js + ScrollTrigger.min.js nạp trước layout.js).
//
// Nguyên tắc — KHÔNG đụng nghiệp vụ:
//   * Không sửa DOM do trang dựng ra ngoài việc chèn icon <i class="ti"> và thêm class trình bày.
//   * Không chặn / đổi hướng sự kiện của trang (không preventDefault, không stopPropagation).
//   * Hiệu ứng xuất hiện chỉ dùng opacity + transform (không visibility:hidden) => chữ luôn đọc được (innerText),
//     phần tử luôn bấm được, kể cả lúc đang chạy hiệu ứng. Xong hiệu ứng thì xóa style nội tuyến (clearProps).
//   * Bật "giảm chuyển động" (prefers-reduced-motion) hoặc thiếu GSAP: chỉ còn khung (icon, sidebar), không hiệu ứng.
// =====================================================================================================
(function () {
    'use strict';
    var root = document.documentElement;
    var gsap = window.gsap;
    var ST = window.ScrollTrigger;
    var reduce = !!(window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches);

    // ---------------------------------------------------------------- 1. KHUNG: vai trò, icon menu
    function cachedRole() {
        try { var u = window.Auth && Auth.getAccessToken() && Auth.getUser(); return u && u.role; } catch (e) { return null; }
    }
    // Admin: khung sidebar. Gắn ngay khi nạp (cùng lúc layout.js tự chuyển Admin về khu quản trị) để không nhảy bố cục.
    if (cachedRole() === 'ADMIN') root.classList.add('admin-shell');

    // Icon Tabler theo đường dẫn — áp cho menu đầu trang, sidebar Admin và menu tài khoản.
    var ICONS = [
        ['/admin/index.html', 'layout-dashboard'], ['/admin/stats.html', 'chart-bar'], ['/admin/user.html', 'users'],
        ['/admin/news.html', 'news'], ['/admin/ads.html', 'speakerphone'], ['/admin/games.html', 'device-gamepad-2'],
        ['/admin/game-rules.html', 'book-2'], ['/admin/audit-log.html', 'history'],
        ['/organization/index.html?mine=1', 'building-community'], ['/organization/index.html', 'building'],
        ['/tournament/index.html', 'trophy'], ['/team/index.html', 'users-group'], ['/rankings/index.html', 'chart-line'],
        ['/news/index.html', 'news'], ['/profile/index.html', 'user-circle'], ['/auth/change-password.html', 'lock'],
        ['/team/mine.html', 'shield'], ['/registration/mine.html', 'clipboard-list'], ['/free-agent/index.html', 'user-search'],
        ['/registration/organizer.html', 'tournament'], ['/referee/index.html', 'whistle'], ['/result/disputes.html', 'scale'],
        ['/marketing/tools.html', 'speakerphone'], ['/', 'home']
    ];
    function iconFor(a) {
        var href = a.getAttribute('href') || '';
        if (a.id === 'nav-logout') return 'logout';
        for (var i = 0; i < ICONS.length; i++) if (href === ICONS[i][0]) return ICONS[i][1];
        for (var j = 0; j < ICONS.length; j++) if (ICONS[j][0] !== '/' && href.indexOf(ICONS[j][0]) === 0) return ICONS[j][1];
        return null;
    }
    function decorateLinks(scope) {
        // 12/12: menu tài khoản bỏ icon (góp ý: trông "AI"), chỉ còn chữ — icon chỉ giữ ở thanh điều hướng quản trị
        (scope || document).querySelectorAll('.etoms-nav nav a').forEach(function (a) {
            if (a.querySelector(':scope > .ti')) return;
            var ic = iconFor(a);
            if (!ic) return;
            var i = document.createElement('i');
            i.className = 'ti ti-' + ic;
            i.setAttribute('aria-hidden', 'true');
            a.insertBefore(i, a.firstChild);
        });
    }

    // ---- 1b. Nền điện ảnh sau tiêu đề trang (trang công khai / người chơi / BTC): dải ảnh sân đấu thật, phủ tối navy,
    //          mờ dần xuống nền trang. Lấp khoảng trống hai bên bằng hình ảnh có nghĩa thay vì hình trang trí.
    //          Không áp cho khu quản trị (sidebar) và trang đăng nhập / đăng ký.
    var CINE = [
        [/^\/(tournament|bracket|match|result|registration|referee|tournament-setup)\//, '/images/hero.jpg'],
        [/^\/(team|free-agent|profile|rankings)\//, '/images/hero3.jpg']
    ];
    var cine = null;
    function cineImage() {
        var p = location.pathname.toLowerCase();
        for (var i = 0; i < CINE.length; i++) if (CINE[i][0].test(p)) return CINE[i][1];
        return '/images/hero2.jpg';
    }
    function cineFit() {
        if (!cine) return;
        var head = document.querySelector('main .page-head');
        if (!head) return;
        var r = head.getBoundingClientRect();
        cine.style.height = Math.max(300, Math.round(r.bottom + window.scrollY + 64)) + 'px';
    }
    function cineMount() {
        if (cine || root.classList.contains('admin-shell') || /^\/auth\//i.test(location.pathname)) return;
        var head = document.querySelector('main .page-head');
        if (!head || document.querySelector('section.hero')) return;
        cine = document.createElement('div');
        cine.className = 'mt-cine';
        cine.setAttribute('aria-hidden', 'true');
        var img = document.createElement('div');
        img.className = 'mt-cine-img';
        img.style.backgroundImage = 'url("' + cineImage() + '")';
        cine.appendChild(img);
        document.body.insertBefore(cine, document.body.firstChild);
        root.classList.add('has-cine');
        cineFit();
        window.addEventListener('resize', cineFit);
        document.addEventListener('etoms:layout-ready', cineFit);
        if (window.ResizeObserver) new ResizeObserver(cineFit).observe(head);
        return img;
    }

    // ---------------------------------------------------------------- 2. HIỆU ỨNG (chỉ khi có GSAP và không giảm chuyển động)
    var motion = !!gsap && !reduce;
    if (motion) {
        root.classList.add('has-motion');
        if (ST) gsap.registerPlugin(ST);
        gsap.defaults({ ease: 'power3.out', duration: 0.45, overwrite: 'auto' });
    }

    function onReady(fn) {
        if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', fn);
        else fn();
    }

    // ---- 2a. Thanh tiến trình tải: chỉ cho yêu cầu do người dùng gây ra (bấm / gửi form / phím) hoặc lúc mới mở trang.
    //          Hỏi lại máy chủ định kỳ (chuông, dữ liệu trực tiếp) không làm thanh nháy. Không đổi kết quả fetch.
    var progress = (function () {
        var bar, fill, pending = 0, showTimer = null, shown = false, lastUser = 0, t0 = Date.now();
        function ensure() {
            if (bar || !document.body) return !!bar;
            bar = document.createElement('div');
            bar.id = 'etoms-progress';
            bar.setAttribute('aria-hidden', 'true');
            fill = document.createElement('i');
            bar.appendChild(fill);
            document.body.appendChild(bar);
            return true;
        }
        function show() {
            if (!ensure()) return;
            shown = true;
            if (motion) {
                gsap.killTweensOf(fill); gsap.killTweensOf(bar);
                gsap.set(bar, { opacity: 1 });
                gsap.fromTo(fill, { scaleX: 0 }, { scaleX: 0.85, duration: 6, ease: 'power4.out' });
            } else { bar.style.opacity = '1'; fill.style.transform = 'scaleX(.6)'; }
        }
        function finish() {
            if (!shown) return;
            shown = false;
            if (motion) {
                gsap.killTweensOf(fill);
                gsap.to(fill, { scaleX: 1, duration: 0.2, ease: 'power1.out' });
                gsap.to(bar, { opacity: 0, duration: 0.3, delay: 0.18, onComplete: function () { gsap.set(fill, { scaleX: 0 }); } });
            } else { bar.style.opacity = '0'; fill.style.transform = 'scaleX(0)'; }
        }
        function userCaused() { return Date.now() - lastUser < 1500 || Date.now() - t0 < 4000; }
        window.__etomsUserRecent = userCaused;
        ['pointerdown', 'keydown', 'submit'].forEach(function (ev) {
            document.addEventListener(ev, function () { lastUser = Date.now(); }, true);
        });
        return {
            kick: function () {     // bấm link sang trang khác: thanh chạy ngay
                if (!shown) show();
                setTimeout(function () { if (pending === 0) finish(); }, 4000);   // không rời trang (tải tệp, hủy): tắt thanh
            },
            begin: function (url) {
                if (/\/hubs\//.test(url) || !userCaused()) return false;
                pending++;
                if (!shown && !showTimer) showTimer = setTimeout(function () { showTimer = null; if (pending > 0) show(); }, 180);
                return true;
            },
            end: function () {
                pending = Math.max(0, pending - 1);
                if (pending === 0) { if (showTimer) { clearTimeout(showTimer); showTimer = null; } finish(); }
            }
        };
    })();
    if (window.fetch && !window.fetch.__etomsWrapped) {
        var origFetch = window.fetch;
        var wrapped = function (input) {
            var url = typeof input === 'string' ? input : (input && input.url) || '';
            var tracked = progress.begin(url);
            var p = origFetch.apply(this, arguments);
            // nhánh phụ chỉ để tắt thanh; trả về NGUYÊN promise gốc nên trang nhận đúng kết quả / lỗi như cũ
            if (tracked) p.then(progress.end, progress.end);
            return p;
        };
        wrapped.__etomsWrapped = true;
        window.fetch = wrapped;
    }

    if (!motion) {
        root.classList.remove('mt-pre');
        onReady(function () {
            cineMount();
            decorateLinks();
            new MutationObserver(function () { decorateLinks(); }).observe(document.body, { childList: true, subtree: true });
        });
        return;
    }

    // ---- 2b. Vào trang: nội dung chính trượt lên + hiện dần. Rời trang: mờ nhanh khi bấm link điều hướng (không chặn link).
    var main = document.querySelector('main') || document.querySelector('.container-etoms');
    if (main) gsap.from(main, { opacity: 0, y: 14, duration: 0.55, ease: 'power2.out', clearProps: 'opacity,transform' });
    root.classList.remove('mt-pre');   // theme-init.js ẩn sẵn nội dung; từ đây GSAP lo

    document.addEventListener('click', function (e) {
        var a = e.target.closest && e.target.closest('a[href]');
        if (!a || e.button !== 0 || e.metaKey || e.ctrlKey || e.shiftKey || e.altKey) return;
        if (a.target && a.target !== '_self') return;
        if (a.hasAttribute('download') || a.getAttribute('data-bs-toggle')) return;
        var href = a.getAttribute('href') || '';
        if (!href || href.charAt(0) === '#' || /^(javascript|mailto|tel):/i.test(href)) return;
        var url;
        try { url = new URL(a.href, location.href); } catch (err) { return; }
        if (url.origin !== location.origin) return;
        if (url.pathname === location.pathname && url.search === location.search) return;
        // Chờ mọi xử lý của trang chạy xong: nếu trang đã chặn link (tự xử lý) thì không làm gì.
        setTimeout(function () {
            if (e.defaultPrevented || !main) return;
            progress.kick();
            gsap.to(main, { opacity: 0.35, y: -6, duration: 0.18, ease: 'power1.in' });
            // trình duyệt không rời trang (tải file, hủy...) thì trả lại như cũ
            setTimeout(function () { gsap.to(main, { opacity: 1, y: 0, duration: 0.2, clearProps: 'opacity,transform' }); }, 1600);
        }, 0);
    });

    // ---- 2c. Thanh điều hướng / sidebar Admin: mục menu lần lượt hiện ra khi khung trang dựng xong.
    document.addEventListener('etoms:layout-ready', function () {
        decorateLinks();
        var links = document.querySelectorAll('.etoms-nav nav a');
        var side = root.classList.contains('admin-shell') && window.innerWidth >= 992;
        if (links.length) gsap.from(links, side
            ? { opacity: 0, x: -14, duration: 0.4, stagger: 0.035, delay: 0.05, clearProps: 'opacity,transform' }
            : { opacity: 0, y: -6, duration: 0.35, stagger: 0.03, clearProps: 'opacity,transform' });
        var brand = document.querySelector('.etoms-nav .brand');
        if (brand) gsap.from(brand, { opacity: 0, x: -8, duration: 0.4, clearProps: 'opacity,transform' });
        if (side) {
            var nav = document.querySelector('.etoms-nav');
            if (nav) gsap.from(nav, { x: -24, opacity: 0, duration: 0.5, ease: 'power3.out', clearProps: 'opacity,transform' });
        }
    });
    // Menu thu gọn (điện thoại / máy tính bảng): mục menu trượt vào khi mở.
    document.addEventListener('show.bs.collapse', function (e) {
        if (!e.target || e.target.id !== 'etomsNavCollapse') return;
        var items = e.target.querySelectorAll('nav a, .nav-user > *');
        gsap.fromTo(items, { opacity: 0, x: -10 }, { opacity: 1, x: 0, duration: 0.3, stagger: 0.025, clearProps: 'opacity,transform' });
    });

    // ---- 2d. Rê chuột lên thẻ: nâng nhẹ (quickTo — một tween dùng lại, không tạo tween mới mỗi lần).
    var HOVER_SEL = '.team-card, .feat-card, .news-card, .org-card, .live-card, .promo-card, .admin-tile, .member-card, ' +
        '.registration-hub-card, .registration-mine-card, a.card-etoms, .bk-pteam, .game-chip-link';
    var hoverTo = new WeakMap();
    function lift(card, up) {
        var q = hoverTo.get(card);
        if (!q) { q = gsap.quickTo(card, 'y', { duration: 0.35, ease: 'power3.out' }); hoverTo.set(card, q); card.classList.add('mt-motion-hover'); }
        q(up ? -4 : 0);
    }
    document.addEventListener('pointerover', function (e) {
        if (e.pointerType && e.pointerType !== 'mouse') return;
        var c = e.target.closest && e.target.closest(HOVER_SEL);
        if (c && !c.contains(e.relatedTarget)) lift(c, true);
    });
    document.addEventListener('pointerout', function (e) {
        if (e.pointerType && e.pointerType !== 'mouse') return;
        var c = e.target.closest && e.target.closest(HOVER_SEL);
        if (c && !c.contains(e.relatedTarget)) lift(c, false);
    });

    // ---- 2e. Nhấn nút: lún nhẹ rồi bật lại.
    var PRESS_SEL = '.btn, .nav-bell-btn, .theme-toggle, .nav-user-trigger, .step-tab, .bk-seg button';
    document.addEventListener('pointerdown', function (e) {
        var b = e.target.closest && e.target.closest(PRESS_SEL);
        if (!b || b.disabled || b.getAttribute('aria-disabled') === 'true') return;
        gsap.to(b, { scale: 0.96, duration: 0.09, ease: 'power2.out' });
        var up = function () {
            gsap.to(b, { scale: 1, duration: 0.35, ease: 'back.out(3)', clearProps: 'transform' });
            document.removeEventListener('pointerup', up, true);
            document.removeEventListener('pointercancel', up, true);
        };
        document.addEventListener('pointerup', up, true);
        document.addEventListener('pointercancel', up, true);
    });

    // ---- 2f. Đếm số: khi trang ghi số vào ô thống kê (thay "—"), số chạy từ 0 lên. Trang ghi số khác giữa chừng thì dừng.
    var COUNT_SEL = '.stat-tile .n, .stat-card .num, .admin-tile .n, [data-count-up]';
    var counting = new WeakMap();   // el -> { tween, written }
    var counted = new WeakSet();
    function parseNum(text) {
        var m = /^\s*([\d.]+)(\s*\S{0,3})\s*$/.exec(text || '');
        if (!m) return null;
        var digits = m[1].replace(/\./g, '');
        if (!/^\d+$/.test(digits) || digits.length > 9) return null;
        return { value: parseInt(digits, 10), suffix: m[2] || '', grouped: m[1].indexOf('.') >= 0 };
    }
    function maybeCount(el) {
        if (counted.has(el)) return;
        var st = counting.get(el);
        var text = el.textContent;
        if (st) {
            if (text === st.written) return;          // chính mình vừa ghi
            st.tween.kill(); counting.delete(el); counted.add(el); return;   // trang ghi giá trị mới: để nguyên
        }
        if (el.children.length) return;               // ô có cấu trúc con (vd "12 <small>/16</small>"): không đụng
        var n = parseNum(text);
        if (!n || n.value < 2) { if (n) counted.add(el); return; }
        counted.add(el);
        var fmt = function (v) {
            var s = Math.round(v).toString();
            if (n.grouped) s = Math.round(v).toLocaleString('vi-VN');   // giữ đúng kiểu số trang ghi (có / không dấu chấm)
            return s + n.suffix;
        };
        var obj = { v: 0 };
        var state = { written: fmt(0) };
        el.textContent = state.written;
        state.tween = gsap.to(obj, {
            v: n.value, duration: Math.min(1.4, 0.6 + n.value / 4000), ease: 'power2.out',
            onUpdate: function () { state.written = fmt(obj.v); el.textContent = state.written; },
            onComplete: function () { counting.delete(el); el.textContent = text; }
        });
        counting.set(el, state);
    }

    // ---- 2g. Hiện dần khi cuộn tới (ScrollTrigger). Phần đang trong màn hình hiện ngay theo lượt; phần bên dưới chờ cuộn.
    var REVEAL_SEL = '.card-etoms, .feature-card, .feat-card, .team-card, .org-card, .news-card, .stat-card, .stat-tile, ' +
        '.admin-tile, .live-card, .promo-card, .member-card, .registration-hub-card, .registration-mine-card, .bracket-card, ' +
        '.section-title, .data-table tbody tr, .bk-card, .bk-group, .ha-panel';
    var SKIP_SEL = '.hero, .modal-overlay, .modal, .etoms-nav, .nav-user-menu, .nav-bell-menu, .dropdown-menu, .reveal, .site-footer, #bk-canvas';
    var seen = new WeakSet();
    var hiddenByUs = [];
    var queue = [], queued = false, revealCount = 0;
    function flushQueue() {
        queued = false;
        var batch = queue.splice(0, queue.length).filter(function (el) { return el.isConnected; });
        if (!batch.length) return;
        gsap.to(batch, { opacity: 1, y: 0, duration: 0.5, stagger: { each: 0.045, amount: Math.min(0.5, batch.length * 0.045) },
            ease: 'power3.out', clearProps: 'opacity,transform' });
    }
    // 12/12: bấm liên kết trong trang (#muc) — trước đây trình duyệt cuộn chậm (scroll-behavior: smooth của Tabler) và
    // các khối dọc đường lần lượt "hiện dần" nên trông khựng, trôi từ từ. Nay: hiện ngay mọi khối đang chờ, cuộn nhanh ~0,35 s.
    function revealAllNow() {
        var all = hiddenByUs.splice(0, hiddenByUs.length).concat(queue.splice(0, queue.length));
        all.forEach(function (el) { gsap.killTweensOf(el); gsap.set(el, { clearProps: 'opacity,transform' }); });
    }
    function quickScrollTo(y) {
        var from = window.scrollY, dist = y - from, t0 = performance.now(), dur = Math.min(420, 180 + Math.abs(dist) * 0.08);
        if (Math.abs(dist) < 2) return;
        (function step(now) {
            var k = Math.min(1, (now - t0) / dur), e = 1 - Math.pow(1 - k, 3);
            window.scrollTo(0, from + dist * e);
            if (k < 1) requestAnimationFrame(step);
        })(t0);
    }
    document.addEventListener('click', function (e) {
        var a = e.target.closest && e.target.closest('a[href^="#"]');
        if (!a || e.defaultPrevented || e.button !== 0 || e.metaKey || e.ctrlKey || e.shiftKey) return;
        var id = decodeURIComponent((a.getAttribute('href') || '').slice(1));
        var target = id && document.getElementById(id);
        if (!target || a.hasAttribute('data-bs-toggle') || a.getAttribute('role') === 'tab') return;
        e.preventDefault();
        revealAllNow();
        var mt = parseFloat(getComputedStyle(target).scrollMarginTop) || 0;
        var nav = document.querySelector('.etoms-nav');
        var offset = Math.max(mt, nav && getComputedStyle(nav).position === 'sticky' ? nav.offsetHeight + 12 : 0);
        quickScrollTo(Math.max(0, target.getBoundingClientRect().top + window.scrollY - offset));
        try { history.replaceState(history.state, '', '#' + id); } catch (er) { }
        window.dispatchEvent(new HashChangeEvent('hashchange'));
    });

    function reveal(el) {
        var i = hiddenByUs.indexOf(el);
        if (i >= 0) hiddenByUs.splice(i, 1);
        queue.push(el);
        if (!queued) { queued = true; requestAnimationFrame(flushQueue); }
    }
    function considerReveal(el) {
        if (seen.has(el)) return;
        seen.add(el);
        if (revealCount > 220) return;                                 // trang rất dài: phần sau để nguyên
        if (el.closest(SKIP_SEL)) return;
        var p = el.parentElement && el.parentElement.closest(REVEAL_SEL);
        if (p && p.matches(':not(tr)') && !el.matches('tr')) return;   // thẻ lồng trong thẻ: chỉ hiệu ứng thẻ ngoài
        if (el.matches('tr')) {
            var idx = Array.prototype.indexOf.call(el.parentElement.children, el);
            if (idx > 24) return;                                      // bảng dài: chỉ 25 dòng đầu
        }
        var r = el.getBoundingClientRect();
        if (r.width === 0 && r.height === 0) return;                   // đang ẩn (tab chưa mở...)
        revealCount++;
        if (r.bottom < 0) return;                                      // đã cuộn qua: để nguyên
        var inView = r.top < window.innerHeight * 0.96;
        // Trang tự làm mới dữ liệu (EtomsLive) dựng lại danh sách đang hiển thị: không nháy lại. Chỉ hiệu ứng lúc mới mở
        // trang hoặc ngay sau khi người dùng bấm (đổi tab, lọc...). Phần bên dưới màn hình vẫn hiện dần khi cuộn tới.
        if (inView && !(window.__etomsUserRecent && window.__etomsUserRecent())) return;
        gsap.set(el, { opacity: 0, y: el.matches('tr') ? 8 : 18 });
        if (inView || !ST) { reveal(el); return; }
        hiddenByUs.push(el);
        ST.create({ trigger: el, start: 'top 94%', once: true, onEnter: function () { reveal(el); } });
    }
    // Lưới an toàn: phần tử đã vào màn hình mà vì lý do nào đó chưa hiện (bố cục đổi, ScrollTrigger chưa kịp tính) thì hiện luôn.
    setInterval(function () {
        if (!hiddenByUs.length) return;
        var h = window.innerHeight;
        hiddenByUs.slice().forEach(function (el) {
            if (!el.isConnected) { hiddenByUs.splice(hiddenByUs.indexOf(el), 1); return; }
            var r = el.getBoundingClientRect();
            if (r.top < h && r.bottom > -50) reveal(el);
        });
    }, 700);

    // ---- 2h. Modal & menu thả xuống: hộp trượt lên + hiện dần khi mở.
    function animateOpen(el) {
        if (!el) return;
        if (el.matches('.modal-overlay')) {
            var box = el.querySelector('.modal-box') || el.firstElementChild;
            gsap.fromTo(el, { opacity: 0 }, { opacity: 1, duration: 0.2, ease: 'power1.out', clearProps: 'opacity' });
            if (box) gsap.fromTo(box, { opacity: 0, y: 22, scale: 0.97 }, { opacity: 1, y: 0, scale: 1, duration: 0.38, ease: 'power3.out', clearProps: 'opacity,transform' });
        } else {
            // menu do Popper đặt chỗ bằng transform => trượt bằng biến --dd-y (thuộc tính translate riêng), không đụng transform
            gsap.fromTo(el, { opacity: 0, '--dd-y': '-8px' }, { opacity: 1, '--dd-y': '0px', duration: 0.24, ease: 'power2.out', clearProps: 'opacity,--dd-y' });
            var items = el.querySelectorAll('.nav-user-menu-item, .dropdown-item, .nav-bell-item');
            if (items.length && items.length < 30) gsap.fromTo(items, { opacity: 0, x: -6 }, { opacity: 1, x: 0, duration: 0.25, stagger: 0.02, delay: 0.04, clearProps: 'opacity,transform' });
        }
    }
    document.addEventListener('show.bs.modal', function (e) {
        var dlg = e.target && e.target.querySelector('.modal-dialog');
        if (dlg) gsap.fromTo(dlg, { opacity: 0, y: 26, scale: 0.97 }, { opacity: 1, y: 0, scale: 1, duration: 0.4, ease: 'power3.out', clearProps: 'opacity,transform' });
    });
    document.addEventListener('shown.bs.dropdown', function (e) {
        var menu = e.target && e.target.parentElement && e.target.parentElement.querySelector('.dropdown-menu.show');
        animateOpen(menu);
    });

    // ---- 2i. Sơ đồ nhánh đấu: lần đầu vẽ thì trận hiện theo từng vòng, đường nối vẽ dần.
    var bracketPlayed = false;
    function animateBracket(canvas) {
        if (bracketPlayed || !canvas) return;
        bracketPlayed = true;
        var matches = Array.prototype.slice.call(canvas.querySelectorAll('.bk-match'));
        if (matches.length > 260) return;                              // nhánh rất lớn: vẽ ngay, không hiệu ứng
        matches.sort(function (a, b) { return (parseFloat(a.style.left) || 0) - (parseFloat(b.style.left) || 0) || (parseFloat(a.style.top) || 0) - (parseFloat(b.style.top) || 0); });
        var tl = gsap.timeline({ defaults: { ease: 'power3.out' } });
        var titles = canvas.querySelectorAll('.bk-stage-title, .bk-round-title');
        if (titles.length) tl.from(titles, { opacity: 0, y: -6, duration: 0.3, stagger: 0.03, clearProps: 'opacity,transform' }, 0);
        tl.from(matches, { opacity: 0, x: -16, duration: 0.42, stagger: { amount: Math.min(1.1, matches.length * 0.035) }, clearProps: 'opacity,transform' }, 0.05);
        var paths = canvas.querySelectorAll('.bk-lines path');
        if (paths.length && paths.length < 600) {
            paths.forEach(function (p) {
                var len = 0;
                try { len = p.getTotalLength(); } catch (err) { len = 0; }
                if (!len) return;
                p.style.strokeDasharray = len;
                p.style.strokeDashoffset = len;
            });
            tl.to(paths, { strokeDashoffset: 0, duration: 0.6, stagger: { amount: 0.8 }, ease: 'power1.inOut',
                onComplete: function () { paths.forEach(function (p) { p.style.strokeDasharray = ''; p.style.strokeDashoffset = ''; }); } }, 0.25);
        }
    }

    // ---- 2j. Tiêu đề: từng chữ trồi lên từ dưới "mặt nạ". Chỉ bọc tạm (span) rồi trả DOM về nguyên trạng khi xong;
    //          innerText không đổi suốt quá trình (khoảng trắng giữ nguyên là text node).
    var TITLE_SEL = '.hero-title, .page-head h1, .login-title, .reg-title, .au-title';
    var titleDone = new WeakMap();   // el -> textContent lúc đã chạy hiệu ứng
    var SKIP_TITLE = '.modal-overlay, .modal, .etoms-nav';
    function wrapWords(el, units) {
        Array.prototype.slice.call(el.childNodes).forEach(function (n) {
            if (n.nodeType === 3) {
                var parts = n.textContent.split(/(\s+)/);
                if (parts.length === 1 && !parts[0]) return;
                var frag = document.createDocumentFragment();
                parts.forEach(function (p) {
                    if (!p) return;
                    if (/^\s+$/.test(p)) { frag.appendChild(document.createTextNode(p)); return; }
                    var m = document.createElement('span'); m.className = 'mt-mask';
                    var w = document.createElement('span'); w.className = 'mt-word'; w.textContent = p;
                    m.appendChild(w); frag.appendChild(m); units.push(w);
                });
                el.replaceChild(frag, n);
            } else if (n.nodeType === 1 && !n.children.length) {
                wrapWords(n, units);                                    // vd <span class="grad">: tách chữ bên trong
            }
        });
    }
    function unwrapWords(el) {
        el.querySelectorAll('.mt-mask').forEach(function (m) {
            var w = m.firstChild;
            m.parentNode.replaceChild(document.createTextNode(w ? w.textContent : ''), m);
        });
        el.normalize();
    }
    function titleIntro(el, delay) {
        if (!el || !el.isConnected || el.closest(SKIP_TITLE)) return null;
        var text = el.textContent;
        if (!text.trim() || text.length > 140 || titleDone.get(el) === text) return null;
        if (el.querySelector('.mt-mask')) unwrapWords(el);              // còn dở lượt trước: gỡ trước khi kiểm cấu trúc
        // chỉ tiêu đề chữ thuần (cho phép một lớp span/b bên trong, như .grad); có cấu trúc sâu hơn thì để nguyên
        for (var i = 0; i < el.children.length; i++) if (el.children[i].children.length) return null;
        titleDone.set(el, text);
        var units = [];
        wrapWords(el, units);
        if (!units.length) return null;
        return gsap.fromTo(units, { yPercent: 115, opacity: 0 }, {
            yPercent: 0, opacity: 1, duration: 0.7, ease: 'power4.out', delay: delay || 0,
            stagger: { each: 0.055, amount: Math.min(0.5, units.length * 0.055) },
            onComplete: function () { if (el.isConnected && el.textContent === text) unwrapWords(el); }
        });
    }

    // ---- 2k. Khung đầu trang chủ: chuỗi mở màn + tia sáng quét + thị sai theo chuột / theo cuộn.
    function heroIntro() {
        var hero = document.querySelector('section.hero');
        if (!hero) return;
        var inner = hero.querySelector('.hero-inner');
        var text = hero.querySelector('.hero-text');
        var stats = hero.querySelector('#hero-stats');
        var beam = document.createElement('i');
        beam.className = 'mt-beam';
        beam.setAttribute('aria-hidden', 'true');
        hero.insertBefore(beam, inner || null);

        // Màn mở đầu (intro3d.js) đang che trang: giữ chuỗi mở màn lại, chạy khi màn mở đầu đóng
        var waitIntro = document.documentElement.classList.contains('intro-on');
        var tl = gsap.timeline({ defaults: { ease: 'power3.out' }, paused: waitIntro });
        if (waitIntro) {
            var go = function () { window.removeEventListener('etoms:intro-done', go); tl.play(0); };
            window.addEventListener('etoms:intro-done', go);
            setTimeout(function () { if (!tl.isActive() && tl.progress() === 0) go(); }, 9000);
        }
        var eb = text && text.querySelector('.eyebrow');
        if (eb) tl.from(eb, { opacity: 0, x: -18, duration: 0.5, clearProps: 'opacity,transform' }, 0.1);
        var title = text && text.querySelector('.hero-title');
        var tt = titleIntro(title, 0);
        if (tt) tl.add(tt, 0.2);
        var lead = text && text.querySelector('p');
        if (lead) tl.from(lead, { opacity: 0, y: 16, duration: 0.6, clearProps: 'opacity,transform' }, 0.55);
        var tiles = stats ? stats.querySelectorAll('.stat-tile') : [];
        if (tiles.length) tl.from(tiles, { opacity: 0, y: 34, scale: 0.92, rotationX: -18, transformPerspective: 700,
            duration: 0.75, stagger: 0.09, ease: 'back.out(1.4)', clearProps: 'opacity,transform' }, 0.45);
        // tia sáng chéo quét qua khung đầu: một lần lúc mở, sau đó ~10 giây một lần; tạm dừng khi khung đã cuộn khuất
        var sweep = gsap.fromTo(beam, { xPercent: -120 }, { xPercent: 420, duration: 2.2, ease: 'power2.inOut', repeat: -1, repeatDelay: 8, delay: 0.6 });
        if (ST) ST.create({ trigger: hero, start: 'top bottom', end: 'bottom top', onToggle: function (s) { s.isActive ? sweep.resume() : sweep.pause(); } });

        // thị sai theo chuột (chỉ chuột thật): chữ trôi nhẹ một hướng, ô số liệu trôi hướng ngược lại
        if (window.matchMedia && window.matchMedia('(pointer: fine)').matches && text && stats) {
            var tx = gsap.quickTo(text, 'x', { duration: 0.9, ease: 'power3.out' }), ty = gsap.quickTo(text, 'y', { duration: 0.9, ease: 'power3.out' });
            var sx = gsap.quickTo(stats, 'x', { duration: 1.1, ease: 'power3.out' }), sy = gsap.quickTo(stats, 'y', { duration: 1.1, ease: 'power3.out' });
            hero.addEventListener('pointermove', function (e) {
                if (e.pointerType !== 'mouse') return;
                var r = hero.getBoundingClientRect();
                var nx = (e.clientX - r.left) / r.width - 0.5, ny = (e.clientY - r.top) / r.height - 0.5;
                tx(nx * -12); ty(ny * -8); sx(nx * 18); sy(ny * 12);
            });
            hero.addEventListener('pointerleave', function () { tx(0); ty(0); sx(0); sy(0); });
        }
        // cuộn xuống: nội dung khung đầu trôi chậm hơn trang và mờ dần
        if (ST && inner) gsap.to(inner, { y: 90, opacity: 0.2, ease: 'none',
            scrollTrigger: { trigger: hero, start: 'top top', end: 'bottom top', scrub: 0.6 } });
    }

    // ---- 2l. Thẻ: quầng sáng chạy theo con trỏ (biến CSS --mx/--my) + nghiêng 3D nhẹ với thẻ giải / đội / trực tiếp.
    var SPOT_SEL = '.feat-card, .team-card, .news-card, .org-card, .live-card, .promo-card, .admin-tile, .stat-tile, .stat-card, ' +
        '.member-card, .registration-hub-card, .registration-mine-card, a.card-etoms, .game-chip-link, .game-chip';
    var TILT_SEL = '.feat-card, .team-card, .live-card, .promo-card';   // ô số liệu đầu trang chủ: home-hero3d.js tự nghiêng
    var SPOT_SKIP = '.modal-overlay, .modal, .etoms-nav, .nav-user-menu, .nav-bell-menu, .dropdown-menu';
    var fine = !!(window.matchMedia && window.matchMedia('(pointer: fine)').matches);
    var tiltTo = new WeakMap(), spotCard = null, spotEv = null, spotRaf = 0;
    function tiltFor(card) {
        var t = tiltTo.get(card);
        if (!t) {
            gsap.set(card, { transformPerspective: 900 });
            t = { rx: gsap.quickTo(card, 'rotationX', { duration: 0.5, ease: 'power3.out' }),
                  ry: gsap.quickTo(card, 'rotationY', { duration: 0.5, ease: 'power3.out' }) };
            tiltTo.set(card, t);
        }
        return t;
    }
    function spotFrame() {
        spotRaf = 0;
        var c = spotCard, e = spotEv;
        if (!c || !e) return;
        var r = c.getBoundingClientRect();
        if (!r.width) return;
        var px = (e.clientX - r.left) / r.width, py = (e.clientY - r.top) / r.height;
        c.style.setProperty('--mx', (px * 100).toFixed(1) + '%');
        c.style.setProperty('--my', (py * 100).toFixed(1) + '%');
        if (c.matches(TILT_SEL)) { var t = tiltFor(c); t.rx((0.5 - py) * 7); t.ry((px - 0.5) * 9); }
    }
    if (fine) {
        document.addEventListener('pointermove', function (e) {
            if (e.pointerType !== 'mouse') return;
            var c = e.target.closest && e.target.closest(SPOT_SEL);
            if (c && c.closest(SPOT_SKIP)) c = null;
            if (c !== spotCard) {
                if (spotCard && tiltTo.get(spotCard)) { var o = tiltTo.get(spotCard); o.rx(0); o.ry(0); }
                spotCard = c;
                if (c && !c.classList.contains('mt-spot')) {
                    if (getComputedStyle(c).position === 'static') c.classList.add('mt-rel');
                    c.classList.add('mt-spot');
                }
            }
            spotEv = e;
            if (c && !spotRaf) spotRaf = requestAnimationFrame(spotFrame);
        }, { passive: true });
        document.addEventListener('pointerleave', function () {
            if (spotCard && tiltTo.get(spotCard)) { var o = tiltTo.get(spotCard); o.rx(0); o.ry(0); }
            spotCard = null;
        });
    }

    // ---- 2m. Biểu đồ / thanh tiến độ: thanh "mọc" lên từ gốc khi xuất hiện.
    var BAR_SEL = '.hbar .fill, .vbars .bar, .feat-bar > span, .progress-bar';
    var grown = new WeakSet();
    function growBar(el) {
        if (grown.has(el)) return;
        grown.add(el);
        var vertical = el.matches('.vbars .bar');
        var go = function () {
            gsap.fromTo(el, vertical ? { scaleY: 0 } : { scaleX: 0 }, {
                scaleX: 1, scaleY: 1, transformOrigin: vertical ? '50% 100%' : '0% 50%', duration: 1.0, ease: 'power3.out',
                delay: Math.random() * 0.15, clearProps: 'transform'
            });
        };
        var r = el.getBoundingClientRect();
        if (!r.width && !r.height) return;
        if (r.top < window.innerHeight || !ST) {
            if (window.__etomsUserRecent && window.__etomsUserRecent()) go();   // tự làm mới định kỳ: không chạy lại
            return;
        }
        gsap.set(el, vertical ? { scaleY: 0, transformOrigin: '50% 100%' } : { scaleX: 0, transformOrigin: '0% 50%' });
        ST.create({ trigger: el, start: 'top 95%', once: true, onEnter: go });
    }

    // ---- 2n. Thẻ đăng nhập / đăng ký: thẻ nổi lên, các ô nhập lần lượt hiện.
    function authIntro() {
        var card = document.querySelector('.login-card, .reg-card');
        if (!card) return;
        gsap.from(card, { opacity: 0, y: 26, scale: 0.98, duration: 0.6, ease: 'power3.out', clearProps: 'opacity,transform' });
        var parts = card.querySelectorAll('.login-field, .reg-field, .login-form > *, .reg-form > *, .login-foot, .reg-foot');
        if (parts.length && parts.length < 40) gsap.from(parts, { opacity: 0, y: 12, duration: 0.45, stagger: 0.05, delay: 0.2, clearProps: 'opacity,transform' });
    }

    // ---------------------------------------------------------------- 3. THEO DÕI DOM: dữ liệu API đổ vào sau
    var scanQueued = false, pendingRoots = [];
    function scan(rootEl) {
        if (!rootEl || rootEl.nodeType !== 1) return;
        if (rootEl.matches && rootEl.matches(BAR_SEL)) growBar(rootEl);
        rootEl.querySelectorAll && rootEl.querySelectorAll(BAR_SEL).forEach(growBar);
        if (rootEl.matches && rootEl.matches(REVEAL_SEL)) considerReveal(rootEl);
        rootEl.querySelectorAll && rootEl.querySelectorAll(REVEAL_SEL).forEach(considerReveal);
        if (rootEl.matches && rootEl.matches(COUNT_SEL)) maybeCount(rootEl);
        rootEl.querySelectorAll && rootEl.querySelectorAll(COUNT_SEL).forEach(maybeCount);
        var canvas = rootEl.id === 'bk-canvas' ? rootEl : rootEl.querySelector && rootEl.querySelector('#bk-canvas');
        if (canvas) animateBracket(canvas);
        if (rootEl.querySelector && rootEl.querySelector('.nav-user-menu-item, .etoms-nav nav a')) decorateLinks(rootEl);
        else if (rootEl.matches && rootEl.matches('.nav-user-menu-item, .etoms-nav nav a, .etoms-nav nav')) decorateLinks(rootEl.parentElement || rootEl);
    }
    var refreshTimer = null;
    function flushScan() {
        scanQueued = false;
        var roots = pendingRoots.splice(0, pendingRoots.length);
        roots.forEach(function (r) { if (r.isConnected) scan(r); });
        if (ST) { clearTimeout(refreshTimer); refreshTimer = setTimeout(function () { ST.refresh(); }, 250); }
    }
    function queueScan(node) {
        pendingRoots.push(node);
        if (!scanQueued) { scanQueued = true; requestAnimationFrame(flushScan); }
    }

    function observeMenus() {
        // Menu tài khoản / chuông / hộp thoại của ETOMS mở bằng class "show" — bắt lúc class đổi.
        var openState = new WeakMap();
        new MutationObserver(function (list) {
            list.forEach(function (m) {
                var el = m.target;
                if (!el.classList || !el.matches('.modal-overlay, .nav-user-menu, .nav-bell-menu')) return;
                var open = el.classList.contains('show');
                if (open && !openState.get(el) && motion) animateOpen(el);
                openState.set(el, open);
            });
        }).observe(document.body || root, { attributes: true, attributeFilter: ['class'], subtree: true });
    }

    // Tiêu đề trang do JS ghi sau (vd "Quản lý: <tên giải>"): chạy hiệu ứng chữ cho tiêu đề thật, chỉ lúc mới mở / ngay sau khi bấm.
    function titleChanged(el) {
        if (!el || !el.matches || !el.matches(TITLE_SEL) || el.closest('.hero')) return;
        if (titleDone.get(el) === el.textContent) return;              // chính mình bọc/gỡ span: chữ không đổi
        if (window.__etomsUserRecent && window.__etomsUserRecent()) titleIntro(el, 0);
        else titleDone.set(el, el.textContent);
    }

    onReady(function () {
        decorateLinks();
        observeMenus();
        heroIntro();
        authIntro();
        var cineImg = cineMount();
        if (cineImg) {   // ảnh nền "lùi" vào khung khi mở trang, cuộn xuống thì trôi chậm hơn nội dung
            gsap.fromTo(cineImg, { scale: 1.08, opacity: 0 }, { scale: 1, opacity: 1, duration: 1.6, ease: 'expo.out' });
            if (ST) gsap.to(cine, { yPercent: 14, ease: 'none', scrollTrigger: { trigger: document.body, start: 0, end: function () { return cine.offsetHeight || 400; }, scrub: true } });
        }
        document.querySelectorAll(TITLE_SEL).forEach(function (t) { if (!t.closest('.hero')) titleIntro(t, 0.08); });
        scan(document.body);
        new MutationObserver(function (list) {
            for (var i = 0; i < list.length; i++) {
                var m = list[i];
                if (m.type === 'childList') {
                    m.addedNodes.forEach(function (n) { if (n.nodeType === 1) queueScan(n); });
                    if (m.target.nodeType === 1 && m.target.matches && m.target.matches(COUNT_SEL)) maybeCount(m.target);
                    if (m.target.nodeType === 1) titleChanged(m.target);
                } else if (m.type === 'characterData') {
                    var p = m.target.parentElement;
                    if (p && p.matches(COUNT_SEL)) maybeCount(p);
                    if (p) titleChanged(p);
                }
            }
        }).observe(document.body, { childList: true, subtree: true, characterData: true });
    });
})();
